namespace Slotly.Api.Dtos;

/// <summary>Документирует существующий JSON ошибок: безопасное русское сообщение без внутренних исключений.</summary>
public sealed record ErrorResponse(string Message);
