namespace Slotly.Api.Dtos;

/// <summary>Данные для создания или обновления услуги.</summary>
public sealed class ServiceRequest
{
    /// <summary>Название услуги, минимум два символа.</summary>
    public string? Name { get; set; }

    /// <summary>Описание услуги.</summary>
    public string? Description { get; set; }

    /// <summary>Длительность услуги в минутах, больше нуля.</summary>
    public int DurationMinutes { get; set; }

    /// <summary>Цена услуги, не меньше нуля.</summary>
    public decimal Price { get; set; }
}
