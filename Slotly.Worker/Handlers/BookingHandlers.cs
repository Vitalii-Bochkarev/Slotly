using Slotly.Contracts;

namespace Slotly.Worker.Handlers;

/// <summary>Обрабатывает проверенный контракт независимо от AMQP.</summary>
internal interface IBookingHandler
{
    /// <summary>Имя поддерживаемого события.</summary>
    string EventType { get; }

    /// <summary>Выполняет прикладное действие до подтверждения доставки.</summary>
    Task HandleAsync(BookingEvent message, CancellationToken cancellationToken);
}

/// <summary>Общий формат журнала успешно обработанных событий.</summary>
internal abstract class LoggingBookingHandler(ILogger logger) : IBookingHandler
{
    /// <inheritdoc />
    public abstract string EventType { get; }

    /// <inheritdoc />
    public Task HandleAsync(BookingEvent message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation(
            "Booking event processed: EventId={EventId} EventType={EventType} BookingId={BookingId} MasterId={MasterId} ServiceId={ServiceId} Result={Result}",
            message.EventId, message.EventType, message.BookingId, message.MasterId, message.ServiceId, "processed");
        return Task.CompletedTask;
    }
}

/// <summary>Обрабатывает факт создания записи.</summary>
internal sealed class BookingCreatedHandler(ILogger<BookingCreatedHandler> logger) : LoggingBookingHandler(logger)
{
    /// <inheritdoc />
    public override string EventType => "booking.created";
}

/// <summary>Обрабатывает факт отмены записи.</summary>
internal sealed class BookingCancelledHandler(ILogger<BookingCancelledHandler> logger) : LoggingBookingHandler(logger)
{
    /// <inheritdoc />
    public override string EventType => "booking.cancelled";
}

/// <summary>Обрабатывает факт завершения записи.</summary>
internal sealed class BookingCompletedHandler(ILogger<BookingCompletedHandler> logger) : LoggingBookingHandler(logger)
{
    /// <inheritdoc />
    public override string EventType => "booking.completed";
}
