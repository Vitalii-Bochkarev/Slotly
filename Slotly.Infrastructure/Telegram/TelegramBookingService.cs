using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Telegram;

/// <summary>Погашает права привязки и синхронизирует долговечные задания с состоянием записи.</summary>
public sealed class TelegramBookingService(SlotlyDbContext db, TimeProvider clock, TimeZoneInfo zone)
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Привязывает подтверждённую будущую запись к владельцу одноразового токена.</summary>
    public async Task<bool> LinkAsync(string rawToken, long chatId, CancellationToken token)
    {
        if (chatId <= 0 || TelegramToken.Hash(rawToken) is not { } hash) return false;
        var bookingId = await db.TelegramLinkTokens.Where(x => x.TokenHash == hash)
            .Select(x => (int?)x.BookingId).SingleOrDefaultAsync(token);
        if (bookingId is null) return false;

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var booking = await LockBookingAsync(bookingId.Value, token);
        var now = clock.GetUtcNow();
        if (booking is null || booking.Status != BookingStatus.Confirmed || StartsAtUtc(booking, zone) <= now)
            return false;

        await LockChatAsync(chatId, token);
        now = clock.GetUtcNow();
        if (StartsAtUtc(booking, zone) <= now) return false;
        var changed = await db.TelegramLinkTokens.Where(x => x.BookingId == booking.Id && x.TokenHash == hash
            && x.UsedAtUtc == null && x.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.UsedAtUtc, now), token);
        if (changed == 0) return false;

        db.TelegramBookingLinks.Add(new TelegramBookingLink
        {
            BookingId = booking.Id, TelegramChatId = chatId, LinkedAtUtc = now
        });
        await ScheduleConfirmedAsync(booking, now, token);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    /// <summary>Перед ACK согласует задания с фактическим статусом записи, включая события не по порядку.</summary>
    public async Task ReconcileAsync(int bookingId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await ReconcileInTransactionAsync(bookingId, token);
        await transaction.CommitAsync(token);
    }

    /// <summary>Применяет эффект события в транзакции inbox, общей для отметки и заданий Telegram.</summary>
    public async Task ReconcileInTransactionAsync(int bookingId, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Reconciliation requires a transaction.");
        var booking = await LockBookingAsync(bookingId, token);
        if (booking is null) return;
        var link = await db.TelegramBookingLinks.AsNoTracking().SingleOrDefaultAsync(x => x.BookingId == bookingId, token);
        if (link is null) return;

        // Порядок блокировок одинаков для привязки и событий. /stop блокирует только чат.
        await LockChatAsync(link.TelegramChatId, token);
        if (!await db.TelegramBookingLinks.AnyAsync(x => x.BookingId == bookingId && x.DisabledAtUtc == null, token))
            return;

        var now = clock.GetUtcNow();
        if (booking.Status == BookingStatus.Confirmed && StartsAtUtc(booking, zone) > now)
            await ScheduleConfirmedAsync(booking, link.LinkedAtUtc, token);
        else
        {
            await Pending(bookingId).Where(x => x.Kind != NotificationKind.Cancellation)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, NotificationStatus.Cancelled), token);
            if (booking.Status == BookingStatus.Cancelled)
                await EnqueueAsync(bookingId, NotificationKind.Cancellation, now, token);
        }

        await db.SaveChangesAsync(token);
    }

    /// <summary>Отключает текущий чат и отменяет его ожидающие задания без удаления истории.</summary>
    public async Task StopAsync(long chatId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await LockChatAsync(chatId, token);
        var links = db.TelegramBookingLinks.Where(x => x.TelegramChatId == chatId);
        var now = clock.GetUtcNow();
        await links.Where(x => x.DisabledAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.DisabledAtUtc, now), token);
        await db.BookingNotifications.Where(x => x.Status == NotificationStatus.Pending
                && links.Any(link => link.BookingId == x.BookingId))
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, NotificationStatus.Cancelled), token);
        await transaction.CommitAsync(token);
    }

    /// <summary>Возвращает последние связанные записи только для текущего личного чата.</summary>
    public async Task<List<Booking>> MyBookingsAsync(long chatId, CancellationToken token)
    {
        var links = await db.TelegramBookingLinks.AsNoTracking()
            .Where(x => x.TelegramChatId == chatId).OrderByDescending(x => x.LinkedAtUtc).ThenByDescending(x => x.BookingId)
            .Take(10).Include(x => x.Booking).ThenInclude(x => x.Service)
            .Include(x => x.Booking).ThenInclude(x => x.Master).ToListAsync(token);
        return links.Select(x => x.Booking).ToList();
    }

    /// <summary>Преобразует начало визита из местного времени салона в UTC.</summary>
    public static DateTimeOffset StartsAtUtc(Booking booking, TimeZoneInfo zone) =>
        new(TimeZoneInfo.ConvertTimeToUtc(booking.Date.ToDateTime(booking.StartTime), zone));

    /// <summary>Определяет срок напоминания только для записи и привязки, сделанных вовремя.</summary>
    public static DateTimeOffset? ReminderAt(Booking booking, DateTimeOffset linkedAt, TimeZoneInfo zone)
    {
        var due = StartsAtUtc(booking, zone).AddHours(-24);
        return booking.Status == BookingStatus.Confirmed && booking.CreatedAtUtc <= due && linkedAt <= due ? due : null;
    }

    /// <summary>Формирует текст в часовом поясе салона. Телефон не включается.</summary>
    public static string Details(Booking booking) =>
        $"Услуга: {booking.Service.Name}\nМастер: {booking.Master.FirstName} {booking.Master.LastName}\n" +
        $"Дата: {booking.Date.ToString("d MMMM yyyy", Russian)}\nВремя: {booking.StartTime:HH:mm}–{booking.EndTime:HH:mm} (время салона)\n" +
        $"Стоимость: {booking.Service.Price.ToString("0.##", Russian)} ₽";

    /// <summary>Формирует сообщение из актуальных данных записи и каталога.</summary>
    public static string Format(Booking booking, NotificationKind kind) => kind switch
    {
        NotificationKind.Confirmation => $"Slotly — ваша запись\n\n{booking.ClientName}, вы успешно записаны!\n\n{Details(booking)}",
        NotificationKind.Cancellation => $"Slotly — запись отменена\n\n{Details(booking)}",
        _ => $"Slotly — напоминание о визите\n\n{Details(booking)}"
    };

    private async Task ScheduleConfirmedAsync(Booking booking, DateTimeOffset linkedAt, CancellationToken token)
    {
        await EnqueueAsync(booking.Id, NotificationKind.Confirmation, linkedAt, token);
        if (ReminderAt(booking, linkedAt, zone) is { } due)
            await EnqueueAsync(booking.Id, NotificationKind.Reminder, due, token);
    }

    private async Task EnqueueAsync(int bookingId, NotificationKind kind, DateTimeOffset due, CancellationToken token)
    {
        if (!await db.BookingNotifications.AnyAsync(x => x.BookingId == bookingId && x.Kind == kind, token))
            db.BookingNotifications.Add(new BookingNotification { BookingId = bookingId, Kind = kind, ScheduledAtUtc = due });
    }

    private IQueryable<BookingNotification> Pending(int bookingId) =>
        db.BookingNotifications.Where(x => x.BookingId == bookingId && x.Status == NotificationStatus.Pending);

    private async Task<Booking?> LockBookingAsync(int id, CancellationToken token) =>
        (await db.Bookings.FromSqlInterpolated($"""SELECT * FROM "Bookings" WHERE "Id" = {id} FOR UPDATE""")
            .AsNoTracking().ToListAsync(token)).SingleOrDefault();

    private Task LockChatAsync(long chatId, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({chatId})", token);
}
