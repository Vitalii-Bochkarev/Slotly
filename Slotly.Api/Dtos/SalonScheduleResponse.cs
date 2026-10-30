namespace Slotly.Api.Dtos;

public sealed record SalonWorkScheduleResponse(DayOfWeek DayOfWeek, bool IsWorkingDay,
    TimeOnly? StartTime, TimeOnly? EndTime);

public sealed record SalonScheduleExceptionResponse(DateOnly Date, bool IsWorkingDay,
    TimeOnly? StartTime, TimeOnly? EndTime);
