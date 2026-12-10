using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using Slotly.Infrastructure.Persistence;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Реальный HTTP pipeline и OpenAPI можно проверять и без Docker: эти endpoints не требуют БД.</summary>
[Trait("Category", "HttpWithoutDatabase")]
public sealed class HttpPipelineTests
{
    [Fact]
    public async Task TestingHost_DoesNotLoadUserSecretsAndUsesOnlyExplicitTestConnection()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        Assert.True(factory.Services.GetRequiredService<IHostEnvironment>().IsEnvironment("Testing"));
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        var root = Assert.IsAssignableFrom<IConfigurationRoot>(configuration);
        Assert.False(root.Providers.OfType<JsonConfigurationProvider>().Any(provider =>
            Path.GetFileName(provider.Source.Path) == "secrets.json"), "User Secrets не должны загружаться в тестовом host.");
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SlotlyDbContext>();
        const string testConnection = "Host=unused;Database=unused;Username=unused";
        // Assert.Equal строк мог бы напечатать локальный секрет при регрессии. Сравниваем только булев результат.
        Assert.True(string.Equals(testConnection, context.Database.GetConnectionString(), StringComparison.Ordinal),
            "DbContext обязан использовать переданную тестовую строку, без fallback к конфигурации разработчика.");
        Assert.True(string.Equals(testConnection, configuration.GetConnectionString("DefaultConnection"), StringComparison.Ordinal),
            "Конфигурация тестового host обязана использовать только явную тестовую строку; значения не выводятся.");
    }

    [Fact]
    public async Task OpenApi_BookingPostDocuments201InsteadOf200()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var post = json.RootElement.GetProperty("paths").GetProperty("/api/bookings").GetProperty("post");
        var codes = post.GetProperty("responses").EnumerateObject().Select(property => property.Name).Order().ToArray();
        Assert.Equal(new[] { "201", "400", "404", "409" }, codes);
        Assert.Contains("Создать", post.GetProperty("summary").GetString());
        Assert.Contains("конкурентный конфликт", post.GetProperty("description").GetString());
        Assert.True(post.GetProperty("responses").GetProperty("201").TryGetProperty("content", out _));
    }

    [Fact]
    public async Task OpenApi_ExpectedCodesMatchEachOperation()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = json.RootElement.GetProperty("paths");
        AssertCodes("/api/bookings/{id}", "get", "200", "400", "401", "403", "404");
        AssertCodes("/api/bookings/{id}/cancel", "patch", "200", "400", "401", "403", "404", "409");
        AssertCodes("/api/bookings", "get", "200", "400", "401", "403");
        AssertCodes("/api/availability", "get", "200", "400", "404", "409");
        AssertCodes("/api/masters", "post", "201", "400", "401", "403");
        AssertCodes("/api/services", "post", "201", "400", "401", "403");
        AssertCodes("/api/salon/schedule/{dayOfWeek}", "put", "204", "400", "401", "403", "409");

        void AssertCodes(string path, string method, params string[] expected) => Assert.Equal(expected,
            paths.GetProperty(path).GetProperty(method).GetProperty("responses").EnumerateObject().Select(item => item.Name).Order());
    }

    [Theory]
    [InlineData("/api/availability?masterId=0&serviceId=1&date=2030-01-07")]
    [InlineData("/api/availability?masterId=abc&serviceId=1&date=2030-01-07")]
    public async Task InvalidQueries_ReturnRussian400ThroughRealModelBinding(string path)
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains(json.RootElement.GetProperty("message").GetString()!, character => character is >= 'А' and <= 'я');
    }

    [Fact]
    public async Task UnknownBookingFields_AreRejectedByJsonFormatterBeforeService()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var response = await client.PostAsync("/api/bookings", new StringContent("""{"status":2}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnonymousServiceWrite_Returns401BeforeDatabase()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var response = await client.PostAsync("/api/services", new StringContent(
            """{"name":"Тестовая услуга","durationMinutes":60,"price":10000000000}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Все фактические операции Swagger согласованы с публичным и защищённым доступом.</summary>
    [Fact]
    public async Task OpenApi_SecurityMatchesEveryActualControllerOperation()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var publicOperations = new HashSet<(string, string)>
        {
            ("/api/salon/info", "get"), ("/api/auth/login", "post"), ("/api/masters", "get"), ("/api/masters/{id}", "get"),
            ("/api/masters/{masterId}/services", "get"), ("/api/services", "get"),
            ("/api/services/{id}", "get"), ("/api/availability", "get"), ("/api/bookings", "post")
        };
        Assert.Equal("http", json.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("type").GetString());
        foreach (var path in json.RootElement.GetProperty("paths").EnumerateObject())
        foreach (var operation in path.Value.EnumerateObject())
        {
            var isPublic = publicOperations.Contains((path.Name, operation.Name));
            var secured = operation.Value.TryGetProperty("security", out var security) && security.GetArrayLength() > 0;
            Assert.Equal(!isPublic, secured);
            if (!isPublic) Assert.True(operation.Value.GetProperty("responses").TryGetProperty("401", out _));
        }
    }

    /// <summary>Плохая конфигурация останавливает настоящий host до обращения к базе.</summary>
    [Theory]
    [InlineData("Jwt:SigningKeyBase64", "")]
    [InlineData("Jwt:SigningKeyBase64", "invalid-sensitive-placeholder")]
    [InlineData("Jwt:Issuer", "")]
    [InlineData("Jwt:Audience", "")]
    [InlineData("Jwt:LifetimeMinutes", "0")]
    public async Task InvalidJwtConfiguration_FailsAtHostStartupWithoutDatabase(string key, string value)
    {
        await using var factory = new SlotlyApiFactory("Host=unused;Database=unused;Username=unused", new ForbidDatabaseConnection(),
            new Dictionary<string, string?> { [key] = value });
        var error = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => factory.CreateApiClient());
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("invalid-sensitive-placeholder", error.Message);
    }

    /// <summary>Публичная информация доступна без JWT, не читает БД и использует внедрённые часы/зону.</summary>
    [Fact]
    public async Task SalonInfo_ReturnsOnlyPublicTimeMetadataWithoutAuthenticationOrDatabase()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var response = await client.GetAsync("/api/salon/info");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("UTC", json.RootElement.GetProperty("timeZoneId").GetString());
        Assert.Equal("2030-01-01", json.RootElement.GetProperty("today").GetString());
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
    }

    /// <summary>Ошибка сохраняет безопасный контракт и оставляет только диагностический тип и TraceId.</summary>
    [Fact]
    public async Task InternalFailureDoesNotLeakExceptionTextToResponseOrLogs()
    {
        await using var factory = Factory();
        using var logs = new FailureLogs();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider, FailingClock>();
            services.AddLogging(logging => logging.AddProvider(logs));
        }));
        using var client = configured.CreateClient();
        using var response = await client.GetAsync("/api/salon/info");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Внутренняя ошибка сервера.", body.RootElement.GetProperty("message").GetString());
        var entry = Assert.Single(logs.Entries, x => x.StartsWith("Unhandled API failure.", StringComparison.Ordinal));
        Assert.Contains("ExceptionType=InvalidOperationException", entry);
        Assert.Contains("TraceId=", entry);
        Assert.DoesNotContain(logs.Entries, x => x.Contains(FailingClock.Marker, StringComparison.Ordinal));
    }

    /// <summary>Неподдерживаемый прямой cross-origin запрос не получает разрешение CORS.</summary>
    [Fact]
    public async Task CrossOriginPreflightDoesNotAllowAuthorizationHeader()
    {
        await using var factory = Factory();
        using var client = factory.CreateApiClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/bookings");
        request.Headers.Add("Origin", "https://untrusted.example");
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        using var response = await client.SendAsync(request);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    /// <summary>Включённые подсистемы валидируются до доступа к БД.</summary>
    [Fact]
    public async Task InvalidTelegramConfigurationRejectsApiStartup()
    {
        await using var factory = new SlotlyApiFactory(
            "Host=unused;Database=unused", new ForbidDatabaseConnection(),
            new Dictionary<string, string?> { ["Telegram:Enabled"] = "true", ["Telegram:BotUsername"] = "invalid marker" });
        var error = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => factory.CreateApiClient());
        Assert.Contains("Telegram", error.Message);
        Assert.DoesNotContain("invalid marker", error.ToString());
    }

    private sealed class FailingClock : TimeProvider
    {
        public const string Marker = "synthetic-sensitive-exception-marker";
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException(Marker);
    }

    private sealed class FailureLogs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue(formatter(state, exception) + exception);
    }

    private static SlotlyApiFactory Factory() => new("Host=unused;Database=unused;Username=unused", new ForbidDatabaseConnection());

    private sealed class ForbidDatabaseConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("HTTP/OpenAPI-проверка не должна открывать соединение с базой.");
    }
}
