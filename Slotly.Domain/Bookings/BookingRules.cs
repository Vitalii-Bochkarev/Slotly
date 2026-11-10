using Slotly.Domain.Availability;
using Slotly.Domain.Entities;

namespace Slotly.Domain.Bookings;

/// <summary>Правила клиентских данных, локального времени, пересечений и переходов статуса.</summary>
public static class BookingRules
{
    /// <summary>Проверяет минимально необходимые данные клиента без хранения дополнительных персональных данных.</summary>
    public static string? ValidateClient(string? name, string? phone)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length is < 2 or > 100)
            return "Имя клиента должно содержать от 2 до 100 символов.";
        if (string.IsNullOrWhiteSpace(phone) || phone.Trim().Length > 32)
            return "Укажите телефон длиной не более 32 символов.";

        var trimmedPhone = phone.Trim();
        var digits = trimmedPhone.Count(char.IsAsciiDigit);
        if (digits is < 7 or > 15 || trimmedPhone.Any(character => !char.IsAsciiDigit(character)
                && character is not ('+' or ' ' or '-' or '(' or ')'))
            || trimmedPhone.Skip(1).Contains('+'))
            return "Телефон должен содержать от 7 до 15 цифр; допустимы ведущий +, пробелы, скобки и дефисы.";
        return null;
    }

    /// <summary>Проверяет календарную сетку и будущее время в явно выбранном часовом поясе салона.</summary>
    /// <param name="nowUtc">Текущее время от TimeProvider; локальные часы сервера не используются.</param>
    /// <returns>Русское сообщение ошибки либо null.</returns>
    public static string? ValidateStart(DateOnly date, TimeOnly start, DateTimeOffset nowUtc, TimeZoneInfo salonTimeZone)
    {
        // Крайние DateOnly Npgsql может представлять как бесконечные даты. Для записи они не поддерживаются.
        if (date == DateOnly.MinValue || date == DateOnly.MaxValue)
            return "Выберите дату между 0001-01-02 и 9999-12-30.";
        if (start.Ticks % (30 * TimeSpan.TicksPerMinute) != 0)
            return "Начало записи должно соответствовать сетке 30 минут: часы и минуты :00 или :30 без секунд.";

        var localStart = date.ToDateTime(start, DateTimeKind.Unspecified);
        // При переводе часов не угадываем, какое из двух одинаковых местных времён имелось в виду.
        if (salonTimeZone.IsInvalidTime(localStart) || salonTimeZone.IsAmbiguousTime(localStart))
            return "Выбранное местное время неоднозначно или не существует из-за перевода часов.";
        if (new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, salonTimeZone)) < nowUtc)
            return "Нельзя создать запись на прошедшую дату или время.";
        return null;
    }

    /// <summary>Создаёт подтверждённую запись из уже проверенного свободного слота.</summary>
    public static Booking Create(int masterId, int serviceId, string clientName, string clientPhone,
        DateOnly date, AvailableSlot slot, DateTimeOffset createdAtUtc) => new()
    {
        MasterId = masterId,
        ServiceId = serviceId,
        ClientName = clientName.Trim(),
        ClientPhone = clientPhone.Trim(),
        Date = date,
        StartTime = slot.StartTime,
        EndTime = slot.EndTime,
        Status = BookingStatus.Confirmed,
        CreatedAtUtc = createdAtUtc.ToUniversalTime()
    };

    /// <summary>Не допускает запись через перевод часов: локальная длительность должна совпадать с фактической.</summary>
    public static string? ValidateTimeRange(DateOnly date, AvailableSlot slot, TimeZoneInfo salonTimeZone)
    {
        var start = date.ToDateTime(slot.StartTime, DateTimeKind.Unspecified);
        var end = date.ToDateTime(slot.EndTime, DateTimeKind.Unspecified);
        return salonTimeZone.IsInvalidTime(end) || salonTimeZone.IsAmbiguousTime(end)
            || salonTimeZone.GetUtcOffset(start) != salonTimeZone.GetUtcOffset(end)
            ? "Интервал записи затрагивает перевод часов. Выберите другое время."
            : null;
    }

    /// <summary>Определяет статусы, которые сохраняют занятость времени, включая историю оказанных услуг.</summary>
    public static bool BlocksTime(BookingStatus status) => status is BookingStatus.Confirmed or BookingStatus.Completed;

    /// <summary>Проверяет [start, end): 10:00–11:00 не пересекается с 11:00–12:00.</summary>
    public static bool Overlaps(TimeOnly firstStart, TimeOnly firstEnd, TimeOnly secondStart, TimeOnly secondEnd) =>
        firstStart < secondEnd && secondStart < firstEnd;

    /// <summary>Разрешает только Confirmed → Cancelled/Completed; повтор того же действия идемпотентен.</summary>
    public static bool CanChangeStatus(BookingStatus current, BookingStatus target) =>
        target is BookingStatus.Cancelled or BookingStatus.Completed
        && (current == BookingStatus.Confirmed || current == target);

    /// <summary>Убирает занятые варианты начала, не пересчитывая рабочие часы повторно.</summary>
    /// <param name="bookings">Записи того же мастера и календарного дня.</param>
    public static IReadOnlyList<AvailableSlot> ExcludeOccupiedSlots(IReadOnlyList<AvailableSlot> slots,
        IReadOnlyCollection<Booking> bookings) => slots.Where(slot => !bookings.Any(booking =>
            BlocksTime(booking.Status) && Overlaps(slot.StartTime, slot.EndTime, booking.StartTime, booking.EndTime)))
        .ToList();
}
