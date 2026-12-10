using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Slotly.Api.Dtos;
using Slotly.Contracts;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Messaging;
using Slotly.Infrastructure.Persistence;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Проверяет блокировки Outbox и транзакционные эффекты Inbox в PostgreSQL.</summary>
[Collection("PostgreSQL")]
public sealed class BookingReliabilityTests(PostgresFixture fixture)
{
    /// <summary>Активная аренда исключает второй захват. Новый экземпляр восстанавливает событие после срока.</summary>
    [PostgresFact]
    public async Task OutboxLeaseIsExclusiveAndRecoversAfterExpiry()
    {
        var connection = await fixture.CreateIsolatedDatabaseAsync();
        await using var api = new SlotlyApiFactory(connection);
        using var admin = await api.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var response = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
        response.EnsureSuccessStatusCode();

        var options = new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(connection).Options;
        await using var db1 = new SlotlyDbContext(options);
        await using var db2 = new SlotlyDbContext(options);
        var first = new BookingOutbox(db1, api.Clock);
        var second = new BookingOutbox(db2, api.Clock);
        var token = CancellationToken.None;
        var claims = await Task.WhenAll(first.ClaimAsync(TimeSpan.FromSeconds(30), token),
            second.ClaimAsync(TimeSpan.FromSeconds(30), token));
        var claimed = Assert.Single(claims, item => item is not null)!;
        Assert.Null(await second.ClaimAsync(TimeSpan.FromSeconds(30), token));

        api.AdvanceClock(TimeSpan.FromSeconds(31));
        await using var restarted = new SlotlyDbContext(options);
        var queue = new BookingOutbox(restarted, api.Clock);
        var recovered = await queue.ClaimAsync(TimeSpan.FromSeconds(30), token);
        Assert.NotNull(recovered);
        Assert.Equal(claimed.EventId, recovered.EventId);
        Assert.NotEqual(claimed.LeaseId, recovered.LeaseId);
        Assert.Equal(0, await first.FinishAsync(claimed, true, token));
        Assert.Equal(1, await queue.FinishAsync(recovered, true, token));
        Assert.Null(await queue.ClaimAsync(TimeSpan.FromSeconds(30), token));
    }

    /// <summary>Rollback отменяет и эффект, и отметку. Конкурентный повтор применяет один эффект.</summary>
    [PostgresFact]
    public async Task InboxRollbackAndConcurrentRedelivery()
    {
        await using var api = fixture.CreateFactory();
        using var admin = await api.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var response = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
        response.EnsureSuccessStatusCode();
        var booking = (await response.Content.ReadFromJsonAsync<BookingResponse>())!;
        var message = new BookingCreated(Guid.NewGuid(), api.Clock.GetUtcNow(), booking.Id, booking.MasterId, booking.ServiceId);
        var token = CancellationToken.None;

        await using var db1 = fixture.CreateContext();
        await using var db2 = fixture.CreateContext();
        var first = new BookingInbox(db1, api.Clock);
        var second = new BookingInbox(db2, api.Clock);
        await Assert.ThrowsAsync<TimeoutException>(() => first.ApplyAsync(message, async ct =>
        {
            await db1.Bookings.Where(x => x.Id == booking.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, BookingStatus.Cancelled), ct);
            throw new TimeoutException();
        }, token));
        Assert.False(await db2.ProcessedBookingEvents.AnyAsync(x => x.EventId == message.EventId));
        Assert.Equal(BookingStatus.Confirmed, await db2.Bookings.Where(x => x.Id == booking.Id)
            .Select(x => x.Status).SingleAsync());

        var calls = 0;
        Task Apply(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            return Task.Delay(50, ct);
        }

        var results = await Task.WhenAll(first.ApplyAsync(message, Apply, token), second.ApplyAsync(message, Apply, token));
        Assert.Single(results, applied => applied);
        Assert.Equal(1, calls);
        Assert.Equal(1, await db2.ProcessedBookingEvents.CountAsync(x => x.EventId == message.EventId));
    }
}
