using System.Text.Json.Serialization;

namespace Slotly.Api.Dtos;

/// <summary>Данные создания. Окончание, статус и UTC-время создания определяет только сервер.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BookingRequest
{
    public int MasterId { get; set; }
    public int ServiceId { get; set; }
    public string? ClientName { get; set; }
    public string? ClientPhone { get; set; }
    public string? Date { get; set; }
    public string? StartTime { get; set; }
}
