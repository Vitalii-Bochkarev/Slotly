using Microsoft.EntityFrameworkCore;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Worker.Telegram;

/// <summary>Регистрирует отдельные области БД и Telegram транспорт для фоновых сервисов.</summary>
internal static class TelegramRegistration
{
    /// <summary>Добавляет polling и планировщик. Отключённый режим не открывает соединения.</summary>
    internal static void AddTelegramWorker(this IServiceCollection services, IConfiguration configuration)
    {
        TelegramOptions.Register(services, configuration, worker: true);
        var connection = PostgresConnectionSettings.Sanitize(configuration.GetConnectionString("DefaultConnection"));
        var zoneValid = TimeZoneInfo.TryFindSystemTimeZoneById(configuration["Salon:TimeZoneId"] ?? "Asia/Barnaul", out var zone);
        services.AddOptions<TelegramOptions>()
            .Validate(o => !o.Enabled || connection is not null, "Некорректен ConnectionStrings:DefaultConnection для Telegram.")
            .Validate(o => !o.Enabled || zoneValid, "Некорректен Salon:TimeZoneId для Telegram.");
        services.AddOptions<Slotly.Worker.Configuration.WorkerRabbitMqOptions>()
            .Validate(o => !o.Enabled || connection is not null,
                "Некорректен ConnectionStrings:DefaultConnection для Inbox Worker.");
        services.AddDbContext<SlotlyDbContext>(options => options.UseNpgsql(connection));
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton(_ => zone ?? throw new InvalidOperationException("Некорректен Salon:TimeZoneId для Telegram."));
        services.AddScoped<TelegramBookingService>();
        services.AddScoped<Slotly.Infrastructure.Messaging.BookingInbox>();
        services.AddScoped<NotificationQueue>();
        services.AddScoped<TelegramCommands>();
        // Нет HttpClientFactory logging. Запрещаем редиректы и исключаем передачу трейс-заголовков.
        services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ActivityHeadersPropagator = null,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = Timeout.InfiniteTimeSpan });
        services.AddSingleton<ITelegramClient, TelegramClient>();
        services.AddHostedService<TelegramUpdateService>();
        services.AddHostedService<ReminderService>();
    }
}
