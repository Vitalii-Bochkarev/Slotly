using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Telegram;

/// <summary>Одноразовое право подключить уведомления к записи. Исходный токен не сохраняется.</summary>
public sealed class TelegramLinkToken
{
    public int BookingId { get; set; }
    public Booking Booking { get; set; } = null!;
    public string TokenHash { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? UsedAtUtc { get; set; }
}

/// <summary>Подписка личного чата на уведомления по одной записи.</summary>
public sealed class TelegramBookingLink
{
    public int BookingId { get; set; }
    public Booking Booking { get; set; } = null!;
    public long TelegramChatId { get; set; }
    public DateTimeOffset LinkedAtUtc { get; set; }
    public DateTimeOffset? DisabledAtUtc { get; set; }
}

/// <summary>Клиентские уведомления, предусмотренные на этапе 12.</summary>
public enum NotificationKind { Confirmation, Cancellation, Reminder }

/// <summary>Состояние долговечного задания доставки.</summary>
public enum NotificationStatus { Pending, Sent, Cancelled, Failed }

/// <summary>Одно логическое уведомление с ограниченной по времени арендой для отправителя.</summary>
public sealed class BookingNotification
{
    public int BookingId { get; set; }
    public Booking Booking { get; set; } = null!;
    public NotificationKind Kind { get; set; }
    public NotificationStatus Status { get; set; }
    public DateTimeOffset ScheduledAtUtc { get; set; }
    public DateTimeOffset? SentAtUtc { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public int Attempts { get; set; }
}
