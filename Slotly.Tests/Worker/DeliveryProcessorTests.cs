using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Slotly.Contracts;
using Slotly.Infrastructure.Messaging;
using Slotly.Worker.Configuration;
using Slotly.Worker.Consumers;
using Slotly.Worker.Handlers;

namespace Slotly.Tests.Worker;

/// <summary>Проверки схемы, конфигурации и решений об ACK без сети.</summary>
public sealed class DeliveryProcessorTests
{
    /// <summary>Передаёт каждый контракт своему обработчику и ждёт его завершения.</summary>
    [Theory]
    [InlineData("booking.created", typeof(BookingCreated))]
    [InlineData("booking.cancelled", typeof(BookingCancelled))]
    [InlineData("booking.completed", typeof(BookingCompleted))]
    public async Task AckDependsOnSuccessfulHandler(string type, Type expected)
    {
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BookingEvent? observed = null;
        var processor = Processor(type, (message, _) => { observed = message; return finish.Task; });
        var pending = processor.ProcessAsync(Create(type), CancellationToken.None);
        Assert.IsType(expected, observed);
        Assert.False(pending.IsCompleted);
        finish.SetResult();
        Assert.Equal(Disposition.Ack, await pending);
    }

    /// <summary>Ошибки контракта не вызывают обработчик и дают NACK без повторной доставки.</summary>
    [Theory]
    [InlineData("json")]
    [InlineData("invalid-utf8")]
    [InlineData("invalid-unicode-escape")]
    [InlineData("version")]
    [InlineData("absent-version")]
    [InlineData("type")]
    [InlineData("unknown")]
    [InlineData("message-id")]
    [InlineData("booking-id")]
    [InlineData("missing-master")]
    [InlineData("missing-service")]
    [InlineData("missing-time")]
    [InlineData("content-type")]
    public async Task InvalidDeliveryIsRejected(string fault)
    {
        var type = fault == "unknown" ? "booking.other" : "booking.created";
        var delivery = Create(type);
        var payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(delivery.Body.Span)!;
        switch (fault)
        {
            case "version": payload["schemaVersion"] = 2; break;
            case "absent-version": payload.Remove("schemaVersion"); break;
            case "type": payload["eventType"] = "booking.completed"; break;
            case "message-id": delivery = delivery with { MessageId = Guid.NewGuid().ToString() }; break;
            case "booking-id": payload["bookingId"] = 0; break;
            case "missing-master": payload.Remove("masterId"); break;
            case "missing-service": payload.Remove("serviceId"); break;
            case "missing-time": payload.Remove("occurredAtUtc"); break;
            case "content-type": delivery = delivery with { ContentType = "text/plain" }; break;
        }

        delivery = delivery with
        {
            Body = fault switch
            {
                "json" => Encoding.UTF8.GetBytes("{"),
                "invalid-utf8" => Encoding.Latin1.GetBytes(
                    JsonSerializer.Serialize(payload).TrimEnd('}') + ",\"extra\":\"\u00ff\"}"),
                "invalid-unicode-escape" => Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(payload).Replace("\"booking.created\"", "\"\\uD800\"", StringComparison.Ordinal)),
                _ => JsonSerializer.SerializeToUtf8Bytes(payload)
            }
        };
        var called = false;
        var processor = Processor(type, (_, _) => { called = true; return Task.CompletedTask; });
        Assert.Equal(Disposition.Reject, await processor.ProcessAsync(delivery, CancellationToken.None));
        Assert.False(called);
    }

    /// <summary>Исключение обработчика не превращается в ACK или отбрасывание доставки.</summary>
    [Fact]
    public async Task HandlerExceptionStopsSession()
    {
        var processor = Processor("booking.created", (_, _) => throw new InvalidOperationException("test-only"));
        Assert.Equal(Disposition.HandlerFailed, await processor.ProcessAsync(Create("booking.created"), CancellationToken.None));
    }

    /// <summary>Отмена текущей операции оставляет сообщение без ACK.</summary>
    [Fact]
    public async Task CancellationInterruptsHandler()
    {
        using var cancellation = new CancellationTokenSource();
        var processor = Processor("booking.created", (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token));
        var pending = processor.ProcessAsync(Create("booking.created"), cancellation.Token);
        await cancellation.CancelAsync();
        Assert.Equal(Disposition.Interrupted, await pending);
    }

    /// <summary>Проверяет границы настроек и отключённый запуск без реквизитов.</summary>
    [Theory]
    [InlineData("PrefetchCount", "0", true, false)]
    [InlineData("PrefetchCount", "129", true, false)]
    [InlineData("ReconnectDelaySeconds", "0", true, false)]
    [InlineData("DrainTimeoutSeconds", "31", true, false)]
    [InlineData("HostName", "user:synthetic@localhost", true, false)]
    [InlineData("Port", "65536", true, false)]
    [InlineData("Password", "", true, false)]
    [InlineData("Password", "", false, true)]
    [InlineData("PrefetchCount", "8", true, true)]
    public void SettingsAreValidated(string key, string value, bool enabled, bool valid)
    {
        var values = new Dictionary<string, string?>
        {
            ["RabbitMq:Enabled"] = enabled.ToString(), ["RabbitMq:UserName"] = "test-user",
            ["RabbitMq:Password"] = "test-only"
        };
        values["RabbitMq:" + key] = value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        using var provider = new ServiceCollection().AddBookingConsumer(config).BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<WorkerRabbitMqOptions>>();
        if (valid) Assert.Equal(enabled, options.Value.Enabled);
        else Assert.DoesNotContain("synthetic", Assert.Throws<OptionsValidationException>(() => options.Value).Message);
    }

    private static Delivery Create(string type)
    {
        var id = Guid.NewGuid();
        var payload = new { eventId = id, eventType = type, schemaVersion = 1, occurredAtUtc = DateTimeOffset.UtcNow,
            bookingId = 1, masterId = 2, serviceId = 3 };
        return new(1, BookingEventTopology.Exchange, type, type, id.ToString(), "application/json", "utf-8",
            JsonSerializer.SerializeToUtf8Bytes(payload));
    }

    private static DeliveryProcessor Processor(string type, Func<BookingEvent, CancellationToken, Task> action)
        => new([new Handler(type, action)], NullLogger<DeliveryProcessor>.Instance);

    private sealed class Handler(string type, Func<BookingEvent, CancellationToken, Task> action) : IBookingHandler
    {
        public string EventType => type;
        public Task HandleAsync(BookingEvent message, CancellationToken token) => action(message, token);
    }
}
