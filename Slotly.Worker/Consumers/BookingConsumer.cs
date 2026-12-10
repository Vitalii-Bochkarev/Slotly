using System.Threading.Channels;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Slotly.Infrastructure.Messaging;
using Slotly.Worker.Configuration;

namespace Slotly.Worker.Consumers;

/// <summary>Владеет одной AMQP-сессией и последовательно применяет решения об обработке.</summary>
internal sealed class BookingConsumer(IOptions<WorkerRabbitMqOptions> options, DeliveryProcessor processor,
    IHostApplicationLifetime lifetime, ILogger<BookingConsumer> logger) : BackgroundService
{
    private const int MaxBodyBytes = 16 * 1024;

    /// <summary>Указывает, что обработка остановлена из-за ошибки и процесс должен вернуть код 1.</summary>
    public bool Failed { get; private set; }

    /// <summary>Открывает одну подписку за попытку, дожидаясь освобождения прежней сессии.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("Booking consumer disabled");
            return;
        }

        // ApplicationStopping приходит и при Ctrl+C. ExecuteAsync token также поддерживает StopAsync службы.
        using var stopSource = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        var stop = stopSource.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (!await RunSessionAsync(settings, stop))
                {
                    Fail("handler-failed");
                    return;
                }
                if (!stop.IsCancellationRequested) LogReconnect("subscription-ended", settings);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (OperationInterruptedException error) when (error.ShutdownReason?.ReplyCode == 406)
            {
                Fail("topology-conflict");
                return;
            }
            catch (Exception error) when (error is BrokerUnreachableException or PublishException or OperationInterruptedException
                or AlreadyClosedException or IOException or TimeoutException or OperationCanceledException
                or System.Net.Sockets.SocketException)
            {
                if (stop.IsCancellationRequested) return;
                LogReconnect("transport-unavailable", settings);
            }
            catch (Exception)
            {
                Fail("unexpected-consumer-error");
                return;
            }

            try { await Task.Delay(TimeSpan.FromSeconds(settings.ReconnectDelaySeconds), stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        }
    }

    private async Task<bool> RunSessionAsync(WorkerRabbitMqOptions settings, CancellationToken stop)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var timeout = TimeSpan.FromSeconds(settings.ConnectionTimeoutSeconds);
        setup.CancelAfter(timeout);
        var factory = new ConnectionFactory
        {
            HostName = settings.HostName, Port = settings.Port, VirtualHost = settings.VirtualHost,
            UserName = settings.UserName, Password = settings.Password,
            AutomaticRecoveryEnabled = false, TopologyRecoveryEnabled = false, ConsumerDispatchConcurrency = 1,
            RequestedConnectionTimeout = timeout, HandshakeContinuationTimeout = timeout, ContinuationTimeout = timeout
        };
        var connection = await factory.CreateConnectionAsync("slotly-worker", setup.Token);
        IChannel? channel = null;
        try
        {
            channel = await connection.CreateChannelAsync(new CreateChannelOptions(
                publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), setup.Token);
            await BookingEventTopology.DeclareAsync(channel, setup.Token);
            await channel.QueueDeclareAsync(BookingEventTopology.DeadLetterQueue, durable: true, exclusive: false,
                autoDelete: false, arguments: new Dictionary<string, object?> { ["x-queue-type"] = "classic" },
                cancellationToken: setup.Token);
            await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: settings.PrefetchCount, global: false, setup.Token);
            return await ConsumeAsync(channel, settings, setup.Token, stop);
        }
        finally
        {
            // Закрытие транспорта возвращает все unacked доставки, включая буфер prefetch.
            await CloseAsync(connection, channel);
        }
    }

    private async Task<bool> ConsumeAsync(IChannel channel, WorkerRabbitMqOptions settings, CancellationToken setup,
        CancellationToken stop)
    {
        var inbox = Channel.CreateBounded<Delivery>(new BoundedChannelOptions(settings.PrefetchCount)
        {
            // Завершение записи могут сигнализировать и callback клиента, и токен остановки хоста.
            SingleReader = true, FullMode = BoundedChannelFullMode.Wait
        });
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var drain = new CancellationTokenSource();
        using var stopRegistration = stop.Register(() =>
        {
            drain.CancelAfter(TimeSpan.FromSeconds(settings.DrainTimeoutSeconds));
            stopping.TrySetResult();
            inbox.Writer.TryComplete();
        });
        var consumer = new AsyncEventingBasicConsumer(channel);
        Task OnShutdown(object sender, ShutdownEventArgs args)
        {
            lost.TrySetResult();
            inbox.Writer.TryComplete();
            return Task.CompletedTask;
        }
        Task OnUnregistered(object sender, ConsumerEventArgs args)
        {
            if (!stop.IsCancellationRequested)
            {
                lost.TrySetResult();
                inbox.Writer.TryComplete();
            }
            return Task.CompletedTask;
        }
        consumer.ShutdownAsync += OnShutdown;
        consumer.UnregisteredAsync += OnUnregistered;
        Task OnDelivery(object sender, BasicDeliverEventArgs args)
        {
            if (stop.IsCancellationRequested || lost.Task.IsCompleted) return Task.CompletedTask;
            // Память Body принадлежит клиенту и годна только до завершения callback.
            var oversized = args.Body.Length > MaxBodyBytes;
            if (!inbox.Writer.TryWrite(new Delivery(args.DeliveryTag, args.Exchange, args.RoutingKey, args.BasicProperties.Type,
                args.BasicProperties.MessageId, args.BasicProperties.ContentType, args.BasicProperties.ContentEncoding,
                oversized ? ReadOnlyMemory<byte>.Empty : args.Body.ToArray(), oversized)) && !stop.IsCancellationRequested)
            {
                lost.TrySetResult();
                inbox.Writer.TryComplete();
            }
            return Task.CompletedTask;
        }
        consumer.ReceivedAsync += OnDelivery;

        try
        {
            var tag = await channel.BasicConsumeAsync(BookingEventTopology.Queue, autoAck: false, consumer, setup);
            logger.LogInformation("Booking consumer subscribed: Queue={Queue} PrefetchCount={PrefetchCount}",
                BookingEventTopology.Queue, settings.PrefetchCount);

            while (!stop.IsCancellationRequested && !lost.Task.IsCompleted)
            {
                if (!await inbox.Reader.WaitToReadAsync() || stop.IsCancellationRequested || lost.Task.IsCompleted)
                    break;
                if (!inbox.Reader.TryRead(out var delivery)) continue;

                // Обработчик не получает канал. Только этот цикл выполняет AMQP-команды.
                using var handling = CancellationTokenSource.CreateLinkedTokenSource(drain.Token);
                var result = processor.ProcessAsync(delivery, handling.Token);
                var completed = await Task.WhenAny(result, stopping.Task, lost.Task);
                if (completed == lost.Task || lost.Task.IsCompleted)
                {
                    handling.Cancel();
                    // Не запускаем новую подписку, пока прежний обработчик выполняет прикладную работу.
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(settings.DrainTimeoutSeconds));
                    try { await result.WaitAsync(deadline.Token); return true; }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return false; }
                }

                if (stop.IsCancellationRequested)
                {
                    // BasicCancel прекращает новые доставки. Успешный текущий Handler всё ещё может получить ACK.
                    await channel.BasicCancelAsync(tag, noWait: false, drain.Token);
                    var disposition = await result.WaitAsync(drain.Token);
                    await SettleAsync(channel, delivery, disposition, drain.Token);
                    return true;
                }

                var outcome = await result;
                using var settlement = CancellationTokenSource.CreateLinkedTokenSource(drain.Token);
                settlement.CancelAfter(TimeSpan.FromSeconds(settings.ConnectionTimeoutSeconds));
                await SettleAsync(channel, delivery, outcome, settlement.Token);
            }

            if (stop.IsCancellationRequested && channel.IsOpen)
                await channel.BasicCancelAsync(tag, noWait: false, drain.Token);
            return true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            if (drain.IsCancellationRequested)
                logger.LogWarning("Booking consumer drain deadline reached");
            return true;
        }
        finally
        {
            consumer.ReceivedAsync -= OnDelivery;
            consumer.ShutdownAsync -= OnShutdown;
            consumer.UnregisteredAsync -= OnUnregistered;
            inbox.Writer.TryComplete();
        }
    }

    private static async Task SettleAsync(IChannel channel, Delivery delivery, Disposition outcome, CancellationToken token)
    {
        if (outcome == Disposition.Interrupted) return;
        if (outcome != Disposition.Ack)
        {
            // Основную очередь можно использовать без изменения аргументов. До confirm DLQ оригинал остаётся unacked.
            var properties = new BasicProperties
            {
                Persistent = true, MessageId = delivery.MessageId, Type = delivery.Type,
                ContentType = delivery.ContentType, ContentEncoding = delivery.ContentEncoding,
                Headers = new Dictionary<string, object?>
                {
                    ["x-slotly-reason"] = outcome.ToString(),
                    ["x-slotly-routing-key"] = delivery.RoutingKey,
                    ["x-slotly-body-omitted"] = delivery.Oversized
                }
            };
            await channel.BasicPublishAsync("", BookingEventTopology.DeadLetterQueue, mandatory: true,
                properties, delivery.Body, token);
        }
        await channel.BasicAckAsync(delivery.Tag, multiple: false, token);
    }

    private async Task CloseAsync(IConnection connection, IChannel? channel)
    {
        var timeout = TimeSpan.FromSeconds(1);
        using var deadline = new CancellationTokenSource(timeout);
        await ReleaseAsync("close-connection", () => new ValueTask(connection.CloseAsync(200, "Worker session ended",
            timeout, abort: true, deadline.Token)));
        if (channel is not null) await ReleaseAsync("dispose-channel", channel.DisposeAsync);
        await ReleaseAsync("dispose-connection", connection.DisposeAsync);
    }

    private async ValueTask ReleaseAsync(string step, Func<ValueTask> release)
    {
        try { await release(); }
        catch (Exception) { logger.LogWarning("Worker transport cleanup failed: Step={Step}", step); }
    }

    private void LogReconnect(string reason, WorkerRabbitMqOptions settings) => logger.LogWarning(
        "Booking consumer will reconnect: Reason={Reason} DelaySeconds={DelaySeconds}", reason, settings.ReconnectDelaySeconds);

    private void Fail(string reason)
    {
        Failed = true;
        logger.LogError("Booking consumer stopped: Reason={Reason}", reason);
        lifetime.StopApplication();
    }
}
