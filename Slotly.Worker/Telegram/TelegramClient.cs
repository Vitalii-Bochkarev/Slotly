using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Worker.Telegram;

/// <summary>Результат API без URL, payload и необработанных исключений транспорта.</summary>
internal sealed class TelegramFailure(int code, int retryAfter = 0) : Exception("Ошибка Telegram API.")
{
    public int Code { get; } = code;
    public int RetryAfter { get; } = retryAfter;
}

/// <summary>Минимальные данные, необходимые для обработки личного сообщения.</summary>
internal sealed record TelegramUpdate(
    [property: JsonPropertyName("update_id")] long Id,
    [property: JsonPropertyName("message")] TelegramMessage? Message);
internal sealed record TelegramMessage(TelegramChat Chat, string? Text);
internal sealed record TelegramChat(long Id, string Type);

/// <summary>Подменяемая граница Telegram Bot API.</summary>
internal interface ITelegramClient
{
    /// <summary>Выполняет long polling разрешённых типов обновлений.</summary>
    Task<TelegramUpdate[]> PollAsync(long? offset, CancellationToken token);

    /// <summary>Посылает обычный текст без интерпретации пользовательских данных как разметки.</summary>
    Task SendAsync(long chatId, string text, CancellationToken token);
}

/// <summary>Типизированный клиент двух методов Bot API, без стандартного HTTP-логгера фабрики.</summary>
internal sealed class TelegramClient(HttpClient http, IOptions<TelegramOptions> options) : ITelegramClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public Task<TelegramUpdate[]> PollAsync(long? offset, CancellationToken token) =>
        CallAsync<TelegramUpdate[]>("getUpdates", new
        {
            offset, timeout = options.Value.PollTimeoutSeconds, allowed_updates = new[] { "message" }
        }, options.Value.PollTimeoutSeconds + 10, token);

    /// <inheritdoc />
    public Task SendAsync(long chatId, string text, CancellationToken token) =>
        CallAsync<JsonElement>("sendMessage", new { chat_id = chatId, text },
            options.Value.SendTimeoutSeconds, token);

    private async Task<T> CallAsync<T>(string method, object payload, int timeoutSeconds, CancellationToken token)
    {
        if (!options.Value.Enabled) throw new TelegramFailure(0);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            // Bot API требует секрет в пути. URI создаётся только внутри этого клиента и не передаётся в ILogger.
            using var response = await http.PostAsJsonAsync(
                $"https://api.telegram.org/bot{options.Value.BotToken}/{method}", payload, Json, timeout.Token);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode && status != 429) throw new TelegramFailure(status);
            try
            {
                using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token),
                    cancellationToken: timeout.Token);
                var root = body.RootElement;
                var retryAfter = root.TryGetProperty("parameters", out var parameters) &&
                    parameters.TryGetProperty("retry_after", out var retry) && retry.TryGetInt32(out var seconds) ? seconds : 0;
                if (status == 429) throw new TelegramFailure(429, retryAfter);
                if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
                    && root.TryGetProperty("result", out var result))
                    return result.Deserialize<T>(Json) ?? throw new TelegramFailure(0);
                var code = root.TryGetProperty("error_code", out var error) && error.TryGetInt32(out var value) ? value : 0;
                throw new TelegramFailure(code, retryAfter);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw new TelegramFailure(status == 429 ? 429 : 0);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            // Текст HttpRequestException может содержать URI с токеном.
            throw new TelegramFailure(0);
        }
    }
}
