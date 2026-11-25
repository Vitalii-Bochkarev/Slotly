using System.Text.Json.Serialization;

namespace Slotly.Contracts;

/// <summary>Минимальный факт изменения записи без контактов клиента и зависимостей от API/EF.</summary>
public abstract record BookingEvent(
    [property: JsonPropertyName("eventId")] Guid EventId,
    [property: JsonPropertyName("occurredAtUtc")] DateTimeOffset OccurredAtUtc,
    [property: JsonPropertyName("bookingId")] int BookingId,
    [property: JsonPropertyName("masterId")] int MasterId,
    [property: JsonPropertyName("serviceId")] int ServiceId)
{
    /// <summary>Стабильное имя события; одновременно routing key сообщения AMQP.</summary>
    [JsonPropertyName("eventType")]
    public abstract string EventType { get; }

    /// <summary>Версия JSON-контракта, независимая от версии приложения.</summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion => 1;
}

/// <summary>Новая запись успешно зафиксирована в PostgreSQL.</summary>
public sealed record BookingCreated(Guid EventId, DateTimeOffset OccurredAtUtc, int BookingId, int MasterId, int ServiceId)
    : BookingEvent(EventId, OccurredAtUtc, BookingId, MasterId, ServiceId)
{
    /// <inheritdoc />
    [JsonPropertyName("eventType")]
    public override string EventType => "booking.created";
}

/// <summary>Подтверждённая запись действительно перешла в Cancelled.</summary>
public sealed record BookingCancelled(Guid EventId, DateTimeOffset OccurredAtUtc, int BookingId, int MasterId, int ServiceId)
    : BookingEvent(EventId, OccurredAtUtc, BookingId, MasterId, ServiceId)
{
    /// <inheritdoc />
    [JsonPropertyName("eventType")]
    public override string EventType => "booking.cancelled";
}

/// <summary>Подтверждённая запись действительно перешла в Completed.</summary>
public sealed record BookingCompleted(Guid EventId, DateTimeOffset OccurredAtUtc, int BookingId, int MasterId, int ServiceId)
    : BookingEvent(EventId, OccurredAtUtc, BookingId, MasterId, ServiceId)
{
    /// <inheritdoc />
    [JsonPropertyName("eventType")]
    public override string EventType => "booking.completed";
}
