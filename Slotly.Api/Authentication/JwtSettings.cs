using Microsoft.Extensions.Options;

namespace Slotly.Api.Authentication;

/// <summary>JWT HS256: Base64-ключ минимум 32 байта, срок 1–120 минут, допуск часов 15 секунд.</summary>
public sealed class JwtSettings
{
    public string SigningKeyBase64 { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public int LifetimeMinutes { get; set; } = 30;
    public static TimeSpan ClockSkew => TimeSpan.FromSeconds(15);
}

/// <summary>Проверяет конфигурацию до обработки запросов, не включая значения в сообщения.</summary>
public sealed class JwtSettingsValidator : IValidateOptions<JwtSettings>
{
    /// <summary>Называет ошибочную настройку, но никогда не возвращает ключ.</summary>
    public ValidateOptionsResult Validate(string? name, JwtSettings options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Issuer)) errors.Add("Jwt:Issuer обязателен.");
        if (string.IsNullOrWhiteSpace(options.Audience)) errors.Add("Jwt:Audience обязателен.");
        if (options.LifetimeMinutes is < 1 or > 120) errors.Add("Jwt:LifetimeMinutes должен быть от 1 до 120.");
        try
        {
            if (Convert.FromBase64String(options.SigningKeyBase64).Length < 32)
                errors.Add("Jwt:SigningKeyBase64 должен кодировать не менее 32 байт.");
        }
        catch (FormatException) { errors.Add("Jwt:SigningKeyBase64 должен быть корректным Base64."); }
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
