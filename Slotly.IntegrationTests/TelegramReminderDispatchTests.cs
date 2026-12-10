using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Slotly.Api.Dtos;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Telegram;
using Slotly.IntegrationTests.Infrastructure;
using Slotly.Worker.Telegram;

namespace Slotly.IntegrationTests;

/// <summary>Проверяет планирование и отправку напоминания без Telegram API и реального ожидания.</summary>
[Collection("PostgreSQL")]
public sealed class TelegramReminderDispatchTests(PostgresFixture fixture)
{
    /// <summary>Напоминание не уходит до срока, отправляется на границе и не отправляется повторно.</summary>
    [PostgresFact]
    public async Task ReminderDispatchesOnceAtScheduledUtc()
    {
        var connection = await fixture.CreateIsolatedDatabaseAsync();
        await using var api = new SlotlyApiFactory(connection, settings: new Dictionary<string, string?>
        {
            ["Telegram:Enabled"] = "true", ["Telegram:BotUsername"] = "slotly_test_bot"
        });
        using var admin = await api.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var created = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        var rawToken = new Uri(booking.TelegramLink!).Query["?start=".Length..];

        const long chatId = 5_000_000_099;
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(connection).Options;
        await using var db = new SlotlyDbContext(options);
        var links = new TelegramBookingService(db, api.Clock, TimeZoneInfo.Utc);
        Assert.True(await links.LinkAsync(rawToken, chatId, token));

        var services = new ServiceCollection()
            .AddDbContext<SlotlyDbContext>(o => o.UseNpgsql(connection))
            .AddSingleton(api.Clock)
            .AddSingleton(TimeZoneInfo.Utc)
            .AddScoped<NotificationQueue>();
        await using var provider = services.BuildServiceProvider();
        var transport = new RecordingClient();
        var worker = new ReminderService(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new TelegramOptions { Enabled = true }), transport, api.Clock,
            NullLogger<ReminderService>.Instance);

        // Первая задача — отдельное подтверждение, которое нельзя принять за напоминание.
        Assert.Equal(0, await worker.DispatchAsync(token));
        Assert.Contains("вы успешно записаны", Assert.Single(transport.Messages).Text);
        var startsAt = new DateTimeOffset(booking.Date.ToDateTime(booking.StartTime, DateTimeKind.Utc));
        var due = startsAt.AddHours(-24);
        var scheduled = await ReadReminderAsync(db);
        Assert.Equal(due, scheduled.ScheduledAtUtc);
        Assert.Equal(NotificationStatus.Pending, scheduled.Status);

        api.AdvanceClock(due - api.Clock.GetUtcNow() - TimeSpan.FromSeconds(1));
        Assert.Null(await worker.DispatchAsync(token));
        Assert.Single(transport.Messages);
        Assert.Equal(NotificationStatus.Pending, (await ReadReminderAsync(db)).Status);

        api.AdvanceClock(TimeSpan.FromSeconds(1));
        Assert.Equal(0, await worker.DispatchAsync(token));
        Assert.Null(await worker.DispatchAsync(token));
        Assert.Equal(2, transport.Messages.Count);
        Assert.Equal(chatId, transport.Messages[1].ChatId);
        Assert.Contains("напоминание о визите", transport.Messages[1].Text);
        var sent = await ReadReminderAsync(db);
        Assert.Equal(NotificationStatus.Sent, sent.Status);
        Assert.Equal(due, sent.SentAtUtc);
        Assert.Equal(1, sent.Attempts);
    }

    private static Task<BookingNotification> ReadReminderAsync(SlotlyDbContext db) =>
        db.BookingNotifications.AsNoTracking().SingleAsync(x => x.Kind == NotificationKind.Reminder);

    private sealed class RecordingClient : ITelegramClient
    {
        public List<(long ChatId, string Text)> Messages { get; } = [];

        public Task<TelegramUpdate[]> PollAsync(long? offset, CancellationToken token) =>
            throw new NotSupportedException();

        public Task SendAsync(long chatId, string text, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Messages.Add((chatId, text));
            return Task.CompletedTask;
        }
    }
}
