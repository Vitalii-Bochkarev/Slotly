using Microsoft.AspNetCore.Authorization;
using Slotly.Api.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Api.Controllers;

/// <summary>Управление мастерами и назначенными им услугами.</summary>
[Authorize(Policy = AccessPolicies.Administrator)]
[ApiController]
[Route("api/masters")]
[Tags("Мастера")]
public sealed class MastersController(SlotlyDbContext dbContext) : ControllerBase
{
    /// <summary>Получить список всех мастеров, включая неактивных.</summary>
    [AllowAnonymous]
    [HttpGet(Name = "GetMasters")]
    [ProducesResponseType(typeof(List<MasterResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<MasterResponse>>> GetAll()
    {
        var masters = await dbContext.Masters
            .AsNoTracking()
            .OrderBy(master => master.Id)
            .Select(master => new MasterResponse(
                master.Id, master.FirstName, master.LastName, master.Description, master.IsActive))
            .ToListAsync();

        return Ok(masters);
    }

    /// <summary>Получить мастера по идентификатору.</summary>
    [AllowAnonymous]
    [HttpGet("{id:int}", Name = "GetMasterById")]
    [ProducesResponseType(typeof(MasterResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MasterResponse>> GetById(int id)
    {
        var master = await dbContext.Masters
            .AsNoTracking()
            .Where(master => master.Id == id)
            .Select(master => new MasterResponse(
                master.Id, master.FirstName, master.LastName, master.Description, master.IsActive))
            .FirstOrDefaultAsync();

        return master is null ? NotFound(new { message = "Мастер не найден." }) : Ok(master);
    }

    /// <summary>Создать мастера.</summary>
    [HttpPost(Name = "CreateMaster")]
    [ProducesResponseType(typeof(MasterResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MasterResponse>> Create(MasterRequest request)
    {
        var validationError = Validate(request);
        if (validationError is not null)
            return BadRequest(new { message = validationError });

        var master = new Master
        {
            FirstName = request.FirstName!.Trim(),
            LastName = request.LastName!.Trim(),
            Description = request.Description
        };

        dbContext.Masters.Add(master);
        await dbContext.SaveChangesAsync();

        var response = ToResponse(master);
        return CreatedAtAction(nameof(GetById), new { id = master.Id }, response);
    }

    /// <summary>Обновить данные мастера.</summary>
    [HttpPut("{id:int}", Name = "UpdateMaster")]
    [ProducesResponseType(typeof(MasterResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MasterResponse>> Update(int id, MasterRequest request)
    {
        var validationError = Validate(request);
        if (validationError is not null)
            return BadRequest(new { message = validationError });

        var master = await dbContext.Masters.FindAsync(id);
        if (master is null)
            return NotFound(new { message = "Мастер не найден." });

        master.FirstName = request.FirstName!.Trim();
        master.LastName = request.LastName!.Trim();
        master.Description = request.Description;
        await dbContext.SaveChangesAsync();

        return Ok(ToResponse(master));
    }

    /// <summary>Деактивировать мастера без удаления записи и связей.</summary>
    [HttpDelete("{id:int}", Name = "DeactivateMaster")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(int id)
    {
        var master = await dbContext.Masters.FindAsync(id);
        if (master is null)
            return NotFound(new { message = "Мастер не найден." });

        master.IsActive = false;
        await dbContext.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Повторно активировать существующего мастера, сохранив его ID, назначения и расписания.</summary>
    /// <remarks>Меняется только IsActive мастера. Связанный User, его активность и права остаются прежними.</remarks>
    [HttpPatch("{id:int}/activate", Name = "ActivateMaster")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ActivateAsync(int id, CancellationToken cancellationToken)
    {
        var changed = await dbContext.Masters.Where(master => master.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(master => master.IsActive, true), cancellationToken);
        return changed == 0 ? NotFound(new { message = "Мастер не найден." }) : NoContent();
    }

    /// <summary>Получить услуги мастера.</summary>
    [AllowAnonymous]
    [HttpGet("{masterId:int}/services", Name = "GetMasterServices")]
    [ProducesResponseType(typeof(List<ServiceResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<ServiceResponse>>> GetServices(int masterId)
    {
        if (!await dbContext.Masters.AnyAsync(master => master.Id == masterId))
            return NotFound(new { message = "Мастер не найден." });

        var services = await dbContext.MasterServices
            .AsNoTracking()
            .Where(masterService => masterService.MasterId == masterId)
            .OrderBy(masterService => masterService.ServiceId)
            .Select(masterService => new ServiceResponse(
                masterService.Service.Id,
                masterService.Service.Name,
                masterService.Service.Description,
                masterService.Service.DurationMinutes,
                masterService.Service.Price,
                masterService.Service.IsActive))
            .ToListAsync();

        return Ok(services);
    }

    /// <summary>Назначить активную услугу активному мастеру.</summary>
    [HttpPost("{masterId:int}/services/{serviceId:int}", Name = "AssignServiceToMaster")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AssignService(int masterId, int serviceId)
    {
        var master = await dbContext.Masters
            .AsNoTracking()
            .Where(master => master.Id == masterId)
            .Select(master => new { master.IsActive })
            .FirstOrDefaultAsync();
        if (master is null)
            return NotFound(new { message = "Мастер не найден." });
        if (!master.IsActive)
            return BadRequest(new { message = "Нельзя назначить услугу неактивному мастеру." });

        var service = await dbContext.Services
            .AsNoTracking()
            .Where(service => service.Id == serviceId)
            .Select(service => new { service.IsActive })
            .FirstOrDefaultAsync();
        if (service is null)
            return NotFound(new { message = "Услуга не найдена." });
        if (!service.IsActive)
            return BadRequest(new { message = "Нельзя назначить неактивную услугу." });

        if (await dbContext.MasterServices.AnyAsync(
                masterService => masterService.MasterId == masterId && masterService.ServiceId == serviceId))
            return Conflict(new { message = "Услуга уже назначена мастеру." });

        dbContext.MasterServices.Add(new MasterService { MasterId = masterId, ServiceId = serviceId });
        try
        {
            await dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException exception) when
            (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Услуга уже назначена мастеру." });
        }

        return NoContent();
    }

    /// <summary>Убрать услугу у мастера.</summary>
    [HttpDelete("{masterId:int}/services/{serviceId:int}", Name = "RemoveServiceFromMaster")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveService(int masterId, int serviceId)
    {
        var masterService = await dbContext.MasterServices.FindAsync(masterId, serviceId);
        if (masterService is null)
            return NotFound(new { message = "Услуга не назначена этому мастеру." });

        dbContext.MasterServices.Remove(masterService);
        await dbContext.SaveChangesAsync();
        return NoContent();
    }

    private static MasterResponse ToResponse(Master master) =>
        new(master.Id, master.FirstName, master.LastName, master.Description, master.IsActive);

    private static string? Validate(MasterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FirstName) || request.FirstName.Trim().Length < 2)
            return "Имя мастера обязательно и должно содержать минимум 2 символа.";
        if (string.IsNullOrWhiteSpace(request.LastName) || request.LastName.Trim().Length < 2)
            return "Фамилия мастера обязательна и должна содержать минимум 2 символа.";
        return null;
    }
}
