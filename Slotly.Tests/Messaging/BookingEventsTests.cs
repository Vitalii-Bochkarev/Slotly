using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slotly.Contracts;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;
using Slotly.Infrastructure.Messaging;
using Slotly.Tests.Bookings;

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

    /// <summary>Запись и исходный факт имеют общий commit, а идентификатор события стабилен.</summary>
    [Fact]
    public async Task Create_CommitsBookingAndOutboxTogether()
    {
        var db = new ScriptedBookingDatabase();
        await using var context = db.CreateContext();
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc);
        var result = await service.CreateAsync(Command(), CancellationToken.None);

        Assert.Equal(BookingResultStatus.Success, result.Status);
        Assert.Equal(1, db.Commits);
        Assert.True(db.TransactionDisposed);
        var row = Assert.Single(context.ChangeTracker.Entries<BookingOutboxEvent>()).Entity;
        var message = Assert.IsType<BookingCreated>(row.ToContract());
        Assert.Equal(result.Booking!.Id, message.BookingId);
        Assert.NotEqual(Guid.Empty, message.EventId);
        Assert.Equal(message.EventId, row.ToContract().EventId);
    }

    /// <summary>После ошибки транзакции отсоединён несохранённый факт.</summary>
    [Theory]
    [InlineData((int)ScriptedBookingDatabase.Stage.Begin)]
    [InlineData((int)ScriptedBookingDatabase.Stage.Read)]
    [InlineData((int)ScriptedBookingDatabase.Stage.Save)]
    [InlineData((int)ScriptedBookingDatabase.Stage.Commit)]
    public async Task Create_RollbackOrConflict_LeavesNoOutboxEntry(int stage)
    {
        var db = new ScriptedBookingDatabase { FailureStage = (ScriptedBookingDatabase.Stage)stage,
            Failure = new Npgsql.PostgresException("synthetic", "ERROR", "ERROR", "40001") };
        await using var context = db.CreateContext();
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc);
        Assert.Equal(BookingResultStatus.Conflict, (await service.CreateAsync(Command(), CancellationToken.None)).Status);
        Assert.Empty(context.ChangeTracker.Entries<BookingOutboxEvent>());
    }

    /// <summary>Некорректный запрос не открывает транзакцию и не добавляет факт.</summary>
    [Fact]
    public async Task Create_InvalidInput_LeavesNoOutboxEntry()
    {
        var db = new ScriptedBookingDatabase();
        await using var context = db.CreateContext();
        var service = new BookingService(context, new AvailabilityService(context), new Clock(), TimeZoneInfo.Utc);
        Assert.Equal(BookingResultStatus.BadRequest, (await service.CreateAsync(Command() with { MasterId = 0 }, CancellationToken.None)).Status);
        Assert.Empty(context.ChangeTracker.Entries<BookingOutboxEvent>());
        Assert.False(db.TransactionCreated);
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

    private static CreateBookingCommand Command() => new(1, 1, "Тест", "0000000", new(2026, 11, 6), new(10, 0));
    private sealed class Clock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero); }
    private sealed class LogProbe<T> : ILogger<T>
    {
        public List<(string Text, Exception? Exception)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((formatter(state, exception), exception));
    }
}
