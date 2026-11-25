using Slotly.Contracts;

namespace Slotly.Infrastructure.Messaging;

/// <summary>Граница отправки факта изменения записи. Успех означает confirm брокера, а не обработку потребителем.</summary>
public interface IBookingEventPublisher
{
    /// <summary>Отправляет одно событие либо сообщает об отказе/неопределённом результате исключением.</summary>
    Task PublishAsync(BookingEvent message, CancellationToken cancellationToken);
}
