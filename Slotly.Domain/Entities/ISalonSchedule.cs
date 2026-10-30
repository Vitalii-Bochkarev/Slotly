namespace Slotly.Domain.Entities;

public interface ISalonSchedule
{
    bool IsWorkingDay { get; }
    TimeOnly? StartTime { get; }
    TimeOnly? EndTime { get; }
}
