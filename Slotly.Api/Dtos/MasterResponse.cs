namespace Slotly.Api.Dtos;

/// <summary>Данные мастера.</summary>
public sealed record MasterResponse(
    int Id,
    string FirstName,
    string LastName,
    string? Description,
    bool IsActive);
