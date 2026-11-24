using Microsoft.AspNetCore.Authorization;
using Slotly.Api.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Api.Controllers;

/// <summary>Управление услугами.</summary>
[Authorize(Policy = AccessPolicies.Administrator)]
[ApiController]
[Route("api/services")]
[Tags("Услуги")]
public sealed class ServicesController(SlotlyDbContext dbContext) : ControllerBase
{
    /// <summary>Получить список всех услуг, включая неактивные.</summary>
    [AllowAnonymous]
    [HttpGet(Name = "GetServices")]
    [ProducesResponseType(typeof(List<ServiceResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<ServiceResponse>>> GetAll()
    {
        var services = await dbContext.Services
            .AsNoTracking()
            .OrderBy(service => service.Id)
            .Select(service => new ServiceResponse(
                service.Id, service.Name, service.Description,
                service.DurationMinutes, service.Price, service.IsActive))
            .ToListAsync();

        return Ok(services);
    }

    /// <summary>Получить услугу по идентификатору.</summary>
    [AllowAnonymous]
    [HttpGet("{id:int}", Name = "GetServiceById")]
    [ProducesResponseType(typeof(ServiceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ServiceResponse>> GetById(int id)
    {
        var service = await dbContext.Services
            .AsNoTracking()
            .Where(service => service.Id == id)
            .Select(service => new ServiceResponse(
                service.Id, service.Name, service.Description,
                service.DurationMinutes, service.Price, service.IsActive))
            .FirstOrDefaultAsync();

        return service is null ? NotFound(new { message = "Услуга не найдена." }) : Ok(service);
    }

    /// <summary>Создать услугу.</summary>
    [HttpPost(Name = "CreateService")]
    [ProducesResponseType(typeof(ServiceResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ServiceResponse>> Create(ServiceRequest request)
    {
        var validationError = Validate(request);
        if (validationError is not null)
            return BadRequest(new { message = validationError });

        var service = new Service
        {
            Name = request.Name!.Trim(),
            Description = request.Description,
            DurationMinutes = request.DurationMinutes,
            Price = request.Price
        };

        dbContext.Services.Add(service);
        await dbContext.SaveChangesAsync();

        var response = ToResponse(service);
        return CreatedAtAction(nameof(GetById), new { id = service.Id }, response);
    }

    /// <summary>Обновить данные услуги.</summary>
    [HttpPut("{id:int}", Name = "UpdateService")]
    [ProducesResponseType(typeof(ServiceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ServiceResponse>> Update(int id, ServiceRequest request)
    {
        var validationError = Validate(request);
        if (validationError is not null)
            return BadRequest(new { message = validationError });

        var service = await dbContext.Services.FindAsync(id);
        if (service is null)
            return NotFound(new { message = "Услуга не найдена." });

        service.Name = request.Name!.Trim();
        service.Description = request.Description;
        service.DurationMinutes = request.DurationMinutes;
        service.Price = request.Price;
        await dbContext.SaveChangesAsync();

        return Ok(ToResponse(service));
    }

    /// <summary>Деактивировать услугу без удаления записи и связей.</summary>
    [HttpDelete("{id:int}", Name = "DeactivateService")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(int id)
    {
        var service = await dbContext.Services.FindAsync(id);
        if (service is null)
            return NotFound(new { message = "Услуга не найдена." });

        service.IsActive = false;
        await dbContext.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Повторно активировать существующую услугу без изменения ID, назначений и других справочников.</summary>
    [HttpPatch("{id:int}/activate", Name = "ActivateService")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ActivateAsync(int id, CancellationToken cancellationToken)
    {
        var changed = await dbContext.Services.Where(service => service.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(service => service.IsActive, true), cancellationToken);
        return changed == 0 ? NotFound(new { message = "Услуга не найдена." }) : NoContent();
    }

    /// <summary>Окончательно удалить только неактивную услугу без записей любого статуса и назначений мастерам.</summary>
    /// <remarks>409 объясняет причину запрета. Связи не снимаются автоматически; история никогда не удаляется каскадно.</remarks>
    [HttpDelete("{id:int}/permanent", Name = "PermanentlyDeleteService")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeletePermanentlyAsync(int id, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        // FOR UPDATE сериализует активацию/удаление и конфликтует с KEY SHARE при проверке FK нового
        // назначения или бронирования. Проверки и DELETE выполняются под одной блокировкой строки.
        var services = await dbContext.Services.FromSqlInterpolated(
            $"SELECT * FROM \"Services\" WHERE \"Id\" = {id} FOR UPDATE").ToListAsync(cancellationToken);
        var service = services.SingleOrDefault();
        if (service is null)
            return NotFound(new { message = "Услуга не найдена." });
        if (service.IsActive)
            return Conflict(new { message = "Сначала деактивируйте услугу." });
        if (await dbContext.Bookings.AnyAsync(booking => booking.ServiceId == id, cancellationToken))
            return Conflict(new { message = "Услуга используется в записях." });
        if (await dbContext.MasterServices.AnyAsync(link => link.ServiceId == id, cancellationToken))
            return Conflict(new { message = "Сначала снимите назначения услуги мастерам." });

        dbContext.Services.Remove(service);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation } postgres
            && postgres.ConstraintName is "FK_Bookings_Services_ServiceId" or "FK_MasterServices_Services_ServiceId")
        {
            // Exists даёт понятную раннюю ошибку, но не заменяет RESTRICT в БД.
            // Отклонённый DELETE полностью откатывается; данные и имена constraints наружу не выдаются.
            await transaction.RollbackAsync(cancellationToken);
            var reason = postgres.ConstraintName == "FK_Bookings_Services_ServiceId"
                ? "Услуга используется в записях." : "Сначала снимите назначения услуги мастерам.";
            return Conflict(new { message = reason });
        }
        return NoContent();
    }

    private static ServiceResponse ToResponse(Service service) =>
        new(service.Id, service.Name, service.Description,
            service.DurationMinutes, service.Price, service.IsActive);

    private static string? Validate(ServiceRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length < 2)
            return "Название услуги обязательно и должно содержать минимум 2 символа.";
        if (request.DurationMinutes <= 0)
            return "Длительность услуги должна быть больше 0 минут.";
        if (request.Price < 0)
            return "Цена услуги не может быть отрицательной.";
        // PostgreSQL numeric(12,2) оставляет десять цифр до запятой. Без проверки корректный JSON
        // с большей ценой проходил в БД и давал 500 вместо ожидаемой ошибки входных данных.
        if (request.Price > 9_999_999_999.99m)
            return "Цена услуги не может превышать 9 999 999 999,99.";
        return null;
    }
}
