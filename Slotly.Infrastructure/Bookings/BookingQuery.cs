using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Bookings;

/// <summary>Фильтры и ограниченная пагинация без загрузки персональных данных в списке.</summary>
public sealed record BookingQuery(int? MasterId = null, DateOnly? Date = null, BookingStatus? Status = null,
    int Page = 1, int PageSize = 20)
{
    /// <summary>Проверяет параметры до построения SQL и защищает вычисление OFFSET от переполнения.</summary>
    public string? Validate() => MasterId is <= 0 || (Status.HasValue && !Enum.IsDefined(Status.Value))
        || Page < 1 || PageSize is < 1 or > 100 || (long)(Page - 1) * PageSize > int.MaxValue
        ? "Некорректные фильтры или пагинация. Номер страницы — от 1, размер страницы — от 1 до 100."
        : null;

    /// <summary>Применяет одинаковые правила фильтрации и стабильную сортировку к запросу EF.</summary>
    public IQueryable<Booking> ApplyFilters(IQueryable<Booking> bookings)
    {
        if (MasterId is { } masterId)
            bookings = bookings.Where(booking => booking.MasterId == masterId);
        if (Date is { } date)
            bookings = bookings.Where(booking => booking.Date == date);
        if (Status is { } status)
            bookings = bookings.Where(booking => booking.Status == status);
        return bookings.OrderByDescending(booking => booking.Date).ThenBy(booking => booking.StartTime).ThenBy(booking => booking.Id);
    }

    /// <summary>Ограничивает число записей после стабильной сортировки.</summary>
    public IQueryable<Booking> ApplyPagination(IQueryable<Booking> bookings) => bookings.Skip((Page - 1) * PageSize).Take(PageSize);
}
