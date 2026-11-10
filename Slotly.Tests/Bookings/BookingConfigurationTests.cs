using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Bookings;

/// <summary>Проверяет модель и фактически сгенерированный SQL Up/Down без подключения к серверу.</summary>
public class BookingConfigurationTests
{
    [Fact]
    public void Model_Booking_HasRestrictForeignKeysAndCorrectTimeTypes()
    {
        using var context = Context();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Booking))!;

        Assert.All(entity.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
        Assert.Equal(2, entity.GetForeignKeys().Count());
        Assert.Equal("date", entity.FindProperty(nameof(Booking.Date))!.GetColumnType());
        Assert.Equal("time without time zone", entity.FindProperty(nameof(Booking.StartTime))!.GetColumnType());
        Assert.Equal("timestamp with time zone", entity.FindProperty(nameof(Booking.CreatedAtUtc))!.GetColumnType());
        Assert.Equal(100, entity.FindProperty(nameof(Booking.ClientName))!.GetMaxLength());
        Assert.Equal(32, entity.FindProperty(nameof(Booking.ClientPhone))!.GetMaxLength());
        Assert.Equal(5, entity.GetCheckConstraints().Count());
    }

    [Fact]
    public void Migration_Up_ContainsPartialGistConstraintAndDoesNotModifyExistingTables()
    {
        using var context = Context();
        var sql = context.GetService<IMigrator>().GenerateScript("AddSalonSchedules", "AddBookings");

        Assert.Contains("CREATE EXTENSION IF NOT EXISTS btree_gist", sql);
        Assert.Contains("EXCLUDE USING gist", sql);
        Assert.Contains("tsrange(\"Date\" + \"StartTime\", \"Date\" + \"EndTime\", '[)')", sql);
        Assert.Contains("WHERE (\"Status\" IN (0, 2))", sql);
        Assert.Contains("\"MasterId\" WITH =", sql);
        Assert.DoesNotContain("tstzrange", sql);
        Assert.DoesNotContain("DROP TABLE", sql);
        Assert.DoesNotContain("UPDATE \"Masters\"", sql);
        Assert.Equal(0, (int)BookingStatus.Confirmed);
        Assert.Equal(1, (int)BookingStatus.Cancelled);
        Assert.Equal(2, (int)BookingStatus.Completed);
    }

    [Fact]
    public void Migration_Down_DropsOnlyBookingsAndPreservesSharedExtension()
    {
        using var context = Context();
        var sql = context.GetService<IMigrator>().GenerateScript("AddBookings", "AddSalonSchedules");

        Assert.Contains("DROP TABLE \"Bookings\"", sql);
        Assert.DoesNotContain("DROP EXTENSION", sql);
        Assert.DoesNotContain("DROP TABLE \"Masters\"", sql);
        Assert.DoesNotContain("DROP TABLE \"Services\"", sql);
    }

    private static SlotlyDbContext Context() => new(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
}
