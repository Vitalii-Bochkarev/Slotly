using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Telegram;
using Slotly.Worker.Telegram;

namespace Slotly.Tests.Telegram;

/// <summary>Проверки одноразовых прав, календарной логики и транспорта без сети.</summary>
public sealed class TelegramTests
{
    /// <summary>Ссылка содержит случайный идентификатор, а БД получает только его SHA-256.</summary>
    [Fact]
    public void TokenHasTelegramAlphabetAndDoesNotStoreRawValue()
    {
        var now = DateTimeOffset.UnixEpoch;
        var options = new TelegramOptions { BotUsername = "slotly_test_bot" };
        var booking = new Booking();
        var (url, stored) = TelegramToken.Issue(booking, now, options);
        var second = TelegramToken.Issue(booking, now, options);
        var raw = new Uri(url).Query["?start=".Length..];
        Assert.Matches("^[A-Za-z0-9_-]{43}$", raw);
        Assert.Equal(TelegramToken.Hash(raw), stored.TokenHash);
        Assert.NotEqual(raw, stored.TokenHash);
        Assert.NotEqual(second.Token.TokenHash, stored.TokenHash);
        Assert.Equal(now.AddMinutes(30), stored.ExpiresAtUtc);
        Assert.Null(TelegramToken.Hash(raw + "!"));
    }

    /// <summary>Проверяет срок в UTC, позднюю запись/привязку и терминальные статусы.</summary>
    [Theory]
    [InlineData(0, -1, -1, true)]
    [InlineData(0, 1, 1, false)]
    [InlineData(0, -1, 1, false)]
    [InlineData(1, -1, -1, false)]
    [InlineData(2, -1, -1, false)]
    public void ReminderUsesSalonTimeAndEligibility(int status, int creationOffset, int linkedOffset, bool scheduled)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Barnaul");
        var expected = new DateTimeOffset(2030, 12, 4, 6, 0, 0, TimeSpan.Zero);
        var booking = new Booking
        {
            Date = new(2030, 12, 5), StartTime = new(13, 0), CreatedAtUtc = expected.AddMinutes(creationOffset),
            Status = (BookingStatus)status
        };
        Assert.Equal(scheduled ? expected : (DateTimeOffset?)null,
            TelegramBookingService.ReminderAt(booking, expected.AddMinutes(linkedOffset), zone));
    }

    /// <summary>Текст содержит детали визита, но никогда не телефон.</summary>
    [Fact]
    public void MessageUsesActualDetails()
    {
        var booking = new Booking { ClientName = "Екатерина", ClientPhone = "0000000000", Date = new(2030, 12, 5),
            StartTime = new(13, 0), EndTime = new(14, 30), Master = new Master { FirstName = "Анна", LastName = "Иванова" },
            Service = new Service { Name = "Маникюр", Price = 2500 } };
        var text = TelegramBookingService.Format(booking, NotificationKind.Confirmation);
        Assert.Contains("Екатерина", text);
        Assert.Contains("5 декабря", text);
        Assert.Contains("13:00–14:30", text);
        Assert.Contains("Маникюр", text);
        Assert.DoesNotContain(booking.ClientPhone, text);
    }

    /// <summary>Отключённый клиент не вызывает HTTP-обработчик.</summary>
    [Fact]
    public async Task DisabledClientDoesNotAccessNetwork()
    {
        var transport = new StubHandler(_ => throw new InvalidOperationException());
        using var http = new HttpClient(transport);
        var client = new TelegramClient(http, Options.Create(new TelegramOptions()));
        await Assert.ThrowsAsync<TelegramFailure>(() => client.SendAsync(123, "test", CancellationToken.None));
        Assert.Equal(0, transport.Calls);
    }

    /// <summary>HTTP 429 сохраняет retry_after, ошибки Telegram не содержат тело ответа.</summary>
    [Theory]
    [InlineData(429, 17)]
    [InlineData(403, 0)]
    public async Task BotApiErrorsAreSanitized(int code, int wait)
    {
        var transport = new StubHandler(_ => new HttpResponseMessage((HttpStatusCode)code)
        {
            Content = new StringContent("""{"ok":false,"description":"never-log-this","parameters":{"retry_after":17}}""",
                Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(transport);
        var client = new TelegramClient(http, Options.Create(new TelegramOptions { Enabled = true }));
        var error = await Assert.ThrowsAsync<TelegramFailure>(() => client.SendAsync(123, "test", CancellationToken.None));
        Assert.Equal(code, error.Code);
        Assert.Equal(wait, error.RetryAfter);
        Assert.DoesNotContain("never-log-this", error.ToString());
    }

    /// <summary>Polling передаёт offset и принимает 64-битный идентификатор личного чата.</summary>
    [Fact]
    public async Task PollDeserializesPrivateUpdate()
    {
        var transport = new StubHandler(request =>
        {
            Assert.EndsWith("/getUpdates", request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":[{"update_id":123,"message":{"chat":{"id":5000000001,"type":"private"},"text":"/help"}}]}""")
            };
        });
        using var http = new HttpClient(transport);
        var client = new TelegramClient(http, Options.Create(new TelegramOptions { Enabled = true }));
        var update = Assert.Single(await client.PollAsync(123, CancellationToken.None));
        Assert.Equal(123, update.Id);
        Assert.Equal(5000000001L, update.Message!.Chat.Id);
        Assert.Equal("/help", update.Message.Text);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(reply(request));
        }
    }
}
