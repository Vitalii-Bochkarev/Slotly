using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Проверки настоящей конкуренции: независимые запросы, DbContext и транзакции PostgreSQL.</summary>
[Collection("PostgreSQL")]
[Trait("Category", "PostgreSQL")]
public sealed class BookingConcurrencyTests(PostgresFixture fixture)
{
    [PostgresFact]
    public Task SameStart_OnlyOnePostCreatesBooking() => AssertPostRaceAsync("10:00", "10:00", 60, false);

    [PostgresFact]
    public Task OverlappingIntervals_OnlyOnePostCreatesBooking() => AssertPostRaceAsync("10:00", "10:30", 90, false);

    [PostgresFact]
    public Task TouchingIntervals_BothPostsSucceed() => AssertPostRaceAsync("10:00", "11:00", 60, true);

    [PostgresFact]
    public async Task DifferentMasters_SameTimeIsAllowed()
    {
        await using var factory = fixture.CreateFactory(new BookingInsertBarrier());
        using var client = await factory.CreateAdministratorClientAsync();
        var first = await ApiScenario.CreateAsync(client, fixture);
        var second = await ApiScenario.CreateAsync(client, fixture);
        using var extraShift = await client.PutAsJsonAsync($"/api/masters/{second.MasterId}/schedule-exceptions/{first.Date:yyyy-MM-dd}",
            new { isWorkingDay = true, startTime = "10:00", endTime = "20:00", endDayOffset = 0 });
        Assert.Equal(HttpStatusCode.NoContent, extraShift.StatusCode);
        second = second with { Date = first.Date };
        var responses = await Task.WhenAll(client.PostAsJsonAsync("/api/bookings", first.Request()), client.PostAsJsonAsync("/api/bookings", second.Request()));
        try { Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode)); }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [PostgresFact]
    public async Task CancelAndComplete_OnlyOneTerminalTransitionWins()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var created = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        var responses = await Task.WhenAll(client.PatchAsync($"/api/bookings/{booking.Id}/cancel", null),
            client.PatchAsync($"/api/bookings/{booking.Id}/complete", null));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            var stored = await client.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}");
            Assert.Contains(stored!.Status, new[] { BookingStatus.Cancelled, BookingStatus.Completed });
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [PostgresFact]
    public async Task IndependentTransactions_SecondWaitsThenGetsExpected23P01()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var first = new NpgsqlConnection(fixture.ConnectionString);
        await using var second = new NpgsqlConnection(fixture.ConnectionString);
        await using var observer = new NpgsqlConnection(fixture.ConnectionString);
        await first.OpenAsync(token);
        await second.OpenAsync(token);
        await observer.OpenAsync(token);
        await using var firstTransaction = await first.BeginTransactionAsync(token);
        await using var secondTransaction = await second.BeginTransactionAsync(token);
        await InsertAsync(first, firstTransaction, scenario, "10:00", token);
        var pendingInsert = InsertAsync(second, secondTransaction, scenario, "10:30", token);

        // Проверяем реальную блокировку по backend PID. Никакой случайный Sleep не считается доказательством ожидания.
        await using var blocked = new NpgsqlCommand("SELECT @first = ANY(pg_blocking_pids(@second))", observer);
        blocked.Parameters.AddWithValue("first", first.ProcessID);
        blocked.Parameters.AddWithValue("second", second.ProcessID);
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        while (!(bool)(await blocked.ExecuteScalarAsync(token))!)
        {
            if (pendingInsert.IsCompleted)
            {
                await pendingInsert;
                Assert.Fail("Вторая вставка завершилась до фиксации первой, блокировка не подтверждена.");
            }
            await poll.WaitForNextTickAsync(token);
        }
        await firstTransaction.CommitAsync(token);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => pendingInsert);
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, exception.SqlState);
        Assert.Equal("EX_Bookings_MasterTime", exception.ConstraintName);
        await secondTransaction.RollbackAsync(token);
    }

    private async Task AssertPostRaceAsync(string firstStart, string secondStart, int duration, bool bothSucceed)
    {
        await using var factory = fixture.CreateFactory(new BookingInsertBarrier());
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture, duration);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var responses = await Task.WhenAll(client.PostAsJsonAsync("/api/bookings", scenario.Request(firstStart), timeout.Token),
            client.PostAsJsonAsync("/api/bookings", scenario.Request(secondStart), timeout.Token));
        try
        {
            Assert.Equal(bothSucceed ? 2 : 1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.Equal(bothSucceed ? 0 : 1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
            await using var context = fixture.CreateContext();
            Assert.Equal(bothSucceed ? 2 : 1, await context.Bookings.CountAsync(booking => booking.MasterId == scenario.MasterId
                && booking.Date == scenario.Date && booking.Status == BookingStatus.Confirmed, timeout.Token));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    private static async Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ApiScenario scenario,
        string start, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO "Bookings" ("MasterId", "ServiceId", "ClientName", "ClientPhone", "Date", "StartTime", "EndTime", "Status", "CreatedAtUtc")
            VALUES (@master, @service, 'Тестовый клиент', '0000000000', @date, @start, @end, 0, @created)
            """, connection, transaction) { CommandTimeout = 20 };
        command.Parameters.AddWithValue("master", scenario.MasterId);
        command.Parameters.AddWithValue("service", scenario.ServiceId);
        command.Parameters.AddWithValue("date", scenario.Date);
        var startTime = TimeOnly.ParseExact(start, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        command.Parameters.AddWithValue("start", startTime);
        command.Parameters.AddWithValue("end", startTime.AddHours(1));
        command.Parameters.AddWithValue("created", DateTimeOffset.UtcNow);
        await command.ExecuteNonQueryAsync(token);
    }
}
