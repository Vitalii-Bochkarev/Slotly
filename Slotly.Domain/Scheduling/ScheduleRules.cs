using Slotly.Domain.Entities;

namespace Slotly.Domain.Scheduling;

public static class ScheduleRules
{
    private const long Day = TimeSpan.TicksPerDay;

    public static string? Validate(IScheduleShift shift)
    {
        if (!shift.IsWorkingDay)
            return shift.StartTime is not null || shift.EndTime is not null || shift.EndDayOffset is not null
                || shift.BreakStartTime is not null || shift.BreakEndTime is not null
                ? "В выходной день часы смены и перерыва должны отсутствовать." : null;

        if (shift.StartTime is null || shift.EndTime is null || shift.EndDayOffset is not (0 or 1))
            return "Укажите начало, окончание смены и смещение дня окончания: 0 или 1.";

        var start = shift.StartTime.Value.Ticks;
        var end = shift.EndTime.Value.Ticks + shift.EndDayOffset.Value * Day;
        if (end <= start || end - start > Day)
            return "Продолжительность смены должна быть больше нуля и не превышать 24 часов.";

        if (shift.BreakStartTime.HasValue != shift.BreakEndTime.HasValue)
            return "Укажите обе границы перерыва.";
        if (shift.BreakStartTime is { } breakStart && shift.BreakEndTime is { } breakEnd)
        {
            var pauseStart = breakStart.Ticks + (breakStart.Ticks < start ? Day : 0);
            var pauseEnd = pauseStart - breakStart.Ticks + breakEnd.Ticks
                + (breakEnd < breakStart ? Day : 0);
            if (pauseEnd <= pauseStart || pauseStart < start || pauseEnd > end)
                return "Перерыв должен иметь положительную длительность и целиком находиться внутри смены.";
        }
        return null;
    }

    public static bool Overlaps(IScheduleShift first, long firstDay, IScheduleShift second, long secondDay)
    {
        if (!first.IsWorkingDay || !second.IsWorkingDay)
            return false;
        var firstStart = firstDay * Day + first.StartTime!.Value.Ticks;
        var firstEnd = firstDay * Day + first.EndTime!.Value.Ticks + first.EndDayOffset!.Value * Day;
        var secondStart = secondDay * Day + second.StartTime!.Value.Ticks;
        var secondEnd = secondDay * Day + second.EndTime!.Value.Ticks + second.EndDayOffset!.Value * Day;
        return firstStart < secondEnd && secondStart < firstEnd;
    }

    // Сначала проверяется самостоятельная недельная сетка, затем даты с исключениями и их соседи.
    public static bool HasConflicts(IReadOnlyCollection<WorkSchedule> schedules,
        IReadOnlyCollection<ScheduleException> exceptions)
    {
        foreach (var first in schedules)
        foreach (var second in schedules)
        foreach (var weekOffset in new[] { -7, 0, 7 })
        {
            if (ReferenceEquals(first, second) && weekOffset == 0)
                continue;
            if (Overlaps(first, (int)first.DayOfWeek, second, (int)second.DayOfWeek + weekOffset))
                return true;
        }

        var weekly = schedules.ToDictionary(s => s.DayOfWeek);
        var dated = exceptions.ToDictionary(e => e.Date.DayNumber);
        IScheduleShift? Effective(int dayNumber) => dated.TryGetValue(dayNumber, out var exception)
            ? exception
            : weekly.GetValueOrDefault((DayOfWeek)((dayNumber + 1) % 7));

        foreach (var dayNumber in dated.Keys)
        foreach (var left in new[] { dayNumber - 1, dayNumber })
        {
            if (left < 0 || left >= DateOnly.MaxValue.DayNumber)
                continue;
            var first = Effective(left);
            var second = Effective(left + 1);
            if (first is not null && second is not null && Overlaps(first, left, second, left + 1))
                return true;
        }
        return false;
    }
}
