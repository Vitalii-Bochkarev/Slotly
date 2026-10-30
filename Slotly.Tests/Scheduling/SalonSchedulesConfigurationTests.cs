using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Scheduling;

public class SalonSchedulesConfigurationTests
{
    [Fact]
    public void Model_InitialSchedule_ContainsExactlySevenDaysWithExpectedHours()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SalonWorkSchedule))!;
        var initialSchedules = entity.GetSeedData().ToList();

        Assert.Equal(7, initialSchedules.Count);
        Assert.Equal(7, initialSchedules.Select(schedule => schedule[nameof(SalonWorkSchedule.Id)]).Distinct().Count());
        Assert.Equal(7, initialSchedules.Select(schedule => schedule[nameof(SalonWorkSchedule.DayOfWeek)]).Distinct().Count());
        foreach (var schedule in initialSchedules)
        {
            var day = (DayOfWeek)schedule[nameof(SalonWorkSchedule.DayOfWeek)]!;
            var weekend = day is DayOfWeek.Saturday or DayOfWeek.Sunday;
            Assert.Equal(true, schedule[nameof(SalonWorkSchedule.IsWorkingDay)]);
            Assert.Equal(new TimeOnly(weekend ? 11 : 10, 0), schedule[nameof(SalonWorkSchedule.StartTime)]);
            Assert.Equal(new TimeOnly(weekend ? 18 : 20, 0), schedule[nameof(SalonWorkSchedule.EndTime)]);
        }
    }

    [Theory]
    [InlineData(typeof(SalonWorkSchedule), nameof(SalonWorkSchedule.DayOfWeek))]
    [InlineData(typeof(SalonScheduleException), nameof(SalonScheduleException.Date))]
    public void Model_SalonSchedule_HasUniqueBusinessKeyAndHoursConstraint(Type entityType, string propertyName)
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(entityType)!;

        Assert.Contains(entity.GetIndexes(), index => index.IsUnique
            && index.Properties.Count == 1 && index.Properties[0].Name == propertyName);
        Assert.Contains(entity.GetCheckConstraints(), constraint => constraint.Name?.EndsWith("_WorkingHours") == true);
    }

    private static SlotlyDbContext CreateContext() => new(
        new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
}
