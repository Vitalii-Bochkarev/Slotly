using Microsoft.EntityFrameworkCore;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Infrastructure.Persistence;

/// <summary>Ограничения привязок, токенов и логических уведомлений.</summary>
internal static class TelegramModel
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<TelegramLinkToken>(e =>
        {
            e.HasKey(x => x.BookingId);
            e.HasOne(x => x.Booking).WithOne().HasForeignKey<TelegramLinkToken>(x => x.BookingId);
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
        });
        model.Entity<TelegramBookingLink>(e =>
        {
            e.HasKey(x => x.BookingId);
            e.HasOne(x => x.Booking).WithOne().HasForeignKey<TelegramBookingLink>(x => x.BookingId);
            e.HasIndex(x => x.TelegramChatId);
        });
        model.Entity<BookingNotification>(e =>
        {
            e.HasKey(x => new { x.BookingId, x.Kind });
            e.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.BookingId);
            e.HasIndex(x => new { x.Status, x.ScheduledAtUtc, x.LeaseUntilUtc });
        });
    }
}
