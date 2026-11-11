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
public sealed class SlotlyApiFactory(string connectionString, IInterceptor? interceptor = null) : WebApplicationFactory<Program>
{
    /// <summary>Сохраняет middleware и Swagger приложения, заменяя исключительно инфраструктурные настройки теста.</summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Testing не загружает User Secrets автоматически. Даже наличие/отсутствие локального хранилища
        // не должно влиять на воспроизводимость тестов или подставлять реальные настройки разработчика.
        builder.UseEnvironment("Testing");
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
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new TestClock());
            services.RemoveAll<TimeZoneInfo>();
            services.AddSingleton(TimeZoneInfo.Utc);
        });
    }

    /// <summary>HTTPS и запрет redirect позволяют проверять реальные 201/Location и 204 без маскировки перенаправлением.</summary>
    public HttpClient CreateApiClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
    });

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
