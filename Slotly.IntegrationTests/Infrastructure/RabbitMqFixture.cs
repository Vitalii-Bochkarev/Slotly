using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Slotly.Infrastructure.Messaging;
using Testcontainers.RabbitMq;

namespace Slotly.IntegrationTests.Infrastructure;

/// <summary>Только собственный временный брокер со случайным портом и паролем; рабочая очередь не используется.</summary>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    private RabbitMqContainer? container;
    private readonly string password = Guid.NewGuid().ToString("N");
    /// <summary>Контейнерные тесты включаются явно; отсутствие Docker при включении считается ошибкой.</summary>
    public static bool Enabled => Environment.GetEnvironmentVariable("SLOTLY_RUN_RABBITMQ_TESTS") == "1";
    /// <summary>Реквизиты относятся только к изолированному контейнеру и никогда не выводятся.</summary>
    public RabbitMqOptions Options => new()
    {
        Enabled = true, HostName = container!.Hostname, Port = container.GetMappedPublicPort(5672),
        VirtualHost = "slotly", UserName = "slotly_tests", Password = password, PublishTimeoutSeconds = 3
    };
    /// <summary>Создаёт новый контейнер; постоянный consumer не запускается.</summary>
    public async Task InitializeAsync()
    {
        if (!Enabled) return;
        container = new RabbitMqBuilder("rabbitmq:4.4.1-management")
            .WithUsername("slotly_tests").WithPassword(password)
            .WithEnvironment("RABBITMQ_DEFAULT_VHOST", "slotly").WithCleanUp(true).Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await container.StartAsync(timeout.Token);
    }
    /// <summary>Независимое соединение наблюдателя; не использует конфигурацию приложения.</summary>
    public Task<IConnection> ConnectAsync()
    {
        var o = Options;
        return new ConnectionFactory { HostName = o.HostName, Port = o.Port, VirtualHost = o.VirtualHost,
            UserName = o.UserName, Password = o.Password, AutomaticRecoveryEnabled = false }.CreateConnectionAsync();
    }
    /// <summary>Создаёт издателя с настоящим клиентом и изолированными options.</summary>
    public RabbitMqBookingEventPublisher Publisher() => new(Microsoft.Extensions.Options.Options.Create(Options),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<RabbitMqBookingEventPublisher>.Instance);
    /// <summary>Останавливает приложение брокера внутри своего контейнера, сохраняя Docker port mapping.</summary>
    public async Task StopAsync()
    {
        var result = await container!.ExecAsync(["rabbitmqctl", "stop_app"]);
        if (result.ExitCode != 0) throw new InvalidOperationException("Не удалось остановить тестовый брокер.");
    }
    /// <summary>Возвращает приложение брокера и его durable данные, не меняя адрес для живого издателя.</summary>
    public async Task StartAsync()
    {
        var result = await container!.ExecAsync(["rabbitmqctl", "start_app"]);
        if (result.ExitCode != 0) throw new InvalidOperationException("Не удалось запустить тестовый брокер.");
    }
    /// <summary>Удаляет только тестовый контейнер и его временные ресурсы.</summary>
    public async Task DisposeAsync() { if (container is not null) await container.DisposeAsync(); }
}

/// <summary>Явно отделяет отключённые инфраструктурные тесты от выполненных.</summary>
public sealed class RabbitMqFactAttribute : FactAttribute
{
    /// <summary>Тест требует Docker и отдельного opt-in.</summary>
    public RabbitMqFactAttribute()
    {
        if (!RabbitMqFixture.Enabled) Skip = "Требуются Docker Engine и SLOTLY_RUN_RABBITMQ_TESTS=1; рабочий брокер не используется.";
        Timeout = 120_000;
    }
}

/// <summary>Тесты одного брокера последовательны; конкуренция публикаций проверяется внутри теста.</summary>
[CollectionDefinition("RabbitMQ", DisableParallelization = true)]
public sealed class RabbitMqCollection : ICollectionFixture<RabbitMqFixture> { }
