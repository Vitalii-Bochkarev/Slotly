using Slotly.Infrastructure.Messaging;
using Slotly.Worker.Consumers;
using Slotly.Worker.Handlers;

namespace Slotly.Worker.Configuration;

/// <summary>Параметры подписки, восстановления и остановки Worker.</summary>
internal sealed class WorkerRabbitMqOptions : RabbitMqOptions
{
    /// <summary>Максимум неподтверждённых доставок на подписку.</summary>
    public ushort PrefetchCount { get; set; } = 8;

    /// <summary>Срок подключения и объявления топологии в секундах.</summary>
    public int ConnectionTimeoutSeconds { get; set; } = 5;

    /// <summary>Пауза перед новым подключением в секундах.</summary>
    public int ReconnectDelaySeconds { get; set; } = 3;

    /// <summary>Срок завершения текущей обработки при остановке в секундах.</summary>
    public int DrainTimeoutSeconds { get; set; } = 10;

    /// <summary>Общий лимит попыток при временном сбое одной доставки.</summary>
    public int HandlerMaxAttempts { get; set; } = 3;

    /// <summary>Начальная задержка повтора обработчика в миллисекундах.</summary>
    public int HandlerRetryDelayMilliseconds { get; set; } = 1000;
}

/// <summary>Регистрирует типизированные настройки и единственную фоновую службу.</summary>
internal static class WorkerRegistration
{
    /// <summary>Проверяет настройки при старте и задаёт запас времени на завершение AMQP-сессии.</summary>
    public static IServiceCollection AddBookingConsumer(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WorkerRabbitMqOptions>().Bind(configuration.GetSection("RabbitMq"))
            .Validate(o => !o.Enabled || (Uri.CheckHostName(o.HostName) != UriHostNameType.Unknown
                && o.Port is > 0 and <= 65535 && !string.IsNullOrWhiteSpace(o.VirtualHost)
                && !string.IsNullOrWhiteSpace(o.UserName) && !string.IsNullOrWhiteSpace(o.Password)
                && o.PrefetchCount is >= 1 and <= 128 && o.ConnectionTimeoutSeconds is >= 1 and <= 30
                && o.ReconnectDelaySeconds is >= 1 and <= 30 && o.DrainTimeoutSeconds is >= 1 and <= 30
                && o.HandlerMaxAttempts is >= 1 and <= 6 && o.HandlerRetryDelayMilliseconds is >= 50 and <= 10000),
                "Некорректна секция RabbitMq. Проверьте адрес, реквизиты, PrefetchCount (1–128) и сроки (1–30 секунд).")
            .ValidateOnStart();
        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(40));
        services.AddSingleton<IBookingHandler, BookingCreatedHandler>();
        services.AddSingleton<IBookingHandler, BookingCancelledHandler>();
        services.AddSingleton<IBookingHandler, BookingCompletedHandler>();
        services.AddSingleton<DeliveryProcessor>();
        services.AddSingleton<BookingConsumer>();
        services.AddHostedService(sp => sp.GetRequiredService<BookingConsumer>());
        return services;
    }
}
