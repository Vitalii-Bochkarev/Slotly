using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client.Exceptions;
using Slotly.Contracts;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Messaging;

/// <summary>Сохранённый факт бронирования. Повторы используют неизменяемые поля версии 1.</summary>
public sealed class BookingOutboxEvent
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = "";
    public int BookingId { get; set; }
    public Booking? Booking { get; set; }
    public int MasterId { get; set; }
    public int ServiceId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset NextAttemptAtUtc { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public int Attempts { get; set; }

    /// <summary>Создаёт факт один раз внутри транзакции. Для новой записи EF подставит сгенерированный ключ.</summary>
    public static BookingOutboxEvent Capture(Booking booking, string eventType, DateTimeOffset now) => new()
    {
        EventId = Guid.NewGuid(), EventType = eventType, BookingId = booking.Id,
        Booking = booking.Id == 0 ? booking : null,
        MasterId = booking.MasterId, ServiceId = booking.ServiceId,
        OccurredAtUtc = now.ToUniversalTime(), NextAttemptAtUtc = now.ToUniversalTime()
    };

    /// <summary>Восстанавливает транспортный контракт с исходным EventId.</summary>
    public BookingEvent ToContract() => EventType switch
    {
        "booking.created" => new BookingCreated(EventId, OccurredAtUtc, BookingId, MasterId, ServiceId),
        "booking.cancelled" => new BookingCancelled(EventId, OccurredAtUtc, BookingId, MasterId, ServiceId),
        "booking.completed" => new BookingCompleted(EventId, OccurredAtUtc, BookingId, MasterId, ServiceId),
        _ => throw new InvalidOperationException("Unknown booking outbox event type.")
    };
}

/// <summary>Конкурентно резервирует факты и завершает только собственную аренду.</summary>
public sealed class BookingOutbox(SlotlyDbContext db, TimeProvider clock)
{
    /// <summary>Выбирает готовую строку с SKIP LOCKED и фиксирует аренду до отправки.</summary>
    public async Task<BookingOutboxEvent?> ClaimAsync(TimeSpan lease, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var item = (await db.BookingOutboxEvents.FromSqlInterpolated($"""
            SELECT * FROM "BookingOutboxEvents"
            WHERE "PublishedAtUtc" IS NULL AND "NextAttemptAtUtc" <= {now}
              AND ("LeaseUntilUtc" IS NULL OR "LeaseUntilUtc" <= {now})
            ORDER BY "NextAttemptAtUtc", "OccurredAtUtc", "EventId" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(token)).SingleOrDefault();
        if (item is null) return null;

        // Другой издатель пропускает заблокированную строку, а после commit видит её аренду.
        item.LeaseId = Guid.NewGuid();
        item.LeaseUntilUtc = clock.GetUtcNow() + lease;
        item.Attempts++;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        db.Entry(item).State = EntityState.Detached;
        return item;
    }

    /// <summary>Отмечает confirm или откладывает повтор. Устаревший издатель не перезаписывает новую аренду.</summary>
    public Task<int> FinishAsync(BookingOutboxEvent item, bool sent, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var retryAt = now.AddSeconds(Math.Min(60, 1 << Math.Clamp(item.Attempts, 1, 6)));
        return db.BookingOutboxEvents.Where(x => x.EventId == item.EventId
                && x.PublishedAtUtc == null && x.LeaseId == item.LeaseId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.PublishedAtUtc, sent ? now : (DateTimeOffset?)null)
                .SetProperty(x => x.NextAttemptAtUtc, sent ? item.NextAttemptAtUtc : retryAt)
                .SetProperty(x => x.LeaseId, (Guid?)null)
                .SetProperty(x => x.LeaseUntilUtc, (DateTimeOffset?)null), token);
    }
}

/// <summary>Публикует готовые события с подтверждением RabbitMQ независимо от HTTP-запросов.</summary>
public sealed class BookingOutboxPublisher(IServiceScopeFactory scopes, IBookingEventPublisher publisher,
    IOptions<RabbitMqOptions> options, ILogger<BookingOutboxPublisher> logger) : BackgroundService
{
    /// <summary>После ошибки БД повторяет опрос, после остановки оставляет аренды для восстановления.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (await DispatchOneAsync(stoppingToken)) continue;
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Booking outbox storage unavailable. Retrying.");
                }
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>Резервирует строку и публикует её после освобождения транзакции.</summary>
    public async Task<bool> DispatchOneAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<BookingOutbox>();
        var seconds = options.Value.PublishTimeoutSeconds;
        var item = await queue.ClaimAsync(TimeSpan.FromSeconds(seconds + 30), token);
        if (item is null) return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        var sent = false;
        try
        {
            await publisher.PublishAsync(item.ToContract(), deadline.Token);
            sent = true;
        }
        catch (Exception error)
        {
            token.ThrowIfCancellationRequested();
            var reason = error is PublishException { IsReturn: true } ? "unroutable" : "not-confirmed";
            logger.LogWarning("Booking outbox publication failed. EventId={EventId} Attempt={Attempt} Reason={Reason}",
                item.EventId, item.Attempts, reason);
        }

        // Сбой между broker confirm и UPDATE оставляет строку для повтора с тем же EventId.
        await queue.FinishAsync(item, sent, token);
        return sent;
    }
}
