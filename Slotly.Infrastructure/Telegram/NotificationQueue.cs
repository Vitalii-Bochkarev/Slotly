using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Telegram;

/// <summary>Получает задания с арендой и проверяет актуальные данные перед вызовом Telegram.</summary>
public sealed class NotificationQueue(SlotlyDbContext db, TimeProvider clock, TimeZoneInfo zone)
{
    /// <summary>Атомарно резервирует ближайшую задачу. После истечения аренды её можно получить снова.</summary>
    public async Task<BookingNotification?> ClaimAsync(TimeSpan lease, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var pending = (int)NotificationStatus.Pending;
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = (await db.BookingNotifications.FromSqlInterpolated($"""
            SELECT * FROM "BookingNotifications"
            WHERE "Status" = {pending} AND "ScheduledAtUtc" <= {now}
            AND ("LeaseUntilUtc" IS NULL OR "LeaseUntilUtc" <= {now})
            ORDER BY "ScheduledAtUtc", "BookingId", "Kind" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(token)).SingleOrDefault();
        if (task is null) return null;

        task.LeaseId = Guid.NewGuid();
        task.LeaseUntilUtc = now + lease;
        task.Attempts++;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        db.Entry(task).State = EntityState.Detached;
        return task;
    }

    /// <summary>Читает назначение и проверяет состояние непосредственно перед сетевой отправкой.</summary>
    public async Task<(long ChatId, string Text)?> PrepareAsync(BookingNotification task, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var current = await (from notification in Owned(task).AsNoTracking()
            join link in db.TelegramBookingLinks on notification.BookingId equals link.BookingId
            where link.DisabledAtUtc == null && notification.LeaseUntilUtc > now
            select new
            {
                link.TelegramChatId,
                Booking = new Booking
                {
                    Status = notification.Booking.Status,
                    Date = notification.Booking.Date,
                    StartTime = notification.Booking.StartTime,
                    EndTime = notification.Booking.EndTime,
                    ClientName = notification.Booking.ClientName,
                    Master = notification.Booking.Master,
                    Service = notification.Booking.Service
                }
            }).SingleOrDefaultAsync(token);
        if (current is null) return null;
        var booking = current.Booking;
        var allowed = task.Kind == NotificationKind.Cancellation
            ? booking.Status == BookingStatus.Cancelled
            : booking.Status == BookingStatus.Confirmed && TelegramBookingService.StartsAtUtc(booking, zone) > clock.GetUtcNow();
        return allowed ? (current.TelegramChatId, TelegramBookingService.Format(booking, task.Kind)) : null;
    }

    /// <summary>Завершает только собственную аренду. Отмена подписки и новая аренда имеют приоритет.</summary>
    public Task FinishAsync(BookingNotification task, NotificationStatus status, DateTimeOffset? retryAt,
        CancellationToken token) => Owned(task).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.Status, status)
            .SetProperty(x => x.ScheduledAtUtc, x => retryAt ?? x.ScheduledAtUtc)
            .SetProperty(x => x.SentAtUtc, status == NotificationStatus.Sent ? clock.GetUtcNow() : (DateTimeOffset?)null)
            .SetProperty(x => x.LeaseId, (Guid?)null)
            .SetProperty(x => x.LeaseUntilUtc, (DateTimeOffset?)null), token);

    private IQueryable<BookingNotification> Owned(BookingNotification task) =>
        db.BookingNotifications.Where(x => x.Status == NotificationStatus.Pending && x.BookingId == task.BookingId
            && x.Kind == task.Kind && x.LeaseId == task.LeaseId);
}
