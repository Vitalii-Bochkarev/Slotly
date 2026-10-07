namespace Slotly.Api.Dtos;

/// <summary>Данные для создания или обновления мастера.</summary>
public sealed class MasterRequest
{
    /// <summary>Имя мастера, минимум два символа.</summary>
    public string? FirstName { get; set; }

    /// <summary>Фамилия мастера, минимум два символа.</summary>
    public string? LastName { get; set; }

    /// <summary>Описание мастера.</summary>
    public string? Description { get; set; }
}
