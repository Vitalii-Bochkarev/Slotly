using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;

namespace Slotly.Domain.Availability;

/// <summary>Рассчитывает рабочие слоты без EF Core и HTTP, включая остаток вчерашней ночной смены.</summary>
public static class AvailabilityCalculator
{
    private const long DayTicks = TimeSpan.TicksPerDay;
    private const long SlotStepTicks = 30 * TimeSpan.TicksPerMinute;

    /// <summary>Пересекает часы салона с частями смен без перерывов и размещает услуги на сетке 30 минут.</summary>
    /// <returns>Альтернативные интервалы услуги в выбранном календарном дне; занятость проверяется отдельно.</returns>
    public static IReadOnlyList<AvailableSlot> Calculate(int durationMinutes, SalonWorkingHours salonHours,
        IScheduleShift? currentShift, IScheduleShift? previousShift)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationMinutes);
        ValidateShift(currentShift);
        ValidateShift(previousShift);
        if (!salonHours.IsWorkingDay)
            return [];
        if (salonHours.StartTime is null || salonHours.EndTime is null
            || salonHours.StartTime >= salonHours.EndTime)
            throw new ArgumentException("Некорректные часы работы салона.", nameof(salonHours));

        var salonInterval = new TimeInterval(salonHours.StartTime.Value.Ticks, salonHours.EndTime.Value.Ticks);
        var workingIntervals = new List<TimeInterval>();
        AddWorkingIntervals(workingIntervals, previousShift, -DayTicks, salonInterval);
        AddWorkingIntervals(workingIntervals, currentShift, 0, salonInterval);
        var mergedIntervals = MergeIntervals(workingIntervals);
        var durationTicks = (long)durationMinutes * TimeSpan.TicksPerMinute;
        var slots = new List<AvailableSlot>();

        foreach (var interval in mergedIntervals)
        {
            var firstStart = ((interval.Start + SlotStepTicks - 1) / SlotStepTicks) * SlotStepTicks;
            for (var start = firstStart; start + durationTicks <= interval.End; start += SlotStepTicks)
                slots.Add(new AvailableSlot(new TimeOnly(start), new TimeOnly(start + durationTicks)));
        }

        return slots;
    }

    private static void ValidateShift(IScheduleShift? shift)
    {
        if (shift is not null && ScheduleRules.Validate(shift) is { } error)
            throw new ArgumentException(error, nameof(shift));
    }

    private static void AddWorkingIntervals(List<TimeInterval> intervals, IScheduleShift? shift,
        long dayOffset, TimeInterval salonInterval)
    {
        if (shift is not { IsWorkingDay: true })
            return;

        var start = dayOffset + shift.StartTime!.Value.Ticks;
        var end = dayOffset + shift.EndTime!.Value.Ticks + shift.EndDayOffset!.Value * DayTicks;
        if (shift.BreakStartTime is not { } breakStart || shift.BreakEndTime is not { } breakEnd)
        {
            AddIntersection(intervals, new TimeInterval(start, end), salonInterval);
            return;
        }

        // Перерыв привязан к дате начала смены, даже если попадает на следующий день.
        var breakStartTicks = dayOffset + breakStart.Ticks
            + (breakStart < shift.StartTime.Value ? DayTicks : 0);
        var breakEndTicks = breakStartTicks + breakEnd.Ticks - breakStart.Ticks
            + (breakEnd < breakStart ? DayTicks : 0);
        AddIntersection(intervals, new TimeInterval(start, breakStartTicks), salonInterval);
        AddIntersection(intervals, new TimeInterval(breakEndTicks, end), salonInterval);
    }

    private static void AddIntersection(List<TimeInterval> intervals, TimeInterval shift, TimeInterval salon)
    {
        var start = Math.Max(shift.Start, salon.Start);
        var end = Math.Min(shift.End, salon.End);
        if (start < end)
            intervals.Add(new TimeInterval(start, end));
    }

    private static List<TimeInterval> MergeIntervals(List<TimeInterval> intervals)
    {
        var merged = new List<TimeInterval>();
        foreach (var interval in intervals.OrderBy(interval => interval.Start))
        {
            // Соприкасающиеся части дают непрерывное рабочее время без промежутка.
            if (merged.Count > 0 && interval.Start <= merged[^1].End)
                merged[^1] = new TimeInterval(merged[^1].Start, Math.Max(merged[^1].End, interval.End));
            else
                merged.Add(interval);
        }
        return merged;
    }

    private readonly record struct TimeInterval(long Start, long End);
}

/// <summary>Один вариант записи в пределах дня; границы полуоткрытые [StartTime, EndTime).</summary>
public sealed record AvailableSlot(TimeOnly StartTime, TimeOnly EndTime);
