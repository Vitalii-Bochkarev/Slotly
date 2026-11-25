using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slotly.Api.Controllers;
using Slotly.Api.Dtos;
using Slotly.Contracts;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;
using Slotly.Infrastructure.Messaging;
using Slotly.Tests.Bookings;
using Microsoft.AspNetCore.Mvc;

namespace Slotly.Tests.Messaging;

/// <summary>Контракты, граница commit/publish и отключённый режим без сети и пользовательской БД.</summary>
public sealed class BookingEventsTests
{
    /// <summary>Проверяет семь стабильных JSON-полей каждого события без контактов клиента.</summary>
    [Theory]
    [InlineData("booking.created")]
    [InlineData("booking.cancelled")]
    [InlineData("booking.completed")]
    public void Contract_HasStableMinimalJson(string kind)
    {
        var id = Guid.NewGuid();
        var now = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        BookingEvent message = kind switch
        {
            "booking.created" => new BookingCreated(id, now, 10, 2, 3),
            "booking.cancelled" => new BookingCancelled(id, now, 10, 2, 3),
            _ => new BookingCompleted(id, now, 10, 2, 3)
        };
        using var json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(message, message.GetType()));
        var root = json.RootElement;
        Assert.Equal(7, root.EnumerateObject().Count());
        Assert.Equal(id, root.GetProperty("eventId").GetGuid());
        Assert.Equal(kind, root.GetProperty("eventType").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(TimeSpan.Zero, root.GetProperty("occurredAtUtc").GetDateTimeOffset().Offset);
        Assert.Equal(10, root.GetProperty("bookingId").GetInt32());
        Assert.Equal(2, root.GetProperty("masterId").GetInt32());
        Assert.Equal(3, root.GetProperty("serviceId").GetInt32());
    }

    /// <summary>Доказывает завершение транзакции до публикации и независимость её токена от HTTP-отмены.</summary>
    [Fact]
    public async Task Create_PublishesOnlyAfterTransactionDisposed_IndependentlyOfRequestAbort()
    {
        var db = new ScriptedBookingDatabase();
        await using var context = db.CreateContext();
        using var request = new CancellationTokenSource();
        var publisher = new ProbePublisher((message, token) =>
        {
            Assert.Equal(1, db.Commits);
            Assert.True(db.TransactionDisposed);
            Assert.Null(context.Database.CurrentTransaction);
            request.Cancel();
            Assert.False(token.IsCancellationRequested);
            return Task.CompletedTask;
        });
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc,
            events: Dispatcher(publisher));

        var result = await service.CreateAsync(Command(), request.Token);

        Assert.Equal(BookingResultStatus.Success, result.Status);
        var message = Assert.IsType<BookingCreated>(Assert.Single(publisher.Events));
        Assert.Equal(result.Booking!.Id, message.BookingId);
        Assert.Equal(result.Booking.MasterId, message.MasterId);
        Assert.Equal(result.Booking.ServiceId, message.ServiceId);
        Assert.NotEqual(Guid.Empty, message.EventId);
        Assert.Empty(publisher.VerificationErrors);
    }

    /// <summary>Отказы на каждом этапе SQL-транзакции не выпускают ложный факт создания.</summary>
    [Theory]
    [InlineData((int)ScriptedBookingDatabase.Stage.Begin)]
    [InlineData((int)ScriptedBookingDatabase.Stage.Read)]
    [InlineData((int)ScriptedBookingDatabase.Stage.Save)]
    [InlineData((int)ScriptedBookingDatabase.Stage.Commit)]
    public async Task Create_RollbackOrConflict_NeverPublishes(int stage)
    {
        var db = new ScriptedBookingDatabase { FailureStage = (ScriptedBookingDatabase.Stage)stage,
            Failure = new Npgsql.PostgresException("synthetic", "ERROR", "ERROR", "40001") };
        await using var context = db.CreateContext();
        var publisher = new ProbePublisher();
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc,
            events: Dispatcher(publisher));
        Assert.Equal(BookingResultStatus.Conflict, (await service.CreateAsync(Command(), CancellationToken.None)).Status);
        Assert.Empty(publisher.Events);
    }

    /// <summary>Некорректный запрос не открывает транзакцию и не вызывает издатель.</summary>
    [Fact]
    public async Task Create_InvalidInput_NeverPublishes()
    {
        var db = new ScriptedBookingDatabase();
        await using var context = db.CreateContext();
        var publisher = new ProbePublisher();
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc,
            events: Dispatcher(publisher));
        Assert.Equal(BookingResultStatus.BadRequest, (await service.CreateAsync(Command() with { MasterId = 0 }, CancellationToken.None)).Status);
        Assert.Empty(publisher.Events);
        Assert.False(db.TransactionCreated);
    }

    /// <summary>Отказ издателя не меняет HTTP 201; лог содержит идентификаторы без текста исключения.</summary>
    [Fact]
    public async Task PublisherFailure_Preserves201_AndLogsOnlySafeFields()
    {
        var db = new ScriptedBookingDatabase();
        await using var context = db.CreateContext();
        var logs = new LogProbe<BookingEventDispatcher>();
        var publisher = new ProbePublisher((_, _) => throw new InvalidOperationException("password=DO-NOT-LOG-THIS"));
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc,
            events: Dispatcher(publisher, logs: logs));
        var result = await new BookingsController(service).CreateAsync(new BookingRequest
        {
            MasterId = 1, ServiceId = 1, ClientName = "Тест", ClientPhone = "0000000", Date = "2026-11-06", StartTime = "10:00"
        }, CancellationToken.None);
        Assert.Equal(201, Assert.IsType<CreatedAtRouteResult>(result.Result).StatusCode);
        Assert.Equal(1, db.Commits);
        var entry = Assert.Single(logs.Entries);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain("DO-NOT-LOG", entry.Text);
        Assert.Contains(publisher.Events.Single().EventId.ToString(), entry.Text);
        Assert.Contains("publication-failed", entry.Text);
        Assert.Contains("BookingId=42", entry.Text);
    }

    /// <summary>Проверяет собственный deadline публикации и остановку вместе с приложением.</summary>
    [Fact]
    public async Task Dispatcher_DeadlineAndApplicationShutdownAreObserved()
    {
        var logs = new LogProbe<BookingEventDispatcher>();
        var delayed = new ProbePublisher((_, token) => Task.Delay(Timeout.Infinite, token));
        var dispatcher = Dispatcher(delayed, seconds: 1, logs: logs);
        await dispatcher.PublishAfterCommitAsync(new BookingCreated(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, 3))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("timeout-unknown-outcome", Assert.Single(logs.Entries).Text);
        var lifetime = new Lifetime();
        lifetime.StopApplication();
        var stopped = Dispatcher(delayed, lifetime: lifetime, logs: logs);
        await stopped.PublishAfterCommitAsync(new BookingCancelled(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, 3));
        Assert.Contains("application-stopping", logs.Entries.Last().Text);
    }

    /// <summary>Отключённый singleton не подключается к брокеру и сообщает о режиме один раз.</summary>
    [Fact]
    public async Task Disabled_DoesNotRequireCredentialsOrNetwork_LogsOnce()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["RabbitMq:Enabled"] = "false", ["RabbitMq:HostName"] = "invalid.invalid", ["RabbitMq:Port"] = "0" }).Build();
        var services = new ServiceCollection().AddLogging().AddBookingMessaging(configuration);
        var logs = new LogProbe<NoOpBookingEventPublisher>();
        services.AddSingleton<ILogger<NoOpBookingEventPublisher>>(logs);
        await using var provider = services.BuildServiceProvider();
        var publisher = Assert.IsType<NoOpBookingEventPublisher>(provider.GetRequiredService<IBookingEventPublisher>());
        Assert.Same(publisher, provider.GetRequiredService<IBookingEventPublisher>());
        await publisher.PublishAsync(new BookingCreated(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, 3), CancellationToken.None);
        Assert.Single(logs.Entries);
    }

    /// <summary>Некорректные включённые настройки отвергаются без раскрытия значений.</summary>
    [Theory]
    [InlineData("localhost", "0")]
    [InlineData("amqp://user:DO-NOT-LOG@localhost", "5672")]
    [InlineData("user:DO-NOT-LOG@localhost", "5672")]
    public void Enabled_InvalidConfigurationFailsWithoutExposingValues(string host, string port)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMq:Enabled"] = "true",
            ["RabbitMq:HostName"] = host,
            ["RabbitMq:Port"] = port,
            ["RabbitMq:UserName"] = "test-user",
            ["RabbitMq:Password"] = "DO-NOT-LOG-THIS"
        }).Build();
        using var provider = new ServiceCollection().AddLogging().AddBookingMessaging(configuration).BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IBookingEventPublisher>());
        Assert.DoesNotContain("DO-NOT-LOG", error.Message);
    }

    private static BookingEventDispatcher Dispatcher(IBookingEventPublisher publisher, int seconds = 5,
        Lifetime? lifetime = null, LogProbe<BookingEventDispatcher>? logs = null) => new(publisher,
            Options.Create(new RabbitMqOptions { PublishTimeoutSeconds = seconds }), lifetime ?? new Lifetime(), logs ?? new());
    private static CreateBookingCommand Command() => new(1, 1, "Тест", "0000000", new(2026, 11, 6), new(10, 0));
    private sealed class Clock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero); }
    private sealed class ProbePublisher(Func<BookingEvent, CancellationToken, Task>? action = null) : IBookingEventPublisher
    {
        public List<BookingEvent> Events { get; } = [];
        public List<Exception> VerificationErrors { get; } = [];
        public async Task PublishAsync(BookingEvent message, CancellationToken cancellationToken)
        {
            Events.Add(message);
            try { if (action is not null) await action(message, cancellationToken); }
            catch (Xunit.Sdk.XunitException error) { VerificationErrors.Add(error); throw; }
        }
    }
    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource stopping = new();
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => stopping.Cancel();
    }
    private sealed class LogProbe<T> : ILogger<T>
    {
        public List<(string Text, Exception? Exception)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((formatter(state, exception), exception));
    }
}
