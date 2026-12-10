using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client.Exceptions;
using Slotly.Contracts;

namespace Slotly.Infrastructure.Messaging;

/// <summary>Регистрация публикации Outbox. Отключённый режим сохраняет очередь задач без сетевой отправки.</summary>
public static class BookingMessaging
{
    /// <summary>Проверяет включённую конфигурацию при старте, но не требует доступного брокера.</summary>
    public static IServiceCollection AddBookingMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RabbitMqOptions>().Bind(configuration.GetSection("RabbitMq"))
            .Validate(o => o.PublishTimeoutSeconds is >= 1 and <= 30 && (!o.Enabled || Uri.CheckHostName(o.HostName) != UriHostNameType.Unknown && o.Port is > 0 and <= 65535
                && !string.IsNullOrWhiteSpace(o.VirtualHost) && !string.IsNullOrWhiteSpace(o.UserName)
                && !string.IsNullOrWhiteSpace(o.Password)),
                "RabbitMq: нужны HostName, Port (1–65535), VirtualHost, UserName, Password и PublishTimeoutSeconds (1–30).")
            .ValidateOnStart();
        services.AddSingleton<IBookingEventPublisher>(sp => sp.GetRequiredService<IOptions<RabbitMqOptions>>().Value.Enabled
            ? ActivatorUtilities.CreateInstance<RabbitMqBookingEventPublisher>(sp)
            : new NoOpBookingEventPublisher(sp.GetRequiredService<ILogger<NoOpBookingEventPublisher>>()));
        services.AddScoped<BookingOutbox>();
        services.AddHostedService<BookingOutboxPublisher>();
        return services;
    }
}

/// <summary>Явно отключённая доставка; единственная диагностическая запись создаётся при разрешении singleton.</summary>
public sealed class NoOpBookingEventPublisher : IBookingEventPublisher
{
    /// <summary>Сообщает об отключённом режиме без реквизитов подключения.</summary>
    public NoOpBookingEventPublisher(ILogger<NoOpBookingEventPublisher> logger) =>
        logger.LogInformation("RabbitMQ publication disabled (RabbitMq:Enabled=false).");
    /// <inheritdoc />
    public Task PublishAsync(BookingEvent message, CancellationToken cancellationToken) => Task.CompletedTask;
}
