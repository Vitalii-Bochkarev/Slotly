using Slotly.Domain.Entities;

namespace Slotly.Domain.Availability;

public static class AvailabilityRules
{
    public static IScheduleShift? GetEffectiveShift(DateOnly date, IReadOnlyCollection<WorkSchedule> schedules,
        IReadOnlyCollection<ScheduleException> exceptions) =>
        (IScheduleShift?)exceptions.SingleOrDefault(exception => exception.Date == date)
        ?? schedules.SingleOrDefault(schedule => schedule.DayOfWeek == date.DayOfWeek);

    public static string? Validate(Master master, Service service, bool providesService)
    {
        if (!master.IsActive)
            return "Мастер неактивен.";
        if (!service.IsActive)
            return "Услуга неактивна.";
        if (!providesService)
            return "Мастер не оказывает выбранную услугу.";
        if (service.DurationMinutes <= 0)
            return "Длительность услуги должна быть больше 0 минут.";

        return null;
    }
}
