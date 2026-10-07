namespace Slotly.Api.Dtos;

/// <summary>Данные услуги.</summary>
public sealed record ServiceResponse(
    int Id,
    string Name,
    string? Description,
    int DurationMinutes,
    decimal Price,
    bool IsActive);
