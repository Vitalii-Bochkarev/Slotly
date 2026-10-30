namespace Slotly.Domain.Entities;

public class SalonWorkSchedule : ISalonSchedule
{
    public int Id { get; set; }
    public DayOfWeek DayOfWeek { get; set; }
    public bool IsWorkingDay { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
}
