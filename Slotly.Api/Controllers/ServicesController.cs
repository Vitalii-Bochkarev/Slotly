using Microsoft.AspNetCore.Authorization;
using Slotly.Api.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
