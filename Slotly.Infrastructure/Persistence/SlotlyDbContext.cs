using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Persistence;

public class SlotlyDbContext(DbContextOptions<SlotlyDbContext> options) : DbContext(options)
{
    public DbSet<Master> Masters => Set<Master>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<MasterService> MasterServices => Set<MasterService>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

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
