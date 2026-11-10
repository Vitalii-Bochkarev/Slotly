using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Persistence;

/// <summary>Хранение истории записей и ограничения данных. Exclusion constraint добавляется SQL в AddBookings.</summary>
public sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    /// <summary>Настраивает локальные часы отдельно от UTC-времени создания.</summary>
    public void Configure(EntityTypeBuilder<Booking> entity)
    {
        entity.HasKey(booking => booking.Id);
        entity.Property(booking => booking.ClientName).HasMaxLength(100).IsRequired();
        entity.Property(booking => booking.ClientPhone).HasMaxLength(32).IsRequired();
        entity.Property(booking => booking.Date).HasColumnType("date");
        entity.Property(booking => booking.StartTime).HasColumnType("time without time zone");
        entity.Property(booking => booking.EndTime).HasColumnType("time without time zone");
        entity.Property(booking => booking.CreatedAtUtc).HasColumnType("timestamp with time zone");
        entity.Property(booking => booking.Status).HasConversion<int>();
        entity.HasOne(booking => booking.Master).WithMany().HasForeignKey(booking => booking.MasterId)
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(booking => booking.Service).WithMany().HasForeignKey(booking => booking.ServiceId)
            .OnDelete(DeleteBehavior.Restrict);

        // Составной индекс обслуживает доступность мастера; второй — общий список по дате/статусу.
        entity.HasIndex(booking => new { booking.MasterId, booking.Date, booking.Status });
        entity.HasIndex(booking => new { booking.Date, booking.Status });
        entity.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Bookings_Hours", "\"StartTime\" < \"EndTime\" AND \"EndTime\" < TIME '24:00:00'");
            table.HasCheckConstraint("CK_Bookings_StartGrid",
                "EXTRACT(MINUTE FROM \"StartTime\") IN (0, 30) AND EXTRACT(SECOND FROM \"StartTime\") = 0");
            table.HasCheckConstraint("CK_Bookings_Status", "\"Status\" IN (0, 1, 2)");
            table.HasCheckConstraint("CK_Bookings_Client", "length(trim(\"ClientName\")) >= 2 AND length(trim(\"ClientPhone\")) >= 7");
            table.HasCheckConstraint("CK_Bookings_Date", "\"Date\" > DATE '0001-01-01' AND \"Date\" < DATE '9999-12-31'");
        });
    }
}
