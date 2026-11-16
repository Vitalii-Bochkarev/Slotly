using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Slotly.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Slotly.IntegrationTests.Infrastructure;

/// <summary>Один временный PostgreSQL 18 на коллекцию; ни строка локальной БД, ни её данные не используются.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? container;
    private int nextDay;
    public static bool Enabled => Environment.GetEnvironmentVariable("SLOTLY_RUN_POSTGRES_TESTS") == "1";
    public string ConnectionString => container?.GetConnectionString()
        ?? throw new InvalidOperationException("Тестовый контейнер не запущен. Установите SLOTLY_RUN_POSTGRES_TESTS=1 и запустите Docker Engine.");

    /// <summary>Запускает только новый контейнер и применяет миграции только к нему.</summary>
    public async Task InitializeAsync()
    {
        if (!Enabled)
            return;
        container = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("slotly_integration")
            .WithUsername("slotly_tests")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .WithCleanUp(true)
            .Build();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await container.StartAsync(timeout.Token);
            if (new NpgsqlConnectionStringBuilder(ConnectionString).Database != "slotly_integration")
                throw new InvalidOperationException("Миграции разрешены только в созданном тестовом контейнере.");
            await using var context = CreateContext();
            await context.Database.MigrateAsync(timeout.Token);
        }
        catch (Exception error)
        {
            await container.DisposeAsync();
            container = null;
            // При явном включении тестов недоступный Engine/образ — ошибка инфраструктуры, а не успешный skip.
            throw new InvalidOperationException("Не удалось подготовить временную PostgreSQL 18. Проверьте docker info и доступ к образам. Локальная БД не использовалась.", error);
        }
    }

    /// <summary>Раздаёт разные даты: тестам не нужны TRUNCATE, сброс схемы и зависимости от порядка запуска.</summary>
    public DateOnly NextDate() => new DateOnly(2030, 1, 7).AddDays(Interlocked.Increment(ref nextDay));
    public SlotlyDbContext CreateContext() => new(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(ConnectionString).Options);
    public SlotlyApiFactory CreateFactory(Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null) => new(ConnectionString, interceptor);

    /// <summary>Создаёт дополнительную пустую базу только внутри собственного временного контейнера.</summary>
    public async Task<string> CreateIsolatedDatabaseAsync()
    {
        var name = "auth_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();
        var isolated = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
        await using var context = new SlotlyDbContext(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(isolated).Options);
        await context.Database.MigrateAsync();
        return isolated;
    }

    /// <summary>Освобождает только созданный этой fixture контейнер, без Docker prune и чужих томов.</summary>
    public async Task DisposeAsync()
    {
        if (container is not null)
            await container.DisposeAsync();
    }
}

/// <summary>Явное включение отделяет отсутствующую инфраструктуру от падений бизнес-проверок.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (!PostgresFixture.Enabled)
            Skip = "PostgreSQL integration: требуется Docker Engine и SLOTLY_RUN_POSTGRES_TESTS=1; локальная БД не используется.";
        Timeout = 120_000;
    }
}

/// <summary>Сериализация тестов коллекции не запрещает управляемую конкуренцию внутри одного теста.</summary>
[CollectionDefinition("PostgreSQL", DisableParallelization = true)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture> { }
