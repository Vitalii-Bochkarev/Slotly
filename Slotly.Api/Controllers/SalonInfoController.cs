using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Dtos;

namespace Slotly.Api.Controllers;

/// <summary>Даёт клиенту семантику местного времени без доступа к административным расписаниям.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/salon/info")]
[Tags("Информация о салоне")]
public sealed class SalonInfoController(TimeZoneInfo salonTimeZone, TimeProvider clock) : ControllerBase
{
    /// <summary>Возвращает IANA-идентификатор зоны и текущую дату салона, независимо от часов браузера.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(SalonInfoResponse), StatusCodes.Status200OK)]
    public ActionResult<SalonInfoResponse> Get()
    {
        // Windows-настройка зоны также допустима backend; браузеру возвращаем совместимый IANA ID.
        var zoneId = salonTimeZone.HasIanaId ? salonTimeZone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(salonTimeZone.Id, out var ianaId) ? ianaId
            : throw new InvalidOperationException("Не удалось определить IANA-часовой пояс салона.");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), salonTimeZone).DateTime);
        return Ok(new SalonInfoResponse(zoneId, today));
    }
}
