using Npgsql;

namespace Slotly.Infrastructure.Persistence;

/// <summary>Проверяет параметры без подключения к БД и исключает диагностическую выдачу значений SQL.</summary>
public static class PostgresConnectionSettings
{
    /// <summary>Возвращает параметры с явно выключенными подробностями ошибок и логированием значений параметров.</summary>
    public static string? Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(value);
            if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Database)) return null;
            settings.IncludeErrorDetail = false;
            settings.LogParameters = false;
            return settings.ConnectionString;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            // Ошибка разбора строки подключения может содержать её фрагмент.
            return null;
        }
    }

    /// <summary>Требует явного хоста и базы. Ошибка содержит только имя ключа конфигурации.</summary>
    public static string Require(string? value) => Sanitize(value)
        ?? throw new InvalidOperationException("Некорректен ConnectionStrings:DefaultConnection. Укажите PostgreSQL Host и Database.");
}
