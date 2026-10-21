using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Persistence;

public class SlotlyDbContext(DbContextOptions<SlotlyDbContext> options) : DbContext(options)
{
    public DbSet<Master> Masters => Set<Master>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<MasterService> MasterServices => Set<MasterService>();
    public DbSet<WorkSchedule> WorkSchedules => Set<WorkSchedule>();
    public DbSet<ScheduleException> ScheduleExceptions => Set<ScheduleException>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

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
                .HasForeignKey(masterService => masterService.ServiceId);
        });

        modelBuilder.Entity<Service>()
            .Property(service => service.Price)
            .HasPrecision(12, 2);
    }
}
