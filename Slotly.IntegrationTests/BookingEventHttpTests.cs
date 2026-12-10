using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Messaging;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Реальные HTTP/SQL-переходы и число фактов, включая отказы, идемпотентность и гонки.</summary>
[Collection("PostgreSQL")]
[Trait("Category", "PostgreSQL")]
public sealed class BookingEventHttpTests(PostgresFixture fixture)
{
    /// <summary>HTTP-успехи выпускают факты, повторы и отказы прав/валидации/времени не выпускают.</summary>
    [PostgresFact]
    public async Task SuccessfulTransitions_EmitOnce_ValidationConflictAndDeniedAccessEmitNothing()
    {
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString);
        using var admin = await factory.CreateAdministratorClientAsync();
        using var anonymous = factory.CreateApiClient();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var first = await CreateAsync(anonymous, scenario);
        Assert.Equal("booking.created", Assert.Single(await EventsAsync(scenario.MasterId)).EventType);
        using var conflict = await anonymous.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var invalid = await anonymous.PostAsJsonAsync("/api/bookings", new { masterId = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var denied = await anonymous.PatchAsync($"/api/bookings/{first.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        using var master = await MasterClientAsync(factory, admin, scenario.MasterId);
        using var forbidden = await master.PatchAsync($"/api/bookings/{first.Id}/complete", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var other = await ApiScenario.CreateAsync(admin, fixture);
        var foreign = await CreateAsync(admin, other);
        using var hidden = await master.PatchAsync($"/api/bookings/{foreign.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(2, (await EventsAsync(scenario.MasterId)).Count + (await EventsAsync(other.MasterId)).Count);

        using var cancelled = await master.PatchAsync($"/api/bookings/{first.Id}/cancel", null);
        using var repeated = await master.PatchAsync($"/api/bookings/{first.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        using var incompatible = await admin.PatchAsync($"/api/bookings/{first.Id}/complete", null);
        Assert.Equal(HttpStatusCode.Conflict, incompatible.StatusCode);
        Assert.Single(await EventsAsync(scenario.MasterId), e => e.EventType == "booking.cancelled");

        using var completed = await admin.PatchAsync($"/api/bookings/{foreign.Id}/complete", null);
        using var completedAgain = await admin.PatchAsync($"/api/bookings/{foreign.Id}/complete", null);
        using var cancelCompleted = await admin.PatchAsync($"/api/bookings/{foreign.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, completedAgain.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancelCompleted.StatusCode);
        Assert.Single(await EventsAsync(other.MasterId), e => e.EventType == "booking.completed");
        var all = (await EventsAsync(scenario.MasterId)).Concat(await EventsAsync(other.MasterId)).ToArray();
        Assert.Equal(4, all.Length);
        Assert.Equal(4, all.Select(e => e.EventId).Distinct().Count());
    }

    /// <summary>В гонках одинаковых и противоположных терминальных переходов публикует только победитель.</summary>
    [PostgresFact]
    public async Task ConcurrentTransitions_OnlyWinningUpdateEmitsEvent()
    {
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString);
        using var admin = await factory.CreateAdministratorClientAsync();
        foreach (var actions in new[] { ("cancel", "cancel"), ("complete", "complete"), ("cancel", "complete") })
        {
            var scenario = await ApiScenario.CreateAsync(admin, fixture);
            var booking = await CreateAsync(admin, scenario);
            var responses = await Task.WhenAll(admin.PatchAsync($"/api/bookings/{booking.Id}/{actions.Item1}", null),
                admin.PatchAsync($"/api/bookings/{booking.Id}/{actions.Item2}", null));
            try
            {
                var rows = await EventsAsync(scenario.MasterId);
                Assert.Equal(2, rows.Count);
                Assert.Single(rows, e => e.BookingId == booking.Id && e.EventType != "booking.created");
                if (actions.Item1 == actions.Item2)
                    Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
                else
                {
                    Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
                    Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
                }
            }
            finally { foreach (var response in responses) response.Dispose(); }
        }
    }

    /// <summary>Отказ издателя сохраняет успешный HTTP-результат и committed состояние PostgreSQL.</summary>
    [PostgresFact]
    public async Task DisabledPublisher_LeavesCreateAndStatusCommittedWithPendingEvents()
    {
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString);
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var booking = await CreateAsync(admin, scenario);
        using var changed = await admin.PatchAsync($"/api/bookings/{booking.Id}/complete", null);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await using var db = fixture.CreateContext();
        Assert.Equal(BookingStatus.Completed, (await db.Bookings.SingleAsync(b => b.Id == booking.Id)).Status);
        Assert.Equal(2, await db.BookingOutboxEvents.CountAsync(e => e.BookingId == booking.Id));
    }

    /// <summary>Два конфликтующих INSERT дают один committed BookingCreated.</summary>
    [PostgresFact]
    public async Task ConcurrentCreates_OnlyCommittedWinnerEmitsCreated()
    {
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString, new BookingInsertBarrier());
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var responses = await Task.WhenAll(admin.PostAsJsonAsync("/api/bookings", scenario.Request()),
            admin.PostAsJsonAsync("/api/bookings", scenario.Request()));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("booking.created", Assert.Single(await EventsAsync(scenario.MasterId)).EventType);
            }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    /// <summary>Проверяет реальные HTTP/SQL/AMQP события, HTTP 201 при отказе брокера и восстановление без рестарта API.</summary>
    [MessagingPostgresFact]
    public async Task RealApiCommit_PublishesThreeKindsToIsolatedRabbitMq()
    {
        await using var broker = new AsyncBroker();
        await broker.Fixture.InitializeAsync();
        var o = broker.Fixture.Options;
        var settings = new Dictionary<string, string?>
        {
            ["RabbitMq:Enabled"] = "true", ["RabbitMq:HostName"] = o.HostName, ["RabbitMq:Port"] = o.Port.ToString(),
            ["RabbitMq:UserName"] = o.UserName, ["RabbitMq:Password"] = o.Password, ["RabbitMq:VirtualHost"] = o.VirtualHost
        };
        var isolated = await fixture.CreateIsolatedDatabaseAsync();
        await using var factory = new SlotlyApiFactory(isolated, settings: settings);
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var cancelled = await CreateAsync(admin, scenario);
        using var cancel = await admin.PatchAsync($"/api/bookings/{cancelled.Id}/cancel", null);
        var completed = await CreateAsync(admin, scenario);
        using var complete = await admin.PatchAsync($"/api/bookings/{completed.Id}/complete", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        await using var connection = await broker.Fixture.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await BookingEventTopology.DeclareAsync(channel, CancellationToken.None);
        var types = new List<string>();
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var message = await ReceiveAsync(channel);
            Assert.NotNull(message);
            using var body = JsonDocument.Parse(message.Body);
            var root = body.RootElement;
            var id = root.GetProperty("eventId").GetGuid();
            Assert.True(ids.Add(id));
            Assert.Equal(id.ToString("D"), message.BasicProperties.MessageId);
            Assert.Contains(root.GetProperty("bookingId").GetInt32(), new[] { cancelled.Id, completed.Id });
            types.Add(root.GetProperty("eventType").GetString()!);
            await channel.BasicAckAsync(message.DeliveryTag, multiple: false);
        }
        Assert.Equal(2, types.Count(t => t == "booking.created"));
        Assert.Single(types, t => t == "booking.cancelled");
        Assert.Single(types, t => t == "booking.completed");

        // Перед остановкой брокера ждём SQL-отметки, иначе предыдущий confirm может пересечься со сбоем.
        await using var db = new Slotly.Infrastructure.Persistence.SlotlyDbContext(
            new DbContextOptionsBuilder<Slotly.Infrastructure.Persistence.SlotlyDbContext>().UseNpgsql(isolated).Options);
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            while (await db.BookingOutboxEvents.CountAsync(e => e.PublishedAtUtc != null, limit.Token) < 4)
                await Task.Delay(50, limit.Token);
        }
        await broker.Fixture.StopAsync();
        BookingResponse savedDuringOutage;
        Guid eventId;
        try
        {
            savedDuringOutage = await CreateAsync(admin, scenario, "11:00");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!await db.BookingOutboxEvents.AnyAsync(e => e.BookingId == savedDuringOutage.Id
                && e.Attempts >= 1 && e.LeaseId == null, timeout.Token))
                await Task.Delay(50, timeout.Token);
            var pending = await db.BookingOutboxEvents.AsNoTracking().SingleAsync(e => e.BookingId == savedDuringOutage.Id);
            Assert.Null(pending.PublishedAtUtc);
            eventId = pending.EventId;
            Assert.True(await db.Bookings.AnyAsync(b => b.Id == savedDuringOutage.Id));
        }
        finally { await broker.Fixture.StartAsync(); }
        factory.AdvanceClock(TimeSpan.FromSeconds(10));
        await using var recoveredConnection = await broker.Fixture.ConnectAsync();
        await using var recoveredChannel = await recoveredConnection.CreateChannelAsync();
        var recovered = await ReceiveAsync(recoveredChannel);
        using var recoveredBody = JsonDocument.Parse(recovered.Body);
        Assert.Equal(savedDuringOutage.Id, recoveredBody.RootElement.GetProperty("bookingId").GetInt32());
        Assert.Equal(eventId, recoveredBody.RootElement.GetProperty("eventId").GetGuid());
        Assert.Equal(eventId.ToString("D"), recovered.BasicProperties.MessageId);
        Assert.Equal("booking.created", recovered.RoutingKey);
        await recoveredChannel.BasicAckAsync(recovered.DeliveryTag, multiple: false);
    }

    private async Task<List<BookingOutboxEvent>> EventsAsync(int masterId)
    {
        await using var db = fixture.CreateContext();
        return await db.BookingOutboxEvents.AsNoTracking().Where(e => e.MasterId == masterId).ToListAsync();
    }

    private static async Task<RabbitMQ.Client.BasicGetResult> ReceiveAsync(IChannel channel)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var delivery = await channel.BasicGetAsync(BookingEventTopology.Queue, autoAck: false, limit.Token);
            if (delivery is not null) return delivery;
            await Task.Delay(50, limit.Token);
        }
    }

    private static async Task<BookingResponse> CreateAsync(HttpClient client, ApiScenario scenario, string start = "10:00")
    {
        using var response = await client.PostAsJsonAsync("/api/bookings", scenario.Request(start));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingResponse>())!;
    }
    private static async Task<HttpClient> MasterClientAsync(SlotlyApiFactory factory, HttpClient admin, int masterId)
    {
        var password = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        var login = "master-" + Guid.NewGuid().ToString("N");
        using var account = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(login, password, UserRole.Master, masterId));
        Assert.Equal(HttpStatusCode.Created, account.StatusCode);
        var client = factory.CreateApiClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(login, password));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }
    private sealed class AsyncBroker : IAsyncDisposable
    {
        public RabbitMqFixture Fixture { get; } = new();
        public ValueTask DisposeAsync() => new(Fixture.DisposeAsync());
    }
}

/// <summary>Полный путь HTTP → PostgreSQL → AMQP требует включения обеих изолированных инфраструктур.</summary>
public sealed class MessagingPostgresFactAttribute : FactAttribute
{
    /// <summary>Пропуск явно сообщает о невключённой инфраструктуре.</summary>
    public MessagingPostgresFactAttribute()
    {
        if (!PostgresFixture.Enabled || !RabbitMqFixture.Enabled)
            Skip = "Требуются SLOTLY_RUN_POSTGRES_TESTS=1 и SLOTLY_RUN_RABBITMQ_TESTS=1, Docker Engine.";
        Timeout = 120_000;
    }
}
