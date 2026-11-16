using Microsoft.AspNetCore.Authorization;
using Slotly.Api.Authentication;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Dtos;
using Slotly.Infrastructure.Availability;

namespace Slotly.Api.Controllers;

/// <summary>Свободные варианты начала записи с учётом графика и занятости, без гарантии резервации.</summary>
[AllowAnonymous]
[ApiController]
[Route("api/availability")]
[Tags("Доступное время записи")]
public sealed class AvailabilityController(AvailabilityService availabilityService) : ControllerBase
{
    /// <summary>Получить свободные варианты начала с шагом 30 минут. Результат не резервирует время.</summary>
    /// <remarks>200 может содержать пустой список. Учитываются график салона, смены и перерывы мастера,
    /// а также Confirmed и Completed. Дата — местная дата салона в формате ГГГГ-ММ-ДД.
    /// Между GET и POST слот может занять другой клиент: окончательную защиту выполняет PostgreSQL.</remarks>
    [HttpGet]
    [ProducesResponseType(typeof(AvailabilityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AvailabilityResponse>> GetAvailabilityAsync([FromQuery] int masterId,
        [FromQuery] int serviceId, [FromQuery] string? date, CancellationToken cancellationToken)
    {
        if (masterId <= 0 || serviceId <= 0)
            return BadRequest(new { message = "Идентификаторы мастера и услуги должны быть положительными числами." });
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
            return BadRequest(new { message = "Укажите существующую дату в формате ГГГГ-ММ-ДД." });

        var result = await availabilityService.GetAvailabilityAsync(masterId, serviceId, parsedDate, cancellationToken);
        if (result.Status == AvailabilityStatus.NotFound)
            return NotFound(new { message = result.Message });
        if (result.Status == AvailabilityStatus.Conflict)
            return Conflict(new { message = result.Message });

        var slots = result.Slots!.Select(slot => new AvailableSlotResponse(slot.StartTime, slot.EndTime)).ToList();
        return Ok(new AvailabilityResponse(parsedDate, masterId, serviceId, result.DurationMinutes, slots));
    }
}
