using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using Slotly.Api.Dtos;
using Slotly.Contracts;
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
        var recorder = Recorder();
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString, eventPublisher: recorder);
        using var admin = await factory.CreateAdministratorClientAsync();
        using var anonymous = factory.CreateApiClient();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var first = await CreateAsync(anonymous, scenario);
        Assert.IsType<BookingCreated>(Assert.Single(recorder.Events));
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
        Assert.Equal(2, recorder.Events.Count);

        using var cancelled = await master.PatchAsync($"/api/bookings/{first.Id}/cancel", null);
        using var repeated = await master.PatchAsync($"/api/bookings/{first.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        using var incompatible = await admin.PatchAsync($"/api/bookings/{first.Id}/complete", null);
        Assert.Equal(HttpStatusCode.Conflict, incompatible.StatusCode);
        Assert.Single(recorder.Events.OfType<BookingCancelled>());

        using var completed = await admin.PatchAsync($"/api/bookings/{foreign.Id}/complete", null);
        using var completedAgain = await admin.PatchAsync($"/api/bookings/{foreign.Id}/complete", null);
        using var cancelCompleted = await admin.PatchAsync($"/api/bookings/{foreign.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, completedAgain.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancelCompleted.StatusCode);
        Assert.Single(recorder.Events.OfType<BookingCompleted>());
        Assert.Equal(4, recorder.Events.Count);
        Assert.Equal(4, recorder.Events.Select(e => e.EventId).Distinct().Count());
        Assert.Empty(recorder.VerificationErrors);
    }

    /// <summary>В гонках одинаковых и противоположных терминальных переходов публикует только победитель.</summary>
    [PostgresFact]
    public async Task ConcurrentTransitions_OnlyWinningUpdateEmitsEvent()
    {
        var recorder = Recorder();
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString, eventPublisher: recorder);
        using var admin = await factory.CreateAdministratorClientAsync();
        foreach (var actions in new[] { ("cancel", "cancel"), ("complete", "complete"), ("cancel", "complete") })
        {
            var scenario = await ApiScenario.CreateAsync(admin, fixture);
            var booking = await CreateAsync(admin, scenario);
            var before = recorder.Events.Count;
            var responses = await Task.WhenAll(admin.PatchAsync($"/api/bookings/{booking.Id}/{actions.Item1}", null),
                admin.PatchAsync($"/api/bookings/{booking.Id}/{actions.Item2}", null));
            try
            {
                Assert.Equal(before + 1, recorder.Events.Count);
                Assert.Single(recorder.Events, e => e.BookingId == booking.Id && e is not BookingCreated);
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
        Assert.Empty(recorder.VerificationErrors);
    }

    /// <summary>Отказ издателя сохраняет успешный HTTP-результат и committed состояние PostgreSQL.</summary>
    [PostgresFact]
    public async Task FailedPublication_LeavesCreateAndStatusSuccessfulAndCommitted()
    {
        var recorder = Recorder(fail: true);
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString, eventPublisher: recorder);
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var booking = await CreateAsync(admin, scenario);
        using var changed = await admin.PatchAsync($"/api/bookings/{booking.Id}/complete", null);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await using var db = fixture.CreateContext();
        Assert.Equal(BookingStatus.Completed, (await db.Bookings.SingleAsync(b => b.Id == booking.Id)).Status);
        Assert.Equal(2, recorder.Events.Count);
        Assert.Empty(recorder.VerificationErrors);
    }

    /// <summary>Два конфликтующих INSERT дают один committed BookingCreated.</summary>
    [PostgresFact]
    public async Task ConcurrentCreates_OnlyCommittedWinnerEmitsCreated()
    {
        var recorder = Recorder();
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString, new BookingInsertBarrier(), eventPublisher: recorder);
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var responses = await Task.WhenAll(admin.PostAsJsonAsync("/api/bookings", scenario.Request()),
            admin.PostAsJsonAsync("/api/bookings", scenario.Request()));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.IsType<BookingCreated>(Assert.Single(recorder.Events));
            Assert.Empty(recorder.VerificationErrors);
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
        await using var factory = new SlotlyApiFactory(fixture.ConnectionString, settings: settings);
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
        var types = new List<string>();
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var message = await channel.BasicGetAsync(RabbitMqBookingEventPublisher.Queue, autoAck: false);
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

        // Теперь проверяем отказ настоящего транспорта на том же живом HTTP host, без fake publisher.
        await broker.Fixture.StopAsync();
        BookingResponse savedDuringOutage;
        try
        {
            savedDuringOutage = await CreateAsync(admin, scenario, "11:00");
            await using var observer = fixture.CreateContext();
            Assert.True(await observer.Bookings.AnyAsync(b => b.Id == savedDuringOutage.Id));
        }
        finally { await broker.Fixture.StartAsync(); }
        var afterRecovery = await CreateAsync(admin, scenario, "12:00");
        await using var recoveredConnection = await broker.Fixture.ConnectAsync();
        await using var recoveredChannel = await recoveredConnection.CreateChannelAsync();
        var recovered = await recoveredChannel.BasicGetAsync(RabbitMqBookingEventPublisher.Queue, autoAck: false);
        Assert.NotNull(recovered);
        using var recoveredBody = JsonDocument.Parse(recovered.Body);
        Assert.Equal(afterRecovery.Id, recoveredBody.RootElement.GetProperty("bookingId").GetInt32());
        Assert.Equal("booking.created", recovered.RoutingKey);
        await recoveredChannel.BasicAckAsync(recovered.DeliveryTag, multiple: false);
        Assert.Equal(0u, await recoveredChannel.MessageCountAsync(RabbitMqBookingEventPublisher.Queue));
    }

    private RecordingPublisher Recorder(bool fail = false) => new(async message =>
    {
        // Другое SQL-соединение видит только committed состояние, а не tracked entity исходного запроса.
        await using var observer = fixture.CreateContext();
        var stored = await observer.Bookings.AsNoTracking().SingleAsync(b => b.Id == message.BookingId);
        Assert.Equal(message.MasterId, stored.MasterId);
        Assert.Equal(message.ServiceId, stored.ServiceId);
        Assert.Equal(message switch { BookingCancelled => BookingStatus.Cancelled, BookingCompleted => BookingStatus.Completed,
            _ => BookingStatus.Confirmed }, stored.Status);
        if (fail) throw new InvalidOperationException("synthetic broker failure");
    });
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
    private sealed class RecordingPublisher(Func<BookingEvent, Task> action) : IBookingEventPublisher
    {
        public ConcurrentQueue<BookingEvent> Events { get; } = new();
        public ConcurrentQueue<Exception> VerificationErrors { get; } = new();
        public async Task PublishAsync(BookingEvent message, CancellationToken cancellationToken)
        {
            Events.Enqueue(message);
            try { await action(message); }
            catch (Xunit.Sdk.XunitException error) { VerificationErrors.Enqueue(error); throw; }
        }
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
