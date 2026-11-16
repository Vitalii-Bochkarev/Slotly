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

/// <summary>Недельные часы единственного салона и полные замены графика на дату.</summary>
[Authorize(Policy = AccessPolicies.Administrator)]
[ApiController]
[Route("api/salon")]
[Tags("Расписание салона")]
public sealed class SalonSchedulesController(SlotlyDbContext dbContext) : ControllerBase
{
    /// <summary>Получить недельный график. Отсутствующий день означает, что салон закрыт.</summary>
    [HttpGet("schedule")]
    [ProducesResponseType(typeof(List<SalonWorkScheduleResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<SalonWorkScheduleResponse>>> GetScheduleAsync(CancellationToken cancellationToken)
    {
        return Ok(await dbContext.SalonWorkSchedules.AsNoTracking()
            .OrderBy(schedule => schedule.DayOfWeek)
            .Select(schedule => new SalonWorkScheduleResponse(schedule.DayOfWeek, schedule.IsWorkingDay,
                schedule.StartTime, schedule.EndTime))
            .ToListAsync(cancellationToken));
    }

    /// <summary>Создать или заменить день недели: 0 — воскресенье, 6 — суббота.</summary>
    [HttpPut("schedule/{dayOfWeek}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PutScheduleAsync(string dayOfWeek, SalonScheduleRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryParseDayOfWeek(dayOfWeek, out var parsedDay))
            return InvalidDayOfWeek();
        if (ValidateRequest(request) is { } error)
            return BadRequest(new { message = error });

        var schedule = await dbContext.SalonWorkSchedules
            .SingleOrDefaultAsync(schedule => schedule.DayOfWeek == parsedDay, cancellationToken);
        if (schedule is null)
        {
            schedule = new SalonWorkSchedule { DayOfWeek = parsedDay };
            dbContext.SalonWorkSchedules.Add(schedule);
        }

        schedule.IsWorkingDay = request.IsWorkingDay!.Value;
        schedule.StartTime = request.StartTime;
        schedule.EndTime = request.EndTime;
        return await SaveChangesAsync(cancellationToken);
    }

    /// <summary>Удалить регулярный график дня. Без исключения этот день будет закрытым.</summary>
    [HttpDelete("schedule/{dayOfWeek}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DeleteScheduleAsync(string dayOfWeek, CancellationToken cancellationToken)
    {
        if (!TryParseDayOfWeek(dayOfWeek, out var parsedDay))
            return InvalidDayOfWeek();

        await dbContext.SalonWorkSchedules.Where(schedule => schedule.DayOfWeek == parsedDay)
            .ExecuteDeleteAsync(cancellationToken);
        return NoContent();
    }

    /// <summary>Получить все исключения по датам.</summary>
    [HttpGet("schedule-exceptions")]
    [ProducesResponseType(typeof(List<SalonScheduleExceptionResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<SalonScheduleExceptionResponse>>> GetExceptionsAsync(CancellationToken cancellationToken)
    {
        return Ok(await dbContext.SalonScheduleExceptions.AsNoTracking()
            .OrderBy(exception => exception.Date)
            .Select(exception => new SalonScheduleExceptionResponse(exception.Date, exception.IsWorkingDay,
                exception.StartTime, exception.EndTime))
            .ToListAsync(cancellationToken));
    }

    /// <summary>Заменить регулярный график на дату выходным или особыми часами работы.</summary>
    [HttpPut("schedule-exceptions/{date}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PutExceptionAsync(string date, SalonScheduleRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryParseDate(date, out var parsedDate))
            return InvalidDate();
        if (ValidateRequest(request) is { } error)
            return BadRequest(new { message = error });

        var scheduleException = await dbContext.SalonScheduleExceptions
            .SingleOrDefaultAsync(exception => exception.Date == parsedDate, cancellationToken);
        if (scheduleException is null)
        {
            scheduleException = new SalonScheduleException { Date = parsedDate };
            dbContext.SalonScheduleExceptions.Add(scheduleException);
        }

        scheduleException.IsWorkingDay = request.IsWorkingDay!.Value;
        scheduleException.StartTime = request.StartTime;
        scheduleException.EndTime = request.EndTime;
        return await SaveChangesAsync(cancellationToken);
    }

    /// <summary>Удалить исключение, восстановив действие регулярного графика.</summary>
    [HttpDelete("schedule-exceptions/{date}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DeleteExceptionAsync(string date, CancellationToken cancellationToken)
    {
        if (!TryParseDate(date, out var parsedDate))
            return InvalidDate();

        await dbContext.SalonScheduleExceptions.Where(exception => exception.Date == parsedDate)
            .ExecuteDeleteAsync(cancellationToken);
        return NoContent();
    }

    /// <summary>Получить часы работы на дату ГГГГ-ММ-ДД с учётом исключения.</summary>
    [HttpGet("schedule/{date}")]
    [ProducesResponseType(typeof(SalonScheduleExceptionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SalonScheduleExceptionResponse>> GetEffectiveScheduleAsync(string date,
        CancellationToken cancellationToken)
    {
        if (!TryParseDate(date, out var parsedDate))
            return InvalidDate();

        var scheduleException = await dbContext.SalonScheduleExceptions.AsNoTracking()
            .SingleOrDefaultAsync(exception => exception.Date == parsedDate, cancellationToken);
        var weeklySchedule = scheduleException is null
            ? await dbContext.SalonWorkSchedules.AsNoTracking()
                .SingleOrDefaultAsync(schedule => schedule.DayOfWeek == parsedDate.DayOfWeek, cancellationToken)
            : null;
        var hours = SalonScheduleRules.GetEffectiveSchedule(parsedDate, weeklySchedule, scheduleException);
        return Ok(new SalonScheduleExceptionResponse(parsedDate, hours.IsWorkingDay, hours.StartTime, hours.EndTime));
    }

    private static string? ValidateRequest(SalonScheduleRequest request) => request.IsWorkingDay is null
        ? "Укажите, является ли день рабочим."
        : SalonScheduleRules.Validate(request);

    private static bool TryParseDayOfWeek(string value, out DayOfWeek dayOfWeek) =>
        Enum.TryParse(value, true, out dayOfWeek) && Enum.IsDefined(dayOfWeek);

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private BadRequestObjectResult InvalidDayOfWeek() =>
        BadRequest(new { message = "Некорректный день недели. Используйте число от 0 до 6 или название дня на английском." });

    private BadRequestObjectResult InvalidDate() =>
        BadRequest(new { message = "Некорректная дата. Используйте существующую дату в формате ГГГГ-ММ-ДД." });

    private async Task<IActionResult> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return NoContent();
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "График был изменён другим запросом. Повторите запрос." });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "График был удалён другим запросом. Повторите запрос." });
        }
    }
}
