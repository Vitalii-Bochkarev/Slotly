using System.Text;
using Microsoft.Extensions.Options;
using Slotly.Worker.Configuration;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using Slotly.Contracts;
using Slotly.Infrastructure.Messaging;
using Slotly.Worker.Handlers;

namespace Slotly.Worker.Consumers;

/// <summary>Копия данных доставки, принадлежащая Worker.</summary>
internal sealed record Delivery(ulong Tag, string Exchange, string RoutingKey, string? Type, string? MessageId,
    string? ContentType, string? ContentEncoding, ReadOnlyMemory<byte> Body, bool Oversized = false);

/// <summary>Решение, которое владелец канала применяет к доставке.</summary>
internal enum Disposition { Ack, Reject, Interrupted, HandlerFailed, RetriesExhausted }

/// <summary>Проверяет метаданные и контракт перед вызовом обработчика.</summary>
internal sealed class DeliveryProcessor(IEnumerable<IBookingHandler> handlers, ILogger<DeliveryProcessor> logger,
    IOptions<WorkerRabbitMqOptions>? options = null)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly IReadOnlyDictionary<string, IBookingHandler> handlersByType =
        handlers.ToDictionary(handler => handler.EventType, StringComparer.Ordinal);

    /// <summary>Дожидается обработчика и возвращает результат. Сырые поля и payload в журнал не попадают.</summary>
    public async Task<Disposition> ProcessAsync(Delivery delivery, CancellationToken token)
    {
        if (token.IsCancellationRequested) return Disposition.Interrupted;
        var (message, reason) = Decode(delivery);
        if (message is null)
        {
            logger.LogWarning("Booking delivery rejected: DeliveryTag={DeliveryTag} Reason={Reason}", delivery.Tag, reason);
            return Disposition.Reject;
        }

        var attempts = options?.Value.HandlerMaxAttempts ?? 3;
        var baseDelay = options?.Value.HandlerRetryDelayMilliseconds ?? 1000;
        for (var attempt = 1; attempt < attempts; attempt++)
        {
            try { return await InvokeAsync(message, token); }
            catch (Exception error) when (!token.IsCancellationRequested && IsTransient(error))
            {
                // Каждый вызов создаёт новую область SQL. Во время задержки удерживается только AMQP-доставка.
                logger.LogWarning("Booking handler retry. EventId={EventId} Attempt={Attempt}", message.EventId, attempt);
                try { await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(30000, baseDelay * (1 << (attempt - 1)))), token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return Disposition.Interrupted; }
            }
            catch (Exception error) { return ClassifyFailure(message, error, token); }
        }
        try { return await InvokeAsync(message, token); }
        catch (Exception error) { return ClassifyFailure(message, error, token); }
    }

    private async Task<Disposition> InvokeAsync(BookingEvent message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await handlersByType[message.EventType].HandleAsync(message, token);
        return token.IsCancellationRequested ? Disposition.Interrupted : Disposition.Ack;
    }

    private Disposition ClassifyFailure(BookingEvent message, Exception error, CancellationToken token)
    {
        if (token.IsCancellationRequested) return Disposition.Interrupted;
        logger.LogError("Booking handler failed: EventId={EventId} EventType={EventType} BookingId={BookingId}",
            message.EventId, message.EventType, message.BookingId);
        return IsTransient(error) ? Disposition.RetriesExhausted : Disposition.HandlerFailed;
    }

    private static bool IsTransient(Exception error) => error switch
    {
        TimeoutException => true,
        NpgsqlException { IsTransient: true } => true,
        DbUpdateException { InnerException: { } inner } => IsTransient(inner),
        InvalidOperationException { InnerException: NpgsqlException inner } => IsTransient(inner),
        _ => false
    };

    private static (BookingEvent?, string?) Decode(Delivery delivery)
    {
        if (delivery.Oversized) return (null, "message-too-large");
        if (delivery.Exchange != BookingEventTopology.Exchange || delivery.Type != delivery.RoutingKey
            || !string.Equals(delivery.ContentType, "application/json", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(delivery.ContentEncoding, "utf-8", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(delivery.MessageId, "D", out var messageId) || messageId == Guid.Empty)
            return (null, "invalid-amqp-metadata");

        try
        {
            // JsonDocument может отложить декодирование строк, которые не читаются при обработке.
            _ = StrictUtf8.GetCharCount(delivery.Body.Span);
            using var document = JsonDocument.Parse(delivery.Body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "invalid-json-object");

            // JsonSerializer сам по себе не отличает пропущенную версию от свойства SchemaVersion => 1.
            if (!root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var schema) || schema != 1)
                return (null, "unsupported-schema");
            if (!root.TryGetProperty("eventType", out var type) || type.ValueKind != JsonValueKind.String
                || type.GetString() != delivery.Type)
                return (null, "event-type-mismatch");

            BookingEvent? message = delivery.Type switch
            {
                "booking.created" => root.Deserialize<BookingCreated>(),
                "booking.cancelled" => root.Deserialize<BookingCancelled>(),
                "booking.completed" => root.Deserialize<BookingCompleted>(),
                _ => null
            };
            if (message is null) return (null, "unknown-event-type");
            if (message.EventId != messageId || message.BookingId <= 0 || message.MasterId <= 0 || message.ServiceId <= 0
                || message.OccurredAtUtc == default || message.OccurredAtUtc.Offset != TimeSpan.Zero)
                return (null, "invalid-event-fields");

            return (message, null);
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            // GetString также может выбросить InvalidOperationException при повреждённом escape Unicode.
            return (null, "invalid-json");
        }
    }
}
