namespace Slotly.Domain.Entities;

public class SalonScheduleException : ISalonSchedule
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public bool IsWorkingDay { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
}
