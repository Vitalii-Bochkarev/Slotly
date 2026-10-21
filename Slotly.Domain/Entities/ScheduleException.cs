namespace Slotly.Domain.Entities;

public class ScheduleException : IScheduleShift
{
    public int Id { get; set; }
    public int MasterId { get; set; }
    public Master Master { get; set; } = null!;
    public DateOnly Date { get; set; }
    public bool IsWorkingDay { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public int? EndDayOffset { get; set; }
    public TimeOnly? BreakStartTime { get; set; }
    public TimeOnly? BreakEndTime { get; set; }
}
