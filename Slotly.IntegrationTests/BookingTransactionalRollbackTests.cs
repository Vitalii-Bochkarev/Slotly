using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Проверяет атомарность Booking и Outbox при реальном отклонении COMMIT PostgreSQL.</summary>
[Collection("PostgreSQL")]
public sealed class BookingTransactionalRollbackTests(PostgresFixture fixture)
{
    private const string GuardConstraint = "FK_TestOutbox_AllowedEventKind";

    /// <summary>Откат создания удаляет бронирование, исходящее событие и право привязки Telegram.</summary>
    [PostgresFact]
    public async Task RejectedCommitRollsBackCreationOutboxAndTelegramRight()
    {
        await using var db = await CreateDatabaseWithDeferredGuardAsync();
        var probe = new CommitFailureProbe();
        await using var api = new SlotlyApiFactory(db.Database.GetConnectionString()!, probe,
            new Dictionary<string, string?> { ["Telegram:Enabled"] = "true", ["Telegram:BotUsername"] = "slotly_test_bot" });
        using var admin = await api.CreateAdministratorClientAsync();
        using var visitor = api.CreateApiClient();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);

        using var rejected = await visitor.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        probe.AssertDeferredConstraintFailure();
        Assert.False(await db.Bookings.AnyAsync());
        Assert.False(await db.BookingOutboxEvents.AnyAsync());
        Assert.False(await db.TelegramLinkTokens.AnyAsync());

        await AllowEventAsync(db, "booking.created");
        using var retry = await visitor.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var booking = (await retry.Content.ReadFromJsonAsync<BookingResponse>())!;
        Assert.Single(await db.Bookings.AsNoTracking().ToListAsync());
        var fact = Assert.Single(await db.BookingOutboxEvents.AsNoTracking().ToListAsync());
        Assert.Equal(booking.Id, fact.BookingId);
        Assert.Equal("booking.created", fact.EventType);
        Assert.Equal(booking.Id, (await db.TelegramLinkTokens.AsNoTracking().SingleAsync()).BookingId);
    }

    /// <summary>Отказ COMMIT отмены оставляет запись подтверждённой и не создаёт факт отмены.</summary>
    [PostgresFact]
    public Task RejectedCommitRollsBackCancellationAndOutbox() =>
        AssertTerminalRollbackAsync("cancel", "booking.cancelled", BookingStatus.Cancelled);

    /// <summary>Отказ COMMIT завершения оставляет запись подтверждённой и не создаёт факт завершения.</summary>
    [PostgresFact]
    public Task RejectedCommitRollsBackCompletionAndOutbox() =>
        AssertTerminalRollbackAsync("complete", "booking.completed", BookingStatus.Completed);

    private async Task AssertTerminalRollbackAsync(string action, string eventType, BookingStatus target)
    {
        await using var db = await CreateDatabaseWithDeferredGuardAsync();
        await AllowEventAsync(db, "booking.created");
        var probe = new CommitFailureProbe();
        await using var api = new SlotlyApiFactory(db.Database.GetConnectionString()!, probe);
        using var admin = await api.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var created = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        var before = await db.BookingOutboxEvents.AsNoTracking().SingleAsync();
        Assert.Equal("booking.created", before.EventType);

        using var rejected = await admin.PatchAsync($"/api/bookings/{booking.Id}/{action}", null);
        Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        probe.AssertDeferredConstraintFailure();
        Assert.Equal(BookingStatus.Confirmed, (await db.Bookings.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(before.EventId, (await db.BookingOutboxEvents.AsNoTracking().SingleAsync()).EventId);

        await AllowEventAsync(db, eventType);
        using var retry = await admin.PatchAsync($"/api/bookings/{booking.Id}/{action}", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(target, (await db.Bookings.AsNoTracking().SingleAsync()).Status);
        var facts = await db.BookingOutboxEvents.AsNoTracking().ToListAsync();
        Assert.Equal(2, facts.Count);
        Assert.Contains(facts, fact => fact.EventId == before.EventId);
        var terminal = Assert.Single(facts, fact => fact.EventType == eventType);
        Assert.Equal(booking.Id, terminal.BookingId);
    }

    private async Task<SlotlyDbContext> CreateDatabaseWithDeferredGuardAsync()
    {
        var connection = await fixture.CreateIsolatedDatabaseAsync();
        var options = new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(connection).Options;
        var db = new SlotlyDbContext(options);
        try
        {
            // Отложенный FK принимает INSERT во время SaveChanges, а его проверка отклоняет настоящий COMMIT.
            // DDL выполняется только в отдельной БД, созданной внутри Testcontainer.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "TestAllowedBookingEventKinds" ("EventType" varchar(32) PRIMARY KEY);
                ALTER TABLE "BookingOutboxEvents" ADD CONSTRAINT "FK_TestOutbox_AllowedEventKind"
                FOREIGN KEY ("EventType") REFERENCES "TestAllowedBookingEventKinds" ("EventType")
                DEFERRABLE INITIALLY DEFERRED;
                """);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static Task<int> AllowEventAsync(SlotlyDbContext db, string eventType) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "TestAllowedBookingEventKinds" ("EventType") VALUES ({eventType})""");

    private sealed class CommitFailureProbe : DbTransactionInterceptor
    {
        private readonly ConcurrentQueue<(string Action, string? SqlState, string? Constraint)> failures = new();

        public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            var postgres = eventData.Exception as PostgresException;
            failures.Enqueue((eventData.Action, postgres?.SqlState, postgres?.ConstraintName));
            return Task.CompletedTask;
        }

        public void AssertDeferredConstraintFailure()
        {
            var failure = Assert.Single(failures);
            Assert.Equal("Commit", failure.Action, ignoreCase: true);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, failure.SqlState);
            Assert.Equal(GuardConstraint, failure.Constraint);
        }
    }
}
