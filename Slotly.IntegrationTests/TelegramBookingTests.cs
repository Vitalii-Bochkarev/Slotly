using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Slotly.Api.Dtos;
using Slotly.Contracts;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Telegram;
using Slotly.IntegrationTests.Infrastructure;
using Slotly.Worker.Handlers;
using Slotly.Worker.Configuration;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;
using Slotly.Worker.Telegram;

namespace Slotly.IntegrationTests;

/// <summary>Реальные миграции и конкурентные операции PostgreSQL с подменённым Telegram.</summary>
[Collection("PostgreSQL")]
public sealed class TelegramBookingTests(PostgresFixture fixture)
{
    private static readonly CancellationToken NoCancel = CancellationToken.None;
    private const long Owner = 5_000_000_001;
    private const long Stranger = 5_000_000_002;

    /// <summary>Право выдаётся один раз, не раскрывается в GET и может быть погашено только одним чатом.</summary>
    [PostgresFact]
    public async Task ConcurrentLinkOnlyOneChatWins()
    {
        var (booking, raw, now) = await CreateAsync();
        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();
        var clock = new Clock(now);
        var results = await Task.WhenAll(Service(first, clock).LinkAsync(raw, Owner, NoCancel),
            Service(second, clock).LinkAsync(raw, Stranger, NoCancel));
        Assert.Single(results, x => x);
        var winner = results[0] ? Owner : Stranger;
        var loser = results[0] ? Stranger : Owner;
        await using var read = fixture.CreateContext();
        Assert.Contains(await Service(read, clock).MyBookingsAsync(winner, NoCancel), x => x.Id == booking.Id);
        Assert.DoesNotContain(await Service(read, clock).MyBookingsAsync(loser, NoCancel), x => x.Id == booking.Id);
        Assert.False(await Service(read, clock).LinkAsync(raw, winner, NoCancel));
        Assert.Equal(2, await read.BookingNotifications.CountAsync(x => x.BookingId == booking.Id));
    }

    /// <summary>Команды из группы не погашают токен, просроченное право нельзя использовать.</summary>
    [PostgresFact]
    public async Task ExpiredTokenAndNonPrivateCommandsAreRejected()
    {
        var (booking, raw, now) = await CreateAsync();
        await using var db = fixture.CreateContext();
        var commands = new TelegramCommands(Service(db, new Clock(now.AddMinutes(30))));
        Assert.Null(await commands.ExecuteAsync(new(new(Owner, "group"), $"/start {raw}"), NoCancel));
        Assert.Contains("недействительна", await commands.ExecuteAsync(new(new(Owner, "private"), $"/start {raw}"), NoCancel));
        Assert.Null((await db.TelegramLinkTokens.SingleAsync(x => x.BookingId == booking.Id)).UsedAtUtc);
        Assert.Contains("/mybookings", await commands.ExecuteAsync(new(new(Owner, "private"), "/help"), NoCancel));
    }

    /// <summary>Событие до и после привязки не дублирует задачи. Отмена сохраняется до выхода Handler.</summary>
    [PostgresFact]
    public async Task EventReconciliationAndStopAreIdempotent()
    {
        var (booking, raw, now) = await CreateAsync();
        var clock = new Clock(now);
        await using var services = BuildServices(clock);
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        var cfg = Options.Create(new TelegramOptions { Enabled = true });
        var created = new BookingCreatedHandler(NullLogger<BookingCreatedHandler>.Instance, scopeFactory, cfg);
        var cancelled = new BookingCancelledHandler(NullLogger<BookingCancelledHandler>.Instance, scopeFactory, cfg);
        var createdEvent = new BookingCreated(Guid.NewGuid(), now, booking.Id, booking.MasterId, booking.ServiceId);
        await created.HandleAsync(createdEvent, NoCancel);

        await using var db = fixture.CreateContext();
        Assert.Empty(await db.BookingNotifications.Where(x => x.BookingId == booking.Id).ToListAsync());
        var commands = new TelegramCommands(Service(db, clock));
        Assert.Contains("подключены", await commands.ExecuteAsync(new(new(Owner, "private"), $"/start {raw}"), NoCancel));
        await created.HandleAsync(createdEvent, NoCancel);
        Assert.Equal(2, await db.BookingNotifications.CountAsync(x => x.BookingId == booking.Id));
        Assert.Contains($"№{booking.Id}", await commands.ExecuteAsync(new(new(Owner, "private"), "/mybookings"), NoCancel));
        Assert.DoesNotContain($"№{booking.Id}", await commands.ExecuteAsync(new(new(Stranger, "private"), "/mybookings"), NoCancel));

        await db.Bookings.Where(x => x.Id == booking.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(b => b.Status, BookingStatus.Cancelled));
        var cancelledEvent = new BookingCancelled(Guid.NewGuid(), now, booking.Id, booking.MasterId, booking.ServiceId);
        await cancelled.HandleAsync(cancelledEvent, NoCancel);
        await cancelled.HandleAsync(cancelledEvent, NoCancel);
        Assert.Equal(1, await db.ProcessedBookingEvents.CountAsync(x => x.EventId == cancelledEvent.EventId));
        Assert.Single(await db.BookingNotifications.AsNoTracking().Where(x => x.BookingId == booking.Id
            && x.Status == NotificationStatus.Pending && x.Kind == NotificationKind.Cancellation).ToListAsync());
        Assert.Equal(2, await db.BookingNotifications.CountAsync(x => x.BookingId == booking.Id
            && x.Status == NotificationStatus.Cancelled));
        await commands.ExecuteAsync(new(new(Owner, "private"), "/stop"), NoCancel);
        await commands.ExecuteAsync(new(new(Owner, "private"), "/stop"), NoCancel);
        Assert.NotNull((await db.TelegramBookingLinks.AsNoTracking().SingleAsync(x => x.BookingId == booking.Id)).DisabledAtUtc);
        Assert.Equal(3, await db.BookingNotifications.CountAsync(x => x.BookingId == booking.Id
            && x.Status == NotificationStatus.Cancelled));
    }

    /// <summary>Две конкурирующие аренды не получают одну задачу. После срока её подхватывает новый контекст.</summary>
    [PostgresFact]
    public async Task LeaseRecoversAndDispatchRetriesWithoutDuplicateClaim()
    {
        var clock = new Clock(new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero));
        // Для этого сценария используем отдельную базу, чтобы общий планировщик тестов не видел более ранних задач.
        var isolated = await fixture.CreateIsolatedDatabaseAsync();
        var options = new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(isolated).Options;
        await using var db = new SlotlyDbContext(options);
        var booking = new Booking { Master = new Master { FirstName = "А", LastName = "Б" },
            Service = new Service { Name = "Стрижка", DurationMinutes = 60, Price = 100 }, Date = new(2040, 1, 3),
            StartTime = new(12, 0), EndTime = new(13, 0), CreatedAtUtc = clock.GetUtcNow(), ClientName = "Тест", ClientPhone = "0000000000" };
        db.Add(booking);
        await db.SaveChangesAsync();
        var (url, token) = TelegramToken.Issue(booking, clock.GetUtcNow(), new TelegramOptions { BotUsername = "slotly_test_bot" });
        db.TelegramLinkTokens.Add(token);
        await db.SaveChangesAsync();
        Assert.True(await Service(db, clock).LinkAsync(new Uri(url).Query[7..], Owner, NoCancel));
        await using var db1 = new SlotlyDbContext(options);
        await using var db2 = new SlotlyDbContext(options);
        var results = await Task.WhenAll(new NotificationQueue(db1, clock, TimeZoneInfo.Utc).ClaimAsync(TimeSpan.FromSeconds(30), NoCancel),
            new NotificationQueue(db2, clock, TimeZoneInfo.Utc).ClaimAsync(TimeSpan.FromSeconds(30), NoCancel));
        var claimed = Assert.Single(results, x => x is not null)!;
        Assert.Equal(NotificationKind.Confirmation, claimed.Kind);

        clock.Now = clock.Now.AddSeconds(31);
        await using var services = BuildServices(clock, isolated);
        var messenger = new FakeClient();
        var worker = new ReminderService(services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new TelegramOptions()),
            messenger, clock, NullLogger<ReminderService>.Instance);
        Assert.Equal(17, await worker.DispatchAsync(NoCancel));
        Assert.Equal(NotificationStatus.Pending, (await db.BookingNotifications.AsNoTracking()
            .SingleAsync(x => x.Kind == NotificationKind.Confirmation)).Status);
        clock.Now = clock.Now.AddSeconds(17);
        Assert.Equal(0, await worker.DispatchAsync(NoCancel));
        Assert.Equal(2, messenger.Attempts);
        Assert.Equal(NotificationStatus.Sent, (await db.BookingNotifications.AsNoTracking()
            .SingleAsync(x => x.Kind == NotificationKind.Confirmation)).Status);

        clock.Now = new DateTimeOffset(2040, 1, 3, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(0, await worker.DispatchAsync(NoCancel));
        Assert.Equal(2, messenger.Attempts);
        Assert.Equal(NotificationStatus.Cancelled, (await db.BookingNotifications.AsNoTracking()
            .SingleAsync(x => x.Kind == NotificationKind.Reminder)).Status);

        await db.Bookings.Where(x => x.Id == booking.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(b => b.Status, BookingStatus.Cancelled));
        await Service(db, clock).ReconcileAsync(booking.Id, NoCancel);
        Assert.Equal(0, await worker.DispatchAsync(NoCancel));
        Assert.Contains("запись отменена", messenger.LastText);
        Assert.Equal(NotificationStatus.Sent, (await db.BookingNotifications.AsNoTracking()
            .SingleAsync(x => x.Kind == NotificationKind.Cancellation)).Status);
    }

    /// <summary>Пока запись заблокирована, Worker не подтверждает доставку. После SQL commit ACK удаляет её.</summary>
    [MessagingPostgresFact]
    public async Task RabbitAckFollowsDurableNotification()
    {
        var (booking, raw, now) = await CreateAsync();
        var clock = new Clock(now);
        await using var db = fixture.CreateContext();
        Assert.True(await Service(db, clock).LinkAsync(raw, Owner, NoCancel));
        await db.Bookings.Where(x => x.Id == booking.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(b => b.Status, BookingStatus.Cancelled));

        var broker = new RabbitMqFixture();
        await broker.InitializeAsync();
        try
        {
            var config = broker.Options;
            IHost Consumer()
            {
                var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["RabbitMq:Enabled"] = "true", ["RabbitMq:HostName"] = config.HostName,
                    ["RabbitMq:Port"] = config.Port.ToString(), ["RabbitMq:VirtualHost"] = config.VirtualHost,
                    ["RabbitMq:UserName"] = config.UserName, ["RabbitMq:Password"] = config.Password,
                    ["RabbitMq:DrainTimeoutSeconds"] = "1"
                });
                builder.Services.AddBookingConsumer(builder.Configuration);
                builder.Services.AddDbContext<SlotlyDbContext>(o => o.UseNpgsql(fixture.ConnectionString));
                builder.Services.AddSingleton<IOptions<TelegramOptions>>(Options.Create(new TelegramOptions { Enabled = true }));
                builder.Services.AddSingleton<TimeProvider>(clock);
                builder.Services.AddSingleton(TimeZoneInfo.Utc);
                builder.Services.AddScoped<TelegramBookingService>();
                builder.Services.AddScoped<Slotly.Infrastructure.Messaging.BookingInbox>();
                return builder.Build();
            }

            await using var connection = await broker.ConnectAsync();
            await using var channel = await connection.CreateChannelAsync();
            await Slotly.Infrastructure.Messaging.BookingEventTopology.DeclareAsync(channel, NoCancel);
            var queue = Slotly.Infrastructure.Messaging.BookingEventTopology.Queue;
            await using var publisher = broker.Publisher();
            await using var block = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "Bookings" WHERE "Id" = {booking.Id} FOR UPDATE""");
            await publisher.PublishAsync(new BookingCancelled(Guid.NewGuid(), now, booking.Id, booking.MasterId, booking.ServiceId), NoCancel);

            using (var first = Consumer())
            {
                await first.StartAsync();
                try
                {
                    await UntilAsync(async () =>
                    {
                        var observed = await channel.QueueDeclarePassiveAsync(queue);
                        return observed.ConsumerCount == 1 && observed.MessageCount == 0;
                    });
                    Assert.False(await db.BookingNotifications.AnyAsync(x => x.BookingId == booking.Id
                        && x.Kind == NotificationKind.Cancellation));
                }
                finally { await first.StopAsync(); }
            }

            await UntilAsync(async () => await channel.MessageCountAsync(queue) == 1);
            await block.RollbackAsync();
            using (var second = Consumer())
            {
                await second.StartAsync();
                try
                {
                    await UntilAsync(() => db.BookingNotifications.AnyAsync(x => x.BookingId == booking.Id
                        && x.Kind == NotificationKind.Cancellation));
                }
                finally { await second.StopAsync(); }
            }
            await UntilAsync(async () => await channel.MessageCountAsync(queue) == 0);
        }
        finally { await broker.DisposeAsync(); }
    }

    private static async Task UntilAsync(Func<Task<bool>> predicate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!await predicate()) await Task.Delay(50, deadline.Token);
    }

    private async Task<(BookingResponse Booking, string Raw, DateTimeOffset Now)> CreateAsync()
    {
        await using var api = new SlotlyApiFactory(fixture.ConnectionString, settings: new Dictionary<string, string?>
        {
            ["Telegram:Enabled"] = "true", ["Telegram:BotUsername"] = "slotly_test_bot"
        });
        using var admin = await api.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var response = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var booking = (await response.Content.ReadFromJsonAsync<BookingResponse>())!;
        var raw = new Uri(booking.TelegramLink!).Query[7..];
        var fetched = await admin.GetFromJsonAsync<BookingResponse>(response.Headers.Location);
        Assert.Null(fetched!.TelegramLink);
        await using var db = fixture.CreateContext();
        var row = await db.TelegramLinkTokens.SingleAsync(x => x.BookingId == booking.Id);
        Assert.Equal(TelegramToken.Hash(raw), row.TokenHash);
        return (booking, raw, row.CreatedAtUtc);
    }

    private ServiceProvider BuildServices(Clock clock, string? connection = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connection ?? fixture.ConnectionString, ["Salon:TimeZoneId"] = "UTC"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTelegramWorker(configuration);
        services.AddSingleton<TimeProvider>(clock);
        return services.BuildServiceProvider();
    }

    private static TelegramBookingService Service(SlotlyDbContext db, Clock clock) => new(db, clock, TimeZoneInfo.Utc);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeClient : ITelegramClient
    {
        public int Attempts { get; private set; }
        public string? LastText { get; private set; }
        public Task<TelegramUpdate[]> PollAsync(long? offset, CancellationToken token) => throw new NotSupportedException();
        public Task SendAsync(long chatId, string text, CancellationToken token)
        {
            Assert.Equal(Owner, chatId);
            Assert.Contains("Стрижка", text);
            LastText = text;
            if (++Attempts == 1) throw new TelegramFailure(429, 17);
            return Task.CompletedTask;
        }
    }
}
