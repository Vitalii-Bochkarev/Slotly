using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Slotly.Domain.Entities;

namespace Slotly.Api.Dtos;

/// <summary>Часы работы салона в местном времени, без перехода через полночь.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SalonScheduleRequest : ISalonSchedule
{
    [Required(ErrorMessage = "Укажите, является ли день рабочим.")]
    public bool? IsWorkingDay { get; set; }
    bool ISalonSchedule.IsWorkingDay => IsWorkingDay == true;
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
}
