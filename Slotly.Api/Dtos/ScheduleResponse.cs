namespace Slotly.Api.Dtos;

public sealed record WorkScheduleResponse(int MasterId, DayOfWeek DayOfWeek, bool IsWorkingDay,
    TimeOnly? StartTime, TimeOnly? EndTime, int? EndDayOffset, TimeOnly? BreakStartTime, TimeOnly? BreakEndTime);

public sealed record ScheduleExceptionResponse(int MasterId, DateOnly Date, bool IsWorkingDay,
    TimeOnly? StartTime, TimeOnly? EndTime, int? EndDayOffset, TimeOnly? BreakStartTime, TimeOnly? BreakEndTime);
