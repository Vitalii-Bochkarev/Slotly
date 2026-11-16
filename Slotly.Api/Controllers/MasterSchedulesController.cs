using Microsoft.AspNetCore.Authorization;
using Slotly.Api.Authentication;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Api.Controllers;

/// <summary>Регулярное расписание и исключения по дате. Смена относится к дню начала.</summary>
[Authorize(Policy = AccessPolicies.Administrator)]
[ApiController]
[Route("api/masters/{masterId:int}")]
[Tags("Расписание мастеров")]
public sealed class MasterSchedulesController(SlotlyDbContext dbContext) : ControllerBase
{
    /// <summary>Получить недельное расписание, включая явно заданные выходные.</summary>
    [HttpGet("schedule")]
    [ProducesResponseType(typeof(List<WorkScheduleResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<WorkScheduleResponse>>> GetSchedule(int masterId, CancellationToken cancellationToken)
    {
        if (!await dbContext.Masters.AnyAsync(m => m.Id == masterId, cancellationToken))
            return NotFound(new { message = "Мастер не найден." });
        return Ok(await dbContext.WorkSchedules.AsNoTracking().Where(s => s.MasterId == masterId)
            .OrderBy(s => s.DayOfWeek)
            .Select(s => new WorkScheduleResponse(s.MasterId, s.DayOfWeek, s.IsWorkingDay,
                s.StartTime, s.EndTime, s.EndDayOffset, s.BreakStartTime, s.BreakEndTime))
            .ToListAsync(cancellationToken));
    }

    /// <summary>Создать или заменить расписание дня недели: 0 — воскресенье, 6 — суббота.</summary>
    [HttpPut("schedule/{dayOfWeek}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public Task<IActionResult> PutSchedule(int masterId, string dayOfWeek, ScheduleRequest request, CancellationToken cancellationToken) =>
        ChangeSchedule(masterId, dayOfWeek, null, request, cancellationToken);

    /// <summary>Удалить расписание дня недели. Отсутствие записи означает отсутствие смены.</summary>
    [HttpDelete("schedule/{dayOfWeek}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public Task<IActionResult> DeleteSchedule(int masterId, string dayOfWeek, CancellationToken cancellationToken) =>
        ChangeSchedule(masterId, dayOfWeek, null, null, cancellationToken);

    /// <summary>Получить все исключения мастера по датам.</summary>
    [HttpGet("schedule-exceptions")]
    [ProducesResponseType(typeof(List<ScheduleExceptionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<ScheduleExceptionResponse>>> GetExceptions(int masterId, CancellationToken cancellationToken)
    {
        if (!await dbContext.Masters.AnyAsync(m => m.Id == masterId, cancellationToken))
            return NotFound(new { message = "Мастер не найден." });
        return Ok(await dbContext.ScheduleExceptions.AsNoTracking().Where(e => e.MasterId == masterId)
            .OrderBy(e => e.Date)
            .Select(e => new ScheduleExceptionResponse(e.MasterId, e.Date, e.IsWorkingDay,
                e.StartTime, e.EndTime, e.EndDayOffset, e.BreakStartTime, e.BreakEndTime))
            .ToListAsync(cancellationToken));
    }

    /// <summary>Заменить смену дня исключением. Дата в формате ГГГГ-ММ-ДД.</summary>
    /// <remarks>Исключение заменяет всю смену, начинающуюся в дату, и не обрезает смену предыдущего дня.</remarks>
    [HttpPut("schedule-exceptions/{date}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public Task<IActionResult> PutException(int masterId, string date, ScheduleRequest request, CancellationToken cancellationToken) =>
        ChangeSchedule(masterId, null, date, request, cancellationToken);

    /// <summary>Удалить исключение и восстановить действие недельного расписания.</summary>
    [HttpDelete("schedule-exceptions/{date}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public Task<IActionResult> DeleteException(int masterId, string date, CancellationToken cancellationToken) =>
        ChangeSchedule(masterId, null, date, null, cancellationToken);

    private async Task<IActionResult> ChangeSchedule(int masterId, string? dayOfWeek, string? date,
        ScheduleRequest? request, CancellationToken cancellationToken)
    {
        DayOfWeek parsedDay = default;
        DateOnly parsedDate = default;
        if (dayOfWeek is not null && (!Enum.TryParse(dayOfWeek, true, out parsedDay) || !Enum.IsDefined(parsedDay)))
            return BadRequest(new { message = "Некорректный день недели. Используйте число от 0 до 6 или название дня на английском." });
        if (date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate))
            return BadRequest(new { message = "Некорректная дата. Используйте существующую дату в формате ГГГГ-ММ-ДД." });
        if (request is not null)
        {
            var error = request.IsWorkingDay is null ? "Укажите, является ли день рабочим." : ScheduleRules.Validate(request);
            if (error is not null)
                return BadRequest(new { message = error });
        }

        // Блокировка одной строки мастера сериализует изменения обеих таблиц и проверку пересечений.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var masters = await dbContext.Masters.FromSqlInterpolated(
            $"SELECT * FROM \"Masters\" WHERE \"Id\" = {masterId} FOR UPDATE").ToListAsync(cancellationToken);
        var master = masters.SingleOrDefault();
        if (master is null)
            return NotFound(new { message = "Мастер не найден." });
        if (!master.IsActive)
            return BadRequest(new { message = "Нельзя изменять расписание неактивного мастера." });

        var schedules = await dbContext.WorkSchedules.Where(s => s.MasterId == masterId).ToListAsync(cancellationToken);
        var exceptions = await dbContext.ScheduleExceptions.Where(e => e.MasterId == masterId).ToListAsync(cancellationToken);
        if (dayOfWeek is not null)
        {
            var schedule = schedules.SingleOrDefault(s => s.DayOfWeek == parsedDay);
            if (request is null)
            {
                if (schedule is not null)
                {
                    schedules.Remove(schedule);
                    dbContext.WorkSchedules.Remove(schedule);
                }
            }
            else
            {
                if (schedule is null)
                {
                    schedule = new WorkSchedule { MasterId = masterId, DayOfWeek = parsedDay };
                    schedules.Add(schedule);
                    dbContext.WorkSchedules.Add(schedule);
                }
                schedule.IsWorkingDay = request.IsWorkingDay!.Value;
                schedule.StartTime = request.StartTime;
                schedule.EndTime = request.EndTime;
                schedule.EndDayOffset = request.EndDayOffset;
                schedule.BreakStartTime = request.BreakStartTime;
                schedule.BreakEndTime = request.BreakEndTime;
            }
        }
        else
        {
            var exception = exceptions.SingleOrDefault(e => e.Date == parsedDate);
            if (request is null)
            {
                if (exception is not null)
                {
                    exceptions.Remove(exception);
                    dbContext.ScheduleExceptions.Remove(exception);
                }
            }
            else
            {
                if (exception is null)
                {
                    exception = new ScheduleException { MasterId = masterId, Date = parsedDate };
                    exceptions.Add(exception);
                    dbContext.ScheduleExceptions.Add(exception);
                }
                exception.IsWorkingDay = request.IsWorkingDay!.Value;
                exception.StartTime = request.StartTime;
                exception.EndTime = request.EndTime;
                exception.EndDayOffset = request.EndDayOffset;
                exception.BreakStartTime = request.BreakStartTime;
                exception.BreakEndTime = request.BreakEndTime;
            }
        }

        if (ScheduleRules.HasConflicts(schedules, exceptions))
            return Conflict(new { message = "Рабочие смены мастера пересекаются. Проверьте соседние дни и исключения." });
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Расписание для этого дня или даты уже существует. Повторите запрос." });
        }
        return NoContent();
    }
}
