using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Telegram;

/// <summary>Параметры выдачи ссылки в API и Telegram Worker. Реквизиты используются только в Worker.</summary>
public sealed class TelegramOptions
{
    public bool Enabled { get; set; }
    public string BotUsername { get; set; } = "";
    public string BotToken { get; set; } = "";
    public int LinkLifetimeMinutes { get; set; } = 30;
    public int PollTimeoutSeconds { get; set; } = 25;
    public int NotificationIntervalSeconds { get; set; } = 5;
    public int SendTimeoutSeconds { get; set; } = 10;

    /// <summary>Проверяет формат имени, используемого исключительно как сегмент пути t.me.</summary>
    public bool ValidLinkOptions() => LinkLifetimeMinutes is >= 1 and <= 1440
        && Regex.IsMatch(BotUsername, @"\A[A-Za-z][A-Za-z0-9_]{1,28}[Bb][Oo][Tt]\z");

    /// <summary>Регистрирует настройки и проверяет необходимые поля для текущего процесса.</summary>
    public static void Register(IServiceCollection services, IConfiguration configuration, bool worker = false)
    {
        services.AddOptions<TelegramOptions>().Bind(configuration.GetSection("Telegram"))
            .Validate(o => !o.Enabled || o.ValidLinkOptions() && (!worker ||
                Regex.IsMatch(o.BotToken, @"\A[0-9]{1,20}:[A-Za-z0-9_-]{16,128}\z")
                && o.PollTimeoutSeconds is >= 1 and <= 50 && o.NotificationIntervalSeconds is >= 1 and <= 300
                && o.SendTimeoutSeconds is >= 1 and <= 30), "Некорректны параметры Telegram.")
            .ValidateOnStart();
    }
}

/// <summary>Кодирует 256 случайных бит в параметр Telegram start и сохраняет только SHA-256.</summary>
public static class TelegramToken
{
    /// <summary>Формирует пару строки для одноразового ответа и записи для текущей транзакции бронирования.</summary>
    public static (string Url, TelegramLinkToken Token) Issue(Booking booking, DateTimeOffset now, TelegramOptions options)
    {
        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return ($"https://t.me/{options.BotUsername}?start={raw}", new TelegramLinkToken
        {
            Booking = booking, TokenHash = Hash(raw)!, CreatedAtUtc = now, ExpiresAtUtc = now.AddMinutes(options.LinkLifetimeMinutes)
        });
    }

    /// <summary>Проверяет алфавит и длину перед вычислением отпечатка.</summary>
    public static string? Hash(string raw) => raw.Length == 43
        && raw.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw))) : null;
}
