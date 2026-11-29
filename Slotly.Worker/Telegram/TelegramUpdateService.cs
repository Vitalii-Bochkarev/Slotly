using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Worker.Telegram;

/// <summary>Принимает обновления одного бота под сессионной блокировкой PostgreSQL.</summary>
internal sealed class TelegramUpdateService(IServiceScopeFactory scopes, IOptions<TelegramOptions> options,
    ITelegramClient client, ILogger<TelegramUpdateService> logger) : BackgroundService
{
    /// <summary>Обрабатывает обновления последовательно и сдвигает offset после выполнения команды.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        var botId = options.Value.BotToken.Split(':', 2)[0];
        var lockKey = BinaryPrimitives.ReadInt32BigEndian(SHA256.HashData(Encoding.ASCII.GetBytes(botId)));
        long? offset = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = 5;
            try
            {
                await using var leaseScope = scopes.CreateAsyncScope();
                var db = leaseScope.ServiceProvider.GetRequiredService<SlotlyDbContext>();
                // Используем непулируемую сессию, чтобы выход из метода гарантированно освободил блокировку.
                var config = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Pooling = false };
                await using var connection = new NpgsqlConnection(config.ConnectionString);
                await connection.OpenAsync(stoppingToken);
                await using var acquire = new NpgsqlCommand("SELECT pg_try_advisory_lock(12012, @key)", connection);
                acquire.Parameters.AddWithValue("key", lockKey);
                if (await acquire.ExecuteScalarAsync(stoppingToken) is true)
                {
                    await using var ping = new NpgsqlCommand("SELECT 1", connection);
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        await ping.ExecuteScalarAsync(stoppingToken);
                        var updates = await client.PollAsync(offset, stoppingToken);
                        await ping.ExecuteScalarAsync(stoppingToken);
                        foreach (var update in updates.OrderBy(x => x.Id))
                        {
                            await ping.ExecuteScalarAsync(stoppingToken);
                            await using var scope = scopes.CreateAsyncScope();
                            var commands = scope.ServiceProvider.GetRequiredService<TelegramCommands>();
                            var response = await commands.ExecuteAsync(update.Message, stoppingToken);
                            // Мутация команды уже сохранена. Сбой ответа не должен повредить очередь updates.
                            offset = update.Id + 1;
                            if (response is not null)
                                await client.SendAsync(update.Message!.Chat.Id, response, stoppingToken);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (TelegramFailure error)
            {
                pause = error.Code == 429 ? Math.Clamp(error.RetryAfter > 0 ? error.RetryAfter : 10, 1, 86400) : 10;
                logger.LogWarning("Telegram polling paused. Code={Code}", error.Code);
            }
            catch (Exception)
            {
                logger.LogWarning("Telegram polling paused. Category=storage-or-session");
            }

            await Task.Delay(TimeSpan.FromSeconds(pause), stoppingToken);
        }
    }
}
