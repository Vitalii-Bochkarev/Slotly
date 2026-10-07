using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Api.Controllers;

/// <summary>Управление услугами.</summary>
[ApiController]
[Route("api/services")]
[Tags("Услуги")]
public sealed class ServicesController(SlotlyDbContext dbContext) : ControllerBase
{
    /// <summary>Получить список всех услуг, включая неактивные.</summary>
    [HttpGet(Name = "GetServices")]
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
    [HttpGet("{id:int}", Name = "GetServiceById")]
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
        return null;
    }
}
