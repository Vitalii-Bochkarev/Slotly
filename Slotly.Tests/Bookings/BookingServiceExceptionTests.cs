using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;
using Slotly.Infrastructure.Persistence;
using static Slotly.Tests.Bookings.ScriptedBookingDatabase;

namespace Slotly.Tests.Bookings;

/// <summary>Регрессии обработки исключений на полном пути CreateAsync без PostgreSQL.</summary>
public class BookingServiceExceptionTests
{
    [Theory]
    [InlineData((int)Stage.Begin)]
    [InlineData((int)Stage.Read)]
    [InlineData((int)Stage.Save)]
    [InlineData((int)Stage.Commit)]
    public async Task CreateAsync_SerializationFailureAtAnyStage_ReturnsConflict(int stageValue)
    {
        var stage = (Stage)stageValue;
        var database = new ScriptedBookingDatabase { FailureStage = stage, Failure = Postgres("40001") };
        await using var context = database.CreateContext();

        var result = await Service(context).CreateAsync(Command(), CancellationToken.None);

        Assert.Equal(BookingResultStatus.Conflict, result.Status);
        Assert.Empty(context.ChangeTracker.Entries<Booking>());
        Assert.Equal(stage != Stage.Begin, database.TransactionDisposed);
        Assert.Equal(stage is Stage.Read or Stage.Save ? 1 : 0, database.Rollbacks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_WrappedSerializationFailure_ReturnsConflict(bool strategyWrapper)
    {
        Exception error = new DbUpdateException("Ошибка сохранения.", Postgres("40001"));
        if (strategyWrapper)
            error = new InvalidOperationException("Обёртка стратегии провайдера.", error);
        var database = new ScriptedBookingDatabase { FailureStage = Stage.Save, Failure = error };
        await using var context = database.CreateContext();

        Assert.Equal(BookingResultStatus.Conflict, (await Service(context).CreateAsync(Command(), CancellationToken.None)).Status);
        Assert.Equal(1, database.Rollbacks);
        Assert.Empty(context.ChangeTracker.Entries<Booking>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CreateAsync_DeadlockFromConcurrentGistInsert_ReturnsConflict(int wrapper)
    {
        Exception error = Postgres(PostgresErrorCodes.DeadlockDetected);
        if (wrapper > 0)
            error = new DbUpdateException("Ошибка сохранения.", error);
        if (wrapper > 1)
            error = new InvalidOperationException("Обёртка стратегии провайдера.", error);
        var database = new ScriptedBookingDatabase { FailureStage = Stage.Save, Failure = error };
        await using var context = database.CreateContext();

        var result = await Service(context).CreateAsync(Command(), CancellationToken.None);

        Assert.Equal(BookingResultStatus.Conflict, result.Status);
        Assert.Equal(1, database.Rollbacks);
        Assert.Empty(context.ChangeTracker.Entries<Booking>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_ExpectedExclusionDirectOrWrapped_ReturnsConflict(bool wrapped)
    {
        Exception error = Postgres("23P01", "EX_Bookings_MasterTime");
        if (wrapped)
            error = new DbUpdateException("Ошибка сохранения.", error);
        var database = new ScriptedBookingDatabase { FailureStage = Stage.Save, Failure = error };
        await using var context = database.CreateContext();

        var result = await Service(context).CreateAsync(Command(), CancellationToken.None);

        Assert.Equal(BookingResultStatus.Conflict, result.Status);
        Assert.DoesNotContain("Секретный DETAIL", result.Message);
        Assert.Equal(1, database.Rollbacks);
        Assert.Empty(context.ChangeTracker.Entries<Booking>());
    }

    [Theory]
    [InlineData("23P01", "OtherConstraint", false)]
    [InlineData("23P01", "OtherConstraint", true)]
    [InlineData("23P01", null, true)]
    [InlineData("23503", "FK_Bookings_Masters_MasterId", true)]
    [InlineData("23505", "SomeUniqueIndex", false)]
    [InlineData("23514", "CK_Bookings_Hours", true)]
    [InlineData("42501", null, false)]
    public async Task CreateAsync_UnexpectedPostgresError_IsNotConvertedToConflict(string state, string? constraint, bool wrapped)
    {
        Exception error = Postgres(state, constraint);
        if (wrapped)
            error = new DbUpdateException("Ошибка сохранения.", error);
        var database = new ScriptedBookingDatabase { FailureStage = Stage.Save, Failure = error };
        await using var context = database.CreateContext();

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => Service(context).CreateAsync(Command(), CancellationToken.None));

        Assert.Same(error, thrown);
        Assert.True(database.TransactionDisposed);
        Assert.Equal(1, database.Rollbacks);
    }

    [Theory]
    [InlineData((int)Stage.Begin)]
    [InlineData((int)Stage.Read)]
    [InlineData((int)Stage.Save)]
    [InlineData((int)Stage.Commit)]
    public async Task CreateAsync_CancellationAtAnyStage_Propagates(int stageValue)
    {
        var stage = (Stage)stageValue;
        using var cancellation = new CancellationTokenSource();
        var database = new ScriptedBookingDatabase
        {
            FailureStage = stage, Failure = new OperationCanceledException(cancellation.Token), BeforeFailure = cancellation.Cancel
        };
        await using var context = database.CreateContext();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(context).CreateAsync(Command(), cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.False(database.RollbackToken.CanBeCanceled);
    }

    [Fact]
    public async Task CreateAsync_PreCancelledToken_ThrowsBeforeAnyTransaction()
    {
        var database = new ScriptedBookingDatabase();
        await using var context = database.CreateContext();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(context).CreateAsync(Command(), cancellation.Token));

        Assert.False(database.TransactionCreated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CreateAsync_UnrecognizedWrappersAndErrors_Propagate(int variant)
    {
        Exception error = variant switch
        {
            0 => new DbUpdateException("Ошибка без PostgreSQL-кода.", new IOException("Ошибка сети.")),
            1 => new InvalidOperationException("Не ошибка сериализации.", Postgres("23P01", "EX_Bookings_MasterTime")),
            2 => new IOException("Неизвестная обёртка.", Postgres("40001")),
            _ => new DbUpdateException("Обёрнутая отмена.", new OperationCanceledException())
        };
        var database = new ScriptedBookingDatabase { FailureStage = Stage.Save, Failure = error };
        await using var context = database.CreateContext();

        Assert.Same(error, await Assert.ThrowsAnyAsync<Exception>(() => Service(context).CreateAsync(Command(), CancellationToken.None)));
        Assert.Equal(1, database.Rollbacks);
    }

    [Fact]
    public async Task CreateAsync_CancellationRacesWithConflict_CleansUpAndPropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var database = new ScriptedBookingDatabase
        {
            FailureStage = Stage.Save, Failure = Postgres("40001"), BeforeFailure = cancellation.Cancel
        };
        await using var context = database.CreateContext();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(context).CreateAsync(Command(), cancellation.Token));

        Assert.Equal(1, database.Rollbacks);
        Assert.False(database.RollbackToken.CanBeCanceled);
        Assert.Empty(context.ChangeTracker.Entries<Booking>());
    }

    [Fact]
    public async Task CreateAsync_FailedCommitStillActive_IsRolledBack()
    {
        var database = new ScriptedBookingDatabase
        {
            FailureStage = Stage.Commit, Failure = Postgres("40001"), CompleteOnCommitFailure = false
        };
        await using var context = database.CreateContext();

        Assert.Equal(BookingResultStatus.Conflict, (await Service(context).CreateAsync(Command(), CancellationToken.None)).Status);
        Assert.Equal(1, database.Rollbacks);
    }

    [Fact]
    public async Task CreateAsync_RollbackError_IsNotConvertedToBookingConflict()
    {
        var failure = new NpgsqlException("Соединение потеряно при откате.");
        var database = new ScriptedBookingDatabase
        {
            FailureStage = Stage.Save, Failure = Postgres("40001"), RollbackFailure = failure
        };
        await using var context = database.CreateContext();

        Assert.Same(failure, await Assert.ThrowsAsync<NpgsqlException>(() => Service(context).CreateAsync(Command(), CancellationToken.None)));
    }

    [Fact]
    public async Task CreateAsync_NetworkFailureAtCommit_PropagatesWithoutClaimingConflictOrSuccess()
    {
        var failure = new NpgsqlException("Связь потеряна; исход COMMIT неизвестен.", new TimeoutException());
        var database = new ScriptedBookingDatabase { FailureStage = Stage.Commit, Failure = failure };
        await using var context = database.CreateContext();

        Assert.Same(failure, await Assert.ThrowsAsync<NpgsqlException>(() => Service(context).CreateAsync(Command(), CancellationToken.None)));
    }

    [Fact]
    public async Task CreateAsync_EarlyNotFound_DisposesAndRollsBackWithoutSaving()
    {
        var database = new ScriptedBookingDatabase { MasterExists = false };
        await using var context = database.CreateContext();

        Assert.Equal(BookingResultStatus.NotFound, (await Service(context).CreateAsync(Command(), CancellationToken.None)).Status);
        Assert.Equal(1, database.Rollbacks);
        Assert.Equal(0, database.Saves);
    }

    [Fact]
    public async Task CreateAsync_Success_CommitsWithoutRollback()
    {
        var database = new ScriptedBookingDatabase();
        await using var context = database.CreateContext();

        var result = await Service(context).CreateAsync(Command(), CancellationToken.None);

        Assert.Equal(BookingResultStatus.Success, result.Status);
        Assert.Equal(42, result.Booking!.Id);
        Assert.Equal(1, database.Saves);
        Assert.Equal(1, database.Commits);
        Assert.Equal(0, database.Rollbacks);
        Assert.True(database.TransactionDisposed);
    }

    private static BookingService Service(SlotlyDbContext context) =>
        new(context, new AvailabilityService(context), new FixedClock(), TimeZoneInfo.Utc);
    private static CreateBookingCommand Command() => new(1, 1, "Анна", "1234567", new(2026, 11, 6), new(10, 0));
    private static PostgresException Postgres(string state, string? constraint = null) =>
        new("Ошибка сервера.", "ERROR", "ERROR", state, detail: "Секретный DETAIL", constraintName: constraint);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }
}
