using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Telegram;
using Slotly.Infrastructure.Messaging;

namespace Slotly.Infrastructure.Persistence;

public class SlotlyDbContext(DbContextOptions<SlotlyDbContext> options) : DbContext(options)
{
    public DbSet<Master> Masters => Set<Master>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<MasterService> MasterServices => Set<MasterService>();
    public DbSet<WorkSchedule> WorkSchedules => Set<WorkSchedule>();
    public DbSet<ScheduleException> ScheduleExceptions => Set<ScheduleException>();
    public DbSet<SalonWorkSchedule> SalonWorkSchedules => Set<SalonWorkSchedule>();
    public DbSet<SalonScheduleException> SalonScheduleExceptions => Set<SalonScheduleException>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Booking> Bookings => Set<Booking>();
    /// <summary>Долговечные исходящие события бронирования.</summary>
    public DbSet<BookingOutboxEvent> BookingOutboxEvents => Set<BookingOutboxEvent>();
    /// <summary>Успешно применённые входящие события.</summary>
    public DbSet<ProcessedBookingEvent> ProcessedBookingEvents => Set<ProcessedBookingEvent>();
    /// <summary>Одноразовые права привязки, представленные хешами.</summary>
    public DbSet<TelegramLinkToken> TelegramLinkTokens => Set<TelegramLinkToken>();
    /// <summary>Привязки приватного чата к записям.</summary>
    public DbSet<TelegramBookingLink> TelegramBookingLinks => Set<TelegramBookingLink>();
    /// <summary>Задания отправки и история обработки.</summary>
    public DbSet<BookingNotification> BookingNotifications => Set<BookingNotification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasPostgresExtension("btree_gist");
        modelBuilder.ApplyConfiguration(new BookingConfiguration());
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        TelegramModel.Configure(modelBuilder);
        modelBuilder.Entity<BookingOutboxEvent>(entity =>
        {
            entity.HasKey(x => x.EventId);
            entity.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.EventType).HasMaxLength(32);
            entity.HasIndex(x => new { x.NextAttemptAtUtc, x.LeaseUntilUtc }).HasFilter("\"PublishedAtUtc\" IS NULL");
        });
        modelBuilder.Entity<ProcessedBookingEvent>().HasKey(x => x.EventId);

        const string salonHoursConstraint = "(\"IsWorkingDay\" AND \"StartTime\" IS NOT NULL AND \"EndTime\" IS NOT NULL "
            + "AND \"StartTime\" < \"EndTime\" AND \"EndTime\" < TIME '24:00:00') "
            + "OR (NOT \"IsWorkingDay\" AND \"StartTime\" IS NULL AND \"EndTime\" IS NULL)";

        modelBuilder.Entity<SalonWorkSchedule>(entity =>
        {
            entity.HasKey(schedule => schedule.Id);
            entity.HasIndex(schedule => schedule.DayOfWeek).IsUnique();
            entity.Property(schedule => schedule.StartTime).HasColumnType("time without time zone");
            entity.Property(schedule => schedule.EndTime).HasColumnType("time without time zone");
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("CK_SalonWorkSchedules_DayOfWeek", "\"DayOfWeek\" BETWEEN 0 AND 6");
                table.HasCheckConstraint("CK_SalonWorkSchedules_WorkingHours", salonHoursConstraint);
            });

            entity.HasData(Enum.GetValues<DayOfWeek>().Select(day => new SalonWorkSchedule
            {
                Id = (int)day + 1,
                DayOfWeek = day,
                IsWorkingDay = true,
                StartTime = new TimeOnly(day is DayOfWeek.Saturday or DayOfWeek.Sunday ? 11 : 10, 0),
                EndTime = new TimeOnly(day is DayOfWeek.Saturday or DayOfWeek.Sunday ? 18 : 20, 0)
            }));
        });

        modelBuilder.Entity<SalonScheduleException>(entity =>
        {
            entity.HasKey(exception => exception.Id);
            entity.HasIndex(exception => exception.Date).IsUnique();
            entity.Property(exception => exception.Date).HasColumnType("date");
            entity.Property(exception => exception.StartTime).HasColumnType("time without time zone");
            entity.Property(exception => exception.EndTime).HasColumnType("time without time zone");
            entity.ToTable(table => table.HasCheckConstraint("CK_SalonScheduleExceptions_WorkingHours", salonHoursConstraint));
        });

        modelBuilder.Entity<WorkSchedule>(entity =>
        {
            entity.HasIndex(schedule => new { schedule.MasterId, schedule.DayOfWeek }).IsUnique();
            entity.HasOne(schedule => schedule.Master).WithMany(master => master.WorkSchedules)
                .HasForeignKey(schedule => schedule.MasterId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(schedule => schedule.StartTime).HasColumnType("time without time zone");
            entity.Property(schedule => schedule.EndTime).HasColumnType("time without time zone");
            entity.Property(schedule => schedule.BreakStartTime).HasColumnType("time without time zone");
            entity.Property(schedule => schedule.BreakEndTime).HasColumnType("time without time zone");
            entity.ToTable(table => table.HasCheckConstraint("CK_WorkSchedules_DayOfWeek", "\"DayOfWeek\" BETWEEN 0 AND 6"));
        });

        modelBuilder.Entity<ScheduleException>(entity =>
        {
            entity.HasIndex(exception => new { exception.MasterId, exception.Date }).IsUnique();
            entity.HasOne(exception => exception.Master).WithMany(master => master.ScheduleExceptions)
                .HasForeignKey(exception => exception.MasterId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(exception => exception.Date).HasColumnType("date");
            entity.Property(exception => exception.StartTime).HasColumnType("time without time zone");
            entity.Property(exception => exception.EndTime).HasColumnType("time without time zone");
            entity.Property(exception => exception.BreakStartTime).HasColumnType("time without time zone");
            entity.Property(exception => exception.BreakEndTime).HasColumnType("time without time zone");
        });

        modelBuilder.Entity<MasterService>(entity =>
        {
            entity.HasKey(masterService => new { masterService.MasterId, masterService.ServiceId });

            entity.HasOne(masterService => masterService.Master)
                .WithMany(master => master.MasterServices)
                .HasForeignKey(masterService => masterService.MasterId);

            entity.HasOne(masterService => masterService.Service)
                .WithMany(service => service.MasterServices)
                // Удаление услуги не должно снимать назначения каскадно, в том числе при конкурентном INSERT.
                .HasForeignKey(masterService => masterService.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Service>()
            .Property(service => service.Price)
            .HasPrecision(12, 2);
    }
}
