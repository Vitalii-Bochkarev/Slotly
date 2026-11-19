namespace Slotly.Api.Dtos;

/// <summary>Публичные несекретные настройки времени единственного салона.</summary>
public sealed record SalonInfoResponse(string TimeZoneId, DateOnly Today);
