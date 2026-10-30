using Slotly.Domain.Entities;

namespace Slotly.Domain.Scheduling;

public static class SalonScheduleRules
{
    public static string? Validate(ISalonSchedule schedule)
    {
        if (!schedule.IsWorkingDay)
            return schedule.StartTime is not null || schedule.EndTime is not null
                ? "В выходной день часы работы салона должны отсутствовать."
                : null;

        if (schedule.StartTime is null || schedule.EndTime is null)
            return "Укажите время начала и окончания работы салона.";

        if (schedule.StartTime >= schedule.EndTime)
            return "Время начала работы салона должно быть меньше времени окончания. Переход через полночь запрещён.";

        return null;
    }

    public static SalonWorkingHours GetEffectiveSchedule(DateOnly date,
        SalonWorkSchedule? weeklySchedule, SalonScheduleException? scheduleException)
    {
        // Выходной в исключении также полностью заменяет регулярный график.
        ISalonSchedule? schedule = scheduleException?.Date == date
            ? scheduleException
            : weeklySchedule?.DayOfWeek == date.DayOfWeek ? weeklySchedule : null;

        return schedule is { IsWorkingDay: true }
            ? new SalonWorkingHours(true, schedule.StartTime, schedule.EndTime)
            : new SalonWorkingHours(false, null, null);
    }
}

public sealed record SalonWorkingHours(bool IsWorkingDay, TimeOnly? StartTime, TimeOnly? EndTime);
