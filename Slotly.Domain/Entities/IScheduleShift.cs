namespace Slotly.Domain.Entities;

public interface IScheduleShift
{
    bool IsWorkingDay { get; }
    TimeOnly? StartTime { get; }
    TimeOnly? EndTime { get; }
    int? EndDayOffset { get; }
    TimeOnly? BreakStartTime { get; }
    TimeOnly? BreakEndTime { get; }
}
