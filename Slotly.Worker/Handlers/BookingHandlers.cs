using Slotly.Contracts;
using Slotly.Infrastructure.Messaging;
using Microsoft.Extensions.Options;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Worker.Handlers;

/// <summary>Обрабатывает проверенный контракт независимо от AMQP.</summary>
internal interface IBookingHandler
{
    /// <summary>Имя поддерживаемого события.</summary>
    string EventType { get; }

    /// <summary>Выполняет прикладное действие до подтверждения доставки.</summary>
    Task HandleAsync(BookingEvent message, CancellationToken cancellationToken);
}

/// <summary>Общий формат журнала успешно обработанных событий.</summary>
internal abstract class LoggingBookingHandler(ILogger logger, IServiceScopeFactory? scopes,
    IOptions<TelegramOptions>? telegram) : IBookingHandler
{
    /// <inheritdoc />
    public abstract string EventType { get; }

    /// <inheritdoc />
    public async Task HandleAsync(BookingEvent message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var applied = true;
        if (scopes is not null)
        {
            await using var scope = scopes.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            if (provider.GetService<BookingInbox>() is { } inbox)
            {
                applied = await inbox.ApplyAsync(message, token => telegram?.Value.Enabled == true
                    ? provider.GetRequiredService<TelegramBookingService>().ReconcileInTransactionAsync(message.BookingId, token)
                    : Task.CompletedTask, cancellationToken);
            }
            else if (telegram?.Value.Enabled == true)
            {
                throw new InvalidOperationException("Booking inbox is required for Telegram.");
            }
        }
        logger.LogInformation(
            "Booking event processed: EventId={EventId} EventType={EventType} BookingId={BookingId} MasterId={MasterId} ServiceId={ServiceId} Result={Result}",
            message.EventId, message.EventType, message.BookingId, message.MasterId, message.ServiceId, applied ? "processed" : "duplicate");
    }
}

/// <summary>Обрабатывает факт создания записи.</summary>
internal sealed class BookingCreatedHandler(ILogger<BookingCreatedHandler> logger,
    IServiceScopeFactory? scopes = null, IOptions<TelegramOptions>? telegram = null) : LoggingBookingHandler(logger, scopes, telegram)
{
    /// <inheritdoc />
    public override string EventType => "booking.created";
}

/// <summary>Обрабатывает факт отмены записи.</summary>
internal sealed class BookingCancelledHandler(ILogger<BookingCancelledHandler> logger,
    IServiceScopeFactory? scopes = null, IOptions<TelegramOptions>? telegram = null) : LoggingBookingHandler(logger, scopes, telegram)
{
    /// <inheritdoc />
    public override string EventType => "booking.cancelled";
}

/// <summary>Обрабатывает факт завершения записи.</summary>
internal sealed class BookingCompletedHandler(ILogger<BookingCompletedHandler> logger,
    IServiceScopeFactory? scopes = null, IOptions<TelegramOptions>? telegram = null) : LoggingBookingHandler(logger, scopes, telegram)
{
    /// <inheritdoc />
    public override string EventType => "booking.completed";
}
