namespace Slotly.Domain.Entities;

/// <summary>Статус записи. Числовые значения также используются ограничением пересечений PostgreSQL.</summary>
public enum BookingStatus
{
    Confirmed = 0,
    Cancelled = 1,
    Completed = 2
}
