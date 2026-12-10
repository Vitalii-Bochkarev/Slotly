using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Telegram;
using Slotly.Worker.Configuration;
using Slotly.Worker.Telegram;

namespace Slotly.Tests.Security;

/// <summary>Проверяет границы диагностики PostgreSQL и валидацию Worker без сетевых подключений.</summary>
public sealed class StartupSecurityTests
{
    /// <summary>Настройки среды не могут включить параметры и подробности ошибки в журнал драйвера.</summary>
    [Fact]
    public void DatabaseDiagnosticsRemainRedacted()
    {
        var settings = new NpgsqlConnectionStringBuilder(PostgresConnectionSettings.Require(
            "Host=unused;Database=unused;Include Error Detail=true;Log Parameters=true"));
        Assert.Equal("unused", settings.Database);
        Assert.False(settings.IncludeErrorDetail);
        Assert.False(settings.LogParameters);
    }

    /// <summary>Не раскрывает ошибочный фрагмент строки конфигурации.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Host=unused")]
    [InlineData("Host=unused;Database=unused;Port=synthetic-sensitive-marker")]
    public void InvalidConnectionDoesNotLeakInput(string connection)
    {
        var error = Assert.Throws<InvalidOperationException>(() => PostgresConnectionSettings.Require(connection));
        Assert.Contains("ConnectionStrings:DefaultConnection", error.Message);
        Assert.DoesNotContain("synthetic-sensitive-marker", error.ToString());
    }

    /// <summary>Telegram и Inbox требуют валидную БД при включении соответствующей службы.</summary>
    [Theory]
    [InlineData(true, false, "ConnectionStrings:DefaultConnection")]
    [InlineData(false, true, "ConnectionStrings:DefaultConnection")]
    public void WorkerFailsStartupValidationBeforeOpeningConnections(bool telegram, bool rabbit, string expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=unused;Database=unused;Port=synthetic-sensitive-marker",
            ["Telegram:Enabled"] = telegram.ToString(),
            ["Telegram:BotUsername"] = "slotly_test_bot",
            ["Telegram:BotToken"] = "1:" + new string('x', 32),
            ["RabbitMq:Enabled"] = rabbit.ToString(),
            ["RabbitMq:UserName"] = "test-user",
            ["RabbitMq:Password"] = "test-only"
        }).Build();
        var services = new ServiceCollection().AddBookingConsumer(configuration);
        services.AddTelegramWorker(configuration);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() =>
        {
            if (telegram) _ = provider.GetRequiredService<IOptions<TelegramOptions>>().Value;
            else _ = provider.GetRequiredService<IOptions<WorkerRabbitMqOptions>>().Value;
        });
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("synthetic-sensitive-marker", error.ToString());
    }

    /// <summary>Часовой пояс проверяется до старта Telegram, чтобы задачи не зависали после запуска.</summary>
    [Fact]
    public void TelegramValidatesSalonTimeZoneAtStartup()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=unused;Database=unused",
            ["Salon:TimeZoneId"] = "Bad/TestZone",
            ["Telegram:Enabled"] = "true",
            ["Telegram:BotUsername"] = "slotly_test_bot",
            ["Telegram:BotToken"] = "1:" + new string('x', 32)
        }).Build();
        var services = new ServiceCollection();
        services.AddTelegramWorker(configuration);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<TelegramOptions>>().Value);
        Assert.Contains("Salon:TimeZoneId", error.Message);
    }
}
