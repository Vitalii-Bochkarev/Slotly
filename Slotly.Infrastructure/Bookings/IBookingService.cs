using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Bookings;

/// <summary>Граница операций бронирования для API; позволяет проверять HTTP-контракт без PostgreSQL.</summary>
public interface IBookingService
{
    /// <summary>Создаёт запись после проверки времени и доступности.</summary>
    Task<BookingResult> CreateAsync(CreateBookingCommand command, CancellationToken cancellationToken);
    /// <summary>Возвращает запись либо null.</summary>
    Task<Booking?> GetByIdAsync(int id, CancellationToken cancellationToken);
    /// <summary>Возвращает страницу без персональных данных.</summary>
    Task<BookingPage> GetPageAsync(BookingQuery query, CancellationToken cancellationToken);
    /// <summary>Атомарно меняет статус либо возвращает причину отказа.</summary>
    Task<BookingResult> ChangeStatusAsync(int id, BookingStatus target, CancellationToken cancellationToken);
}
