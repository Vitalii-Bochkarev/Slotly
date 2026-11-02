namespace Slotly.Api.Dtos;

public sealed record AvailabilityResponse(DateOnly Date, int MasterId, int ServiceId, int DurationMinutes,
    IReadOnlyList<AvailableSlotResponse> Slots);

public sealed record AvailableSlotResponse(TimeOnly StartTime, TimeOnly EndTime);
