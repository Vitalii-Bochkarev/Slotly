using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Slotly.Contracts;

namespace Slotly.Infrastructure.Messaging;

/// <summary>Переиспользует AMQP-соединение и последовательно работает с каналом под одним семафором.</summary>
public sealed class RabbitMqBookingEventPublisher(IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqBookingEventPublisher> logger) : IBookingEventPublisher, IAsyncDisposable
{
    /// <summary>Durable topic exchange принимает события и маршрутизирует по имени факта.</summary>
    public const string Exchange = "slotly.events";
    /// <summary>Durable classic queue сохраняет события для будущего Worker; single-node не обеспечивает HA.</summary>
    public const string Queue = "slotly.booking-events";
    private readonly SemaphoreSlim gate = new(1, 1);
    private IConnection? connection;
    private IChannel? channel;
    private bool disposed;

    /// <inheritdoc />
    public async Task PublishAsync(BookingEvent message, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.Value.PublishTimeoutSeconds));
        await gate.WaitAsync(deadline.Token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await EnsureChannelAsync(deadline.Token);
            var properties = new BasicProperties
            {
                MessageId = message.EventId.ToString("D"), Type = message.EventType,
                ContentType = "application/json", ContentEncoding = "utf-8", Persistent = true
            };
            // Tracking v7 ожидает confirm и бросает PublishException на nack/basic.return.
            // mandatory предотвращает молчаливый успех при отсутствии binding.
            await channel!.BasicPublishAsync(Exchange, message.EventType, mandatory: true, properties,
                JsonSerializer.SerializeToUtf8Bytes(message, message.GetType()), deadline.Token);
        }
        catch
        {
            // Следующий вызов откроет транспорт заново и объявит топологию.
            // Повтор этой отправки мог бы создать дубль при потере подтверждения.
            await ResetAsync();
            throw;
        }
        finally { gate.Release(); }
    }

    private async Task EnsureChannelAsync(CancellationToken token)
    {
        if (connection?.IsOpen == true && channel?.IsOpen == true) return;
        await ResetAsync();
        var o = options.Value;
        var timeout = TimeSpan.FromSeconds(o.PublishTimeoutSeconds);
        var factory = new ConnectionFactory
        {
            HostName = o.HostName, Port = o.Port, VirtualHost = o.VirtualHost, UserName = o.UserName, Password = o.Password,
            AutomaticRecoveryEnabled = false, TopologyRecoveryEnabled = false,
            RequestedConnectionTimeout = timeout, HandshakeContinuationTimeout = timeout, ContinuationTimeout = timeout
        };
        connection = await factory.CreateConnectionAsync("slotly-api-publisher", token);
        channel = await connection.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), token);
        // Повторное объявление безопасно только для совпадающих параметров. 406 — ошибка,
        // а не повод удалять существующую очередь и её данные.
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: token);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "classic" }, cancellationToken: token);
        await channel.QueueBindAsync(Queue, Exchange, "booking.*", cancellationToken: token);
    }

    private async Task ResetAsync()
    {
        var oldChannel = channel;
        var oldConnection = connection;
        channel = null;
        connection = null;
        if (oldConnection is not null)
        {
            // Таймаут CloseAsync отдельный, поскольку срок публикации мог уже истечь.
            var closeTimeout = TimeSpan.FromSeconds(1);
            using var closeDeadline = new CancellationTokenSource(closeTimeout);
            await ReleaseAsync("close-connection", () => new ValueTask(oldConnection.CloseAsync(
                200, "Publisher reset", closeTimeout, abort: true, closeDeadline.Token)));
        }

        // Сбой одного шага не должен пропустить следующий или заменить исходную ошибку отправки.
        if (oldChannel is not null)
            await ReleaseAsync("dispose-channel", oldChannel.DisposeAsync);
        if (oldConnection is not null)
            await ReleaseAsync("dispose-connection", oldConnection.DisposeAsync);
    }

    private async ValueTask ReleaseAsync(string step, Func<ValueTask> release)
    {
        try
        {
            await release();
        }
        catch (Exception)
        {
            // Ошибка клиента может содержать настройки соединения. Пишем только имя шага.
            logger.LogWarning("RabbitMQ transport cleanup failed: Step={CleanupStep}", step);
        }
    }

    /// <summary>DI вызывает освобождение singleton при остановке; незавершённые публикации используют тот же gate.</summary>
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try { disposed = true; await ResetAsync(); }
        finally { gate.Release(); }
    }
}
