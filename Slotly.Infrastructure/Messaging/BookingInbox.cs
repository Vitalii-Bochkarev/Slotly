using Microsoft.EntityFrameworkCore;
using Slotly.Contracts;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Messaging;

/// <summary>Отметка об успешно применённом факте. Ключ EventId защищает от повторной доставки.</summary>
public sealed class ProcessedBookingEvent
{
    public Guid EventId { get; set; }
    public DateTimeOffset ProcessedAtUtc { get; set; }
}

/// <summary>Фиксирует отметку и SQL-эффект обработчика одной транзакцией PostgreSQL.</summary>
public sealed class BookingInbox(SlotlyDbContext db, TimeProvider clock)
{
    /// <summary>Возвращает false для повторного EventId. Ошибка обработчика откатывает отметку.</summary>
    public async Task<bool> ApplyAsync(BookingEvent message, Func<CancellationToken, Task> apply, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        // ON CONFLICT ждёт исход конкурентной транзакции. После её rollback доставка может стать первой.
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ProcessedBookingEvents" ("EventId", "ProcessedAtUtc")
            VALUES ({message.EventId}, {clock.GetUtcNow()})
            ON CONFLICT ("EventId") DO NOTHING
            """, token);
        if (inserted == 0) return false;
        await apply(token);
        await transaction.CommitAsync(token);
        return true;
    }
}
