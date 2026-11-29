using Microsoft.Extensions.Options;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Worker.Telegram;

/// <summary>Отправляет задания, пришедшие к сроку, включая суточные напоминания.</summary>
internal sealed class ReminderService(IServiceScopeFactory scopes, IOptions<TelegramOptions> options,
    ITelegramClient client, TimeProvider clock, ILogger<ReminderService> logger) : BackgroundService
{
    /// <summary>Извлекает задания ограниченными порциями и сохраняет результат доставки.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = options.Value.NotificationIntervalSeconds;
            try
            {
                for (var i = 0; i < 20 && !stoppingToken.IsCancellationRequested; i++)
                {
                    var outcome = await DispatchAsync(stoppingToken);
                    if (outcome is null) break;
                    if (outcome > 0)
                    {
                        pause = Math.Max(pause, outcome.Value);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                logger.LogWarning("Telegram notification pass failed. Category=storage-or-session");
            }

            await Task.Delay(TimeSpan.FromSeconds(pause), stoppingToken);
        }
    }

    /// <summary>Обрабатывает одну аренду. После отмены хоста аренда восстанавливается по сроку.</summary>
    internal async Task<int?> DispatchAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<NotificationQueue>();
        var task = await queue.ClaimAsync(TimeSpan.FromSeconds(options.Value.SendTimeoutSeconds + 60), token);
        if (task is null) return null;

        if (await queue.PrepareAsync(task, token) is not { } message)
        {
            await queue.FinishAsync(task, NotificationStatus.Cancelled, null, token);
            return 0;
        }
        if (task.Attempts > 8)
        {
            await queue.FinishAsync(task, NotificationStatus.Failed, null, token);
            return 0;
        }

        try
        {
            await client.SendAsync(message.ChatId, message.Text, token);
            await queue.FinishAsync(task, NotificationStatus.Sent, null, token);
            return 0;
        }
        catch (TelegramFailure error)
        {
            var retry = error.Code is 0 or 408 or 429 || error.Code >= 500;
            var delay = error.Code == 429 ? Math.Clamp(error.RetryAfter > 0 ? error.RetryAfter : 10, 1, 86400)
                : Math.Min(300, 5 << Math.Min(task.Attempts, 6));
            var status = retry && task.Attempts < 8 ? NotificationStatus.Pending : NotificationStatus.Failed;
            await queue.FinishAsync(task, status,
                status == NotificationStatus.Pending ? clock.GetUtcNow().AddSeconds(delay) : null, token);
            logger.LogWarning("Telegram notification failed. BookingId={BookingId} Kind={Kind} Code={Code} Status={Status}",
                task.BookingId, task.Kind, error.Code, status);
            return error.Code == 429 ? delay : 0;
        }
    }
}
