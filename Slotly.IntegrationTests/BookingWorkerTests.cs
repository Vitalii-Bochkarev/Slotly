using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Slotly.Contracts;
using Slotly.Infrastructure.Messaging;
using Slotly.IntegrationTests.Infrastructure;
using Slotly.Worker.Configuration;
using Slotly.Worker.Consumers;
using Slotly.Worker.Handlers;

namespace Slotly.IntegrationTests;

/// <summary>Проверки Worker с настоящим AMQP в изолированном RabbitMQ Testcontainer.</summary>
[Collection("RabbitMQ")]
public sealed class BookingWorkerTests(RabbitMqFixture fixture)
{
    /// <summary>Три события доходят до обработчиков, некорректный JSON сохраняется в DLQ.</summary>
    [RabbitMqFact]
    public async Task ProcessesThreeEventsAndRejectsMalformedDelivery()
    {
        var logs = new WorkerLogs();
        using var host = CreateHost(logs);
        await host.StartAsync();
        await using var observer = await OpenObserverAsync();
        await using var channel = observer.Channel;
        await UntilAsync(async () => (await channel.QueueDeclarePassiveAsync(BookingEventTopology.Queue)).ConsumerCount == 1);

        var id = Guid.NewGuid();
        await channel.BasicPublishAsync(BookingEventTopology.Exchange, "booking.created", mandatory: true,
            new BasicProperties { MessageId = id.ToString(), Type = "booking.created", ContentType = "application/json",
                ContentEncoding = "utf-8" }, Encoding.UTF8.GetBytes("{"));

        BookingEvent[] messages = [
            new BookingCreated(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, 3),
            new BookingCancelled(Guid.NewGuid(), DateTimeOffset.UtcNow, 4, 5, 6),
            new BookingCompleted(Guid.NewGuid(), DateTimeOffset.UtcNow, 7, 8, 9)
        ];
        await using var publisher = fixture.Publisher();
        foreach (var message in messages) await publisher.PublishAsync(message, CancellationToken.None);
        await UntilAsync(() => Task.FromResult(logs.Processed.Count == 3 && logs.Count("invalid-json") == 1));
        await host.StopAsync();
        Assert.Equal(messages.Select(m => m.EventId).Order(), logs.Processed.Select(m => (Guid)m["EventId"]!).Order());
        foreach (var message in messages)
        {
            var entry = Assert.Single(logs.Processed, entry => Equals(entry["EventId"], message.EventId));
            Assert.Equal("processed", entry["Result"]);
            Assert.Equal(message.EventType, entry["EventType"]);
            Assert.Equal(message.BookingId, entry["BookingId"]);
            Assert.Equal(message.MasterId, entry["MasterId"]);
            Assert.Equal(message.ServiceId, entry["ServiceId"]);
        }
        Assert.Equal(0u, await channel.MessageCountAsync(BookingEventTopology.Queue));
        Assert.Equal(0u, (await channel.QueueDeclarePassiveAsync(BookingEventTopology.Queue)).ConsumerCount);
        var rejected = await ReadDeadLetterAsync(channel);
        Assert.Equal(id.ToString(), rejected.BasicProperties.MessageId);
        Assert.Equal("{", Encoding.UTF8.GetString(rejected.Body.Span));
    }

    /// <summary>Подключается после первоначального отказа и восстанавливает единственную подписку после обрыва.</summary>
    [RabbitMqFact]
    public async Task ReconnectsAfterInitialFailureAndLostConnection()
    {
        var logs = new WorkerLogs();
        using var host = CreateHost(logs);
        await fixture.StopAsync();
        try
        {
            await host.StartAsync();
            await UntilAsync(() => Task.FromResult(logs.Count("will reconnect") >= 1));
        }
        finally { await fixture.StartAsync(); }
        await VerifyRecoveredAsync(logs, 1);

        await fixture.StopAsync();
        try { await UntilAsync(() => Task.FromResult(logs.Count("will reconnect") >= 2)); }
        finally { await fixture.StartAsync(); }
        await VerifyRecoveredAsync(logs, 2);
        await host.StopAsync();
    }

    /// <summary>Остановка прекращает подписку и подтверждает успешно завершённую текущую доставку.</summary>
    [RabbitMqFact]
    public async Task GracefulStopWaitsForCurrentHandler()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestHandler(async token => { started.TrySetResult(); await finish.Task.WaitAsync(token); });
        using var host = CreateHost(new WorkerLogs(), handler);
        await host.StartAsync();
        await using var observer = await OpenObserverAsync();
        await using var channel = observer.Channel;
        var first = await PublishCreatedAsync();
        var second = await PublishCreatedAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stopping = host.StopAsync();
        try
        {
            await UntilAsync(async () => (await channel.QueueDeclarePassiveAsync(BookingEventTopology.Queue)).ConsumerCount == 0);
            Assert.False(stopping.IsCompleted);
        }
        finally { finish.TrySetResult(); }
        await stopping;
        Assert.Equal(1, handler.Calls);
        var message = await ReceiveAsync(channel, BookingEventTopology.Queue, autoAck: false);
        Assert.Equal(second.ToString(), message.BasicProperties.MessageId);
        Assert.NotEqual(first.ToString(), message.BasicProperties.MessageId);
        await channel.BasicAckAsync(message.DeliveryTag, multiple: false);
        Assert.Equal(0u, await channel.MessageCountAsync(BookingEventTopology.Queue));
    }

    /// <summary>По истечении срока остановки незавершённая доставка возвращается брокеру.</summary>
    [RabbitMqFact]
    public async Task StopDeadlineReturnsUnackedDelivery()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestHandler(token => { entered.TrySetResult(); return Task.Delay(Timeout.InfiniteTimeSpan, token); });
        using var host = CreateHost(new WorkerLogs(), handler, drainSeconds: 1);
        await host.StartAsync();
        var id = await PublishCreatedAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(8));
        await AssertRedeliveryAsync(id);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Временный сбой повторяется с задержкой, исчерпание попыток отправляет оригинал в DLQ.</summary>
    [RabbitMqFact]
    public async Task TransientFailureRetriesAndExhaustedDeliveryGoesToDlq()
    {
        var attempts = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestHandler(_ =>
        {
            var attempt = Interlocked.Increment(ref attempts);
            if (attempt != 2) throw new TimeoutException("synthetic");
            completed.TrySetResult();
            return Task.CompletedTask;
        });
        var logs = new WorkerLogs();
        using var host = CreateHost(logs, handler);
        await host.StartAsync();
        await PublishCreatedAsync();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, handler.Calls);

        var failed = await PublishCreatedAsync();
        await using var observer = await OpenObserverAsync();
        await using var channel = observer.Channel;
        var rejected = await ReadDeadLetterAsync(channel);
        Assert.Equal(failed.ToString(), rejected.BasicProperties.MessageId);
        var reason = Assert.IsType<byte[]>(rejected.BasicProperties.Headers!["x-slotly-reason"]);
        Assert.Equal("RetriesExhausted", Encoding.UTF8.GetString(reason));
        await host.StopAsync();
        Assert.Equal(5, handler.Calls);
        Assert.Equal(3, logs.Count("Booking handler retry"));
        Assert.Equal(0u, await channel.MessageCountAsync(BookingEventTopology.Queue));
    }

    private static Task<BasicGetResult> ReadDeadLetterAsync(IChannel channel) =>
        ReceiveAsync(channel, BookingEventTopology.DeadLetterQueue, autoAck: true);

    private static async Task<BasicGetResult> ReceiveAsync(IChannel channel, string queue, bool autoAck)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var result = await channel.BasicGetAsync(queue, autoAck, timeout.Token);
            if (result is not null) return result;
            await Task.Delay(50, timeout.Token);
        }
    }

    private IHost CreateHost(WorkerLogs logs, IBookingHandler? handler = null, int drainSeconds = 10)
    {
        var options = fixture.Options;
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMq:Enabled"] = "true", ["RabbitMq:HostName"] = options.HostName,
            ["RabbitMq:Port"] = options.Port.ToString(), ["RabbitMq:VirtualHost"] = options.VirtualHost,
            ["RabbitMq:UserName"] = options.UserName, ["RabbitMq:Password"] = options.Password,
            ["RabbitMq:PrefetchCount"] = "4", ["RabbitMq:ConnectionTimeoutSeconds"] = "3",
            ["RabbitMq:HandlerRetryDelayMilliseconds"] = "50",
            ["RabbitMq:ReconnectDelaySeconds"] = "1", ["RabbitMq:DrainTimeoutSeconds"] = drainSeconds.ToString()
        });
        builder.Logging.AddProvider(logs);
        builder.Services.AddBookingConsumer(builder.Configuration);
        if (handler is not null)
        {
            var created = Assert.Single(builder.Services, d => d.ImplementationType == typeof(BookingCreatedHandler));
            builder.Services.Remove(created);
            builder.Services.AddSingleton(handler);
        }
        return builder.Build();
    }

    private async Task VerifyRecoveredAsync(WorkerLogs logs, int expected)
    {
        await using var observer = await OpenObserverAsync();
        await using var channel = observer.Channel;
        await UntilAsync(async () => (await channel.QueueDeclarePassiveAsync(BookingEventTopology.Queue)).ConsumerCount == 1);
        await PublishCreatedAsync();
        await UntilAsync(() => Task.FromResult(logs.Processed.Count == expected));
        Assert.Equal(1u, (await channel.QueueDeclarePassiveAsync(BookingEventTopology.Queue)).ConsumerCount);
    }

    private async Task<Guid> PublishCreatedAsync()
    {
        var id = Guid.NewGuid();
        await using var publisher = fixture.Publisher();
        await publisher.PublishAsync(new BookingCreated(id, DateTimeOffset.UtcNow, 1, 2, 3), CancellationToken.None);
        return id;
    }

    private async Task<Observer> OpenObserverAsync()
    {
        var connection = await fixture.ConnectAsync();
        try
        {
            var channel = await connection.CreateChannelAsync();
            await BookingEventTopology.DeclareAsync(channel, CancellationToken.None);
            return new Observer(connection, channel);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task AssertRedeliveryAsync(Guid id)
    {
        await using var observer = await OpenObserverAsync();
        await using var channel = observer.Channel;
        var delivery = await ReceiveAsync(channel, BookingEventTopology.Queue, autoAck: false);
        Assert.True(delivery.Redelivered);
        Assert.Equal(id.ToString(), delivery.BasicProperties.MessageId);
        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
        Assert.Equal(0u, await channel.MessageCountAsync(BookingEventTopology.Queue));
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!await condition()) await Task.Delay(50, deadline.Token);
    }

    private sealed class Observer(IConnection connection, IChannel channel) : IAsyncDisposable
    {
        public IChannel Channel => channel;
        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    private sealed class TestHandler(Func<CancellationToken, Task> action) : IBookingHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public string EventType => "booking.created";
        public Task HandleAsync(BookingEvent message, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return action(token);
        }
    }

    private sealed class WorkerLogs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> lines = new();
        public ConcurrentQueue<Dictionary<string, object?>> Processed { get; } = new();
        public int Count(string text) => lines.Count(line => line.Contains(text, StringComparison.Ordinal));
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var line = formatter(state, exception);
            lines.Enqueue(line);
            if (line.StartsWith("Booking event processed", StringComparison.Ordinal)
                && state is IEnumerable<KeyValuePair<string, object?>> fields)
                Processed.Enqueue(new Dictionary<string, object?>(fields));
        }
    }
}
