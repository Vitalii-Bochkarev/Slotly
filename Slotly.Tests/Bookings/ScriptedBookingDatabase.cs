using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Bookings;

// Стенд выполняет реальный CreateAsync и реальные EF-запросы AvailabilityService, но не открывает сеть.
// Он моделирует места отказов и жизненный цикл транзакции, а не поведение GiST на сервере PostgreSQL.
internal sealed class ScriptedBookingDatabase
{
    internal enum Stage { Begin, Read, Save, Commit }

    public Stage? FailureStage { get; init; }
    public Exception? Failure { get; init; }
    public Action? BeforeFailure { get; init; }
    public Exception? RollbackFailure { get; init; }
    public bool CompleteOnCommitFailure { get; init; } = true;
    public bool MasterExists { get; init; } = true;
    public bool TransactionCreated { get; private set; }
    public bool TransactionDisposed { get; private set; }
    public bool TransactionCompleted { get; private set; }
    public int Rollbacks { get; private set; }
    public int Saves { get; private set; }
    public int Commits { get; private set; }
    public CancellationToken RollbackToken { get; private set; }

    public SlotlyDbContext CreateContext() => new ScriptedContext(
        new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(new ScriptedConnection(this)).Options, this);

    private void ThrowAt(Stage stage)
    {
        if (FailureStage != stage)
            return;
        BeforeFailure?.Invoke();
        throw Failure ?? new InvalidOperationException("Для сценария не задано исключение.");
    }

    private DbDataReader Read(string sql)
    {
        ThrowAt(Stage.Read);
        if (sql.Contains("FROM \"MasterServices\""))
        {
            var result = new DataTable();
            result.Columns.Add("exists", typeof(bool));
            result.Rows.Add(true);
            return result.CreateDataReader();
        }

        (Type Type, object? Row) source = sql switch
        {
            var text when text.Contains("FROM \"Masters\"") => (typeof(Master), MasterExists ? new Master { Id = 1 } : null),
            var text when text.Contains("FROM \"Services\"") => (typeof(Service), new Service { Id = 1, DurationMinutes = 60 }),
            var text when text.Contains("FROM \"SalonScheduleExceptions\"") => (typeof(SalonScheduleException), null),
            var text when text.Contains("FROM \"SalonWorkSchedules\"") => (typeof(SalonWorkSchedule), new SalonWorkSchedule
            {
                Id = 1, DayOfWeek = DayOfWeek.Friday, IsWorkingDay = true, StartTime = new(10, 0), EndTime = new(20, 0)
            }),
            var text when text.Contains("FROM \"WorkSchedules\"") => (typeof(WorkSchedule), new WorkSchedule
            {
                Id = 1, MasterId = 1, DayOfWeek = DayOfWeek.Friday, IsWorkingDay = true,
                StartTime = new(10, 0), EndTime = new(20, 0), EndDayOffset = 0
            }),
            var text when text.Contains("FROM \"ScheduleExceptions\"") => (typeof(ScheduleException), null),
            var text when text.Contains("FROM \"Bookings\"") => (typeof(Booking), null),
            _ => throw new InvalidOperationException("Неожиданный SQL в тестовом стенде.")
        };

        // Порядок SELECT определяет EF; имена свойств берём из проекции, чтобы стенд не зависел от порядка колонок модели.
        var columns = Regex.Matches(sql[..sql.IndexOf("FROM", StringComparison.Ordinal)], "\\w+\\.\"([^\"]+)\"")
            .Select(match => source.Type.GetProperty(match.Groups[1].Value)!).ToArray();
        var table = new DataTable();
        foreach (var column in columns)
        {
            var type = Nullable.GetUnderlyingType(column.PropertyType) ?? column.PropertyType;
            table.Columns.Add(column.Name, type.IsEnum ? Enum.GetUnderlyingType(type) : type);
        }
        if (source.Row is not null)
            table.Rows.Add(columns.Select(column => column.GetValue(source.Row) is { } value
                ? value is Enum ? Convert.ToInt32(value) : value
                : DBNull.Value).ToArray());
        return table.CreateDataReader();
    }

    private sealed class ScriptedContext(DbContextOptions<SlotlyDbContext> options, ScriptedBookingDatabase script)
        : SlotlyDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            script.Saves++;
            script.ThrowAt(Stage.Save);
            // Моделируем успешный SaveChanges: на ошибке COMMIT сущность уже Unchanged, но в БД запись не сохранена.
            var booking = ChangeTracker.Entries<Booking>().Single();
            booking.Property(entity => entity.Id).CurrentValue = 42;
            booking.Property(entity => entity.Id).IsTemporary = false;
            booking.State = EntityState.Unchanged;
            return Task.FromResult(1);
        }
    }

    private sealed class ScriptedConnection(ScriptedBookingDatabase script) : DbConnection
    {
        private ConnectionState state;
        [AllowNull] public override string ConnectionString { get; set; } = "Host=unused;Database=unused";
        public override string Database => "unused";
        public override string DataSource => "scripted";
        public override string ServerVersion => "18.0";
        public override ConnectionState State => state;
        public override void Open() => state = ConnectionState.Open;
        public override void Close() => state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            script.ThrowAt(Stage.Begin);
            script.TransactionCreated = true;
            return new ScriptedTransaction(this, script);
        }
        protected override DbCommand CreateDbCommand() => new ScriptedCommand(this, script);
    }

    private sealed class ScriptedTransaction(DbConnection connection, ScriptedBookingDatabase script) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => IsolationLevel.RepeatableRead;
        public override void Commit()
        {
            script.Commits++;
            if (script.FailureStage == Stage.Commit && script.CompleteOnCommitFailure)
                script.TransactionCompleted = true;
            script.ThrowAt(Stage.Commit);
            script.TransactionCompleted = true;
        }
        public override void Rollback()
        {
            if (script.TransactionCompleted)
                throw new InvalidOperationException("Транзакция уже завершена.");
            script.Rollbacks++;
            if (script.RollbackFailure is { } error)
                throw error;
            script.TransactionCompleted = true;
        }
        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            script.RollbackToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            Rollback();
            return Task.CompletedTask;
        }
        public override async ValueTask DisposeAsync()
        {
            script.TransactionDisposed = true;
            // Npgsql откатывает незавершённую транзакцию при DisposeAsync; после отклонённого COMMIT уже нечего откатывать.
            if (!script.TransactionCompleted)
                await RollbackAsync(CancellationToken.None);
        }
    }

    private sealed class ScriptedCommand(DbConnection connection, ScriptedBookingDatabase script) : DbCommand
    {
        private readonly NpgsqlCommand parameterHolder = new();
        [AllowNull] public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => parameterHolder.Parameters;
        protected override DbParameter CreateDbParameter() => new NpgsqlParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => script.Read(CommandText);
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }
        public override void Cancel() { }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                parameterHolder.Dispose();
            base.Dispose(disposing);
        }
    }
}
