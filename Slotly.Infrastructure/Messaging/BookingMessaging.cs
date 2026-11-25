using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client.Exceptions;
using Slotly.Contracts;

namespace Slotly.Infrastructure.Messaging;

/// <summary>Регистрация прямой публикации. Отключённый режим не создаёт RabbitMQ-соединений.</summary>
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
        services.AddSingleton<BookingEventDispatcher>();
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

/// <summary>Изолирует сбои доставки после commit от успешного HTTP-результата бизнес-операции.</summary>
public sealed class BookingEventDispatcher(IBookingEventPublisher publisher, IOptions<RabbitMqOptions> options,
    IHostApplicationLifetime lifetime, ILogger<BookingEventDispatcher> logger)
{
    /// <summary>Ожидает ограниченную попытку независимо от RequestAborted; остановка приложения отменяет её.</summary>
    public async Task PublishAfterCommitAsync(BookingEvent message)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.Value.PublishTimeoutSeconds));
        try
        {
            await publisher.PublishAsync(message, deadline.Token);
        }
        catch (Exception error)
        {
            // Только граница публикации: сохранённая Booking уже не может откатываться.
            // Не передаём exception в ILogger: чужой текст может содержать URI или реквизиты.
            var reason = error switch
            {
                PublishException { IsReturn: true } => "unroutable",
                PublishException => "broker-nack",
                OperationCanceledException => lifetime.ApplicationStopping.IsCancellationRequested ? "application-stopping" : "timeout-unknown-outcome",
                OperationInterruptedException { ShutdownReason.ReplyCode: 406 } => "topology-conflict",
                OperationInterruptedException => "amqp-channel-interrupted",
                BrokerUnreachableException => "broker-unreachable",
                _ => "publication-failed"
            };
            logger.LogWarning("Booking event publication failed: EventId={EventId} BookingId={BookingId} EventType={EventType} Reason={Reason}",
                message.EventId, message.BookingId, message.EventType, reason);
        }
    }
}
