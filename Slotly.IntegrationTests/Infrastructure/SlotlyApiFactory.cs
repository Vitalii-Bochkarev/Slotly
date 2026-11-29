using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Slotly.Domain.Entities;
using Slotly.Api.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Slotly.Infrastructure.Persistence;

namespace Slotly.IntegrationTests.Infrastructure;

/// <summary>Настоящий API с тестовым соединением и фиксированными часами; бизнес-сервисы не подменяются.</summary>
public sealed class SlotlyApiFactory(string connectionString, IInterceptor? interceptor = null, IReadOnlyDictionary<string, string?>? settings = null, Slotly.Infrastructure.Messaging.IBookingEventPublisher? eventPublisher = null) : WebApplicationFactory<Program>
{
    // Каждый host получает отдельный случайный ключ, не читаемый из User Secrets разработчика.
    public string SigningKeyBase64 { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    public TimeProvider Clock { get; } = new TestClock();

    /// <summary>Сохраняет middleware и Swagger приложения, заменяя исключительно инфраструктурные настройки теста.</summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Testing не загружает User Secrets автоматически. Даже наличие/отсутствие локального хранилища
        // не должно влиять на воспроизводимость тестов или подставлять реальные настройки разработчика.
        builder.UseEnvironment("Testing");
        builder.UseSetting("Jwt:SigningKeyBase64", SigningKeyBase64);
        builder.UseSetting("Jwt:Issuer", "Slotly.IntegrationTests");
        builder.UseSetting("Jwt:Audience", "Slotly.IntegrationTests.Api");
        builder.UseSetting("Jwt:LifetimeMinutes", "30");
        builder.UseSetting("AdministratorBootstrap:Enabled", "false");
        builder.UseSetting("RabbitMq:Enabled", "false");
        builder.UseSetting("Telegram:Enabled", "false");
        if (settings is not null)
            foreach (var setting in settings) builder.UseSetting(setting.Key, setting.Value);
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.ConfigureTestServices(services =>
        {
            // В EF 10 недостаточно удалить только DbContextOptions: прежние callbacks конфигурации
            // иначе могут повторно применить строку соединения приложения. Fallback к локальной БД запрещён.
            services.RemoveAll<SlotlyDbContext>();
            services.RemoveAll<DbContextOptions<SlotlyDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SlotlyDbContext>>();
            services.AddDbContext<SlotlyDbContext>(options =>
            {
                options.UseNpgsql(connectionString);
                if (interceptor is not null)
                    options.AddInterceptors(interceptor);
            });
            if (eventPublisher is not null)
            {
                services.RemoveAll<Slotly.Infrastructure.Messaging.IBookingEventPublisher>();
                services.AddSingleton(eventPublisher);
            }
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(Clock);
            services.RemoveAll<TimeZoneInfo>();
            services.AddSingleton(TimeZoneInfo.Utc);
        });
    }

    /// <summary>HTTPS и запрет redirect позволяют проверять реальные 201/Location и 204 без маскировки перенаправлением.</summary>
    public HttpClient CreateApiClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
    });

    /// <summary>Готовит изолированного тестового администратора и получает настоящий JWT через login.</summary>
    public async Task<HttpClient> CreateAdministratorClientAsync()
    {
        var client = CreateApiClient();
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var login = "admin-" + Guid.NewGuid().ToString("N");
        using (var scope = Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<SlotlyDbContext>();
            var user = new User { Login = login, NormalizedLogin = login.ToUpperInvariant(), Role = UserRole.Administrator,
                CreatedAtUtc = Clock.GetUtcNow() };
            user.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, password);
            context.Users.Add(user);
            await context.SaveChangesAsync();
        }
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(login, password));
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.AccessToken);
        return client;
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
