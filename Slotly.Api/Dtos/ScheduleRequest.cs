using System.ComponentModel.DataAnnotations;
using Slotly.Domain.Entities;

namespace Slotly.Api.Dtos;

/// <summary>Часы смены в местном времени мастера. Для выходного все часы и смещение отсутствуют.</summary>
public sealed class ScheduleRequest : IScheduleShift
{
    /// <summary>Рабочий день; значение обязательно.</summary>
    [Required(ErrorMessage = "Укажите, является ли день рабочим.")]
    public bool? IsWorkingDay { get; set; }
    bool IScheduleShift.IsWorkingDay => IsWorkingDay == true;
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    /// <summary>0 — окончание в день начала, 1 — на следующий день. Для выходного — null.</summary>
    public int? EndDayOffset { get; set; }
    /// <summary>Первое вхождение времени внутри смены, начиная с её начала.</summary>
    public TimeOnly? BreakStartTime { get; set; }
    /// <summary>Если меньше начала перерыва, окончание перерыва приходится на следующий день.</summary>
    public TimeOnly? BreakEndTime { get; set; }
}
