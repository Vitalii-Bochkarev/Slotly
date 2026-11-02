using Slotly.Domain.Availability;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;

namespace Slotly.Tests.Availability;

public class AvailabilityRulesTests
{
    private static readonly DateOnly Monday = new(2026, 11, 2);

    [Fact]
    public void Validate_ActiveMasterAndLinkedActiveService_ReturnsNoError()
    {
        Assert.Null(AvailabilityRules.Validate(new Master(), new Service { DurationMinutes = 60 }, true));
    }

    [Theory]
    [InlineData(false, true, true, 60)]
    [InlineData(true, false, true, 60)]
    [InlineData(true, true, false, 60)]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, true, -30)]
    public void Validate_UnavailableMasterOrService_ReturnsError(bool activeMaster, bool activeService, bool linked, int duration)
    {
        Assert.NotNull(AvailabilityRules.Validate(new Master { IsActive = activeMaster },
            new Service { IsActive = activeService, DurationMinutes = duration }, linked));
    }

    [Fact]
    public void GetEffectiveShift_DayOffException_ReplacesWeeklyShift()
    {
        var exception = new ScheduleException { Date = Monday };

        var shift = AvailabilityRules.GetEffectiveShift(Monday, [WeeklyShift()], [exception]);

        Assert.Same(exception, shift);
        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon(), shift, null));
    }

    [Fact]
    public void GetEffectiveShift_WorkingException_AddsShiftWithoutWeeklySchedule()
    {
        var exception = new ScheduleException
        {
            Date = Monday, IsWorkingDay = true, StartTime = new TimeOnly(12, 0),
            EndTime = new TimeOnly(14, 0), EndDayOffset = 0
        };

        var shift = AvailabilityRules.GetEffectiveShift(Monday, [], [exception]);
        var slots = AvailabilityCalculator.Calculate(60, Salon(), shift, null);

        Assert.Same(exception, shift);
        Assert.Equal(3, slots.Count);
        Assert.Equal(new TimeOnly(12, 0), slots[0].StartTime);
    }

    [Fact]
    public void GetEffectiveShift_WorkingException_ReplacesHoursInsteadOfAddingThem()
    {
        var exception = new ScheduleException
        {
            Date = Monday, IsWorkingDay = true, StartTime = new TimeOnly(12, 0),
            EndTime = new TimeOnly(14, 0), EndDayOffset = 0
        };

        var shift = AvailabilityRules.GetEffectiveShift(Monday, [WeeklyShift()], [exception]);
        var slots = AvailabilityCalculator.Calculate(60, Salon(), shift, null);

        Assert.Equal(3, slots.Count);
        Assert.DoesNotContain(slots, slot => slot.StartTime == new TimeOnly(10, 0));
    }

    [Fact]
    public void GetEffectiveShift_PreviousDayOffException_RemovesPreviousNightShift()
    {
        var previous = Monday.AddDays(-1);
        var weekly = WeeklyShift();
        weekly.DayOfWeek = previous.DayOfWeek;
        weekly.StartTime = new TimeOnly(20, 0);
        weekly.EndTime = new TimeOnly(12, 0);
        weekly.EndDayOffset = 1;

        var previousShift = AvailabilityRules.GetEffectiveShift(previous, [weekly], [new ScheduleException { Date = previous }]);

        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon(), null, previousShift));
    }

    [Fact]
    public void GetEffectiveShift_PreviousWorkingException_ProvidesMorningHours()
    {
        var previous = Monday.AddDays(-1);
        var exception = new ScheduleException
        {
            Date = previous, IsWorkingDay = true, StartTime = new TimeOnly(20, 0),
            EndTime = new TimeOnly(12, 0), EndDayOffset = 1
        };

        var previousShift = AvailabilityRules.GetEffectiveShift(previous, [], [exception]);
        var slots = AvailabilityCalculator.Calculate(60, Salon(), null, previousShift);

        Assert.Equal(3, slots.Count);
        Assert.Equal(new TimeOnly(12, 0), slots[^1].EndTime);
    }

    [Fact]
    public void SalonDayOffException_ClosesRegularWorkingDay()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday,
            new SalonWorkSchedule { DayOfWeek = Monday.DayOfWeek, IsWorkingDay = true,
                StartTime = new TimeOnly(10, 0), EndTime = new TimeOnly(20, 0) },
            new SalonScheduleException { Date = Monday });

        Assert.Empty(AvailabilityCalculator.Calculate(60, hours, WeeklyShift(), null));
    }

    [Fact]
    public void SalonWorkingException_ReplacesRegularHours()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, null,
            new SalonScheduleException { Date = Monday, IsWorkingDay = true,
                StartTime = new TimeOnly(12, 0), EndTime = new TimeOnly(14, 0) });

        var slots = AvailabilityCalculator.Calculate(60, hours, WeeklyShift(), null);

        Assert.Equal(3, slots.Count);
        Assert.Equal(new TimeOnly(12, 0), slots[0].StartTime);
    }

    [Fact]
    public void MissingSalonSchedule_ReturnsNoSlots()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, null, null);

        Assert.Empty(AvailabilityCalculator.Calculate(60, hours, WeeklyShift(), null));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(9999, 12, 31)]
    public void GetEffectiveShift_DateBoundary_CanCalculateLocalHours(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);
        var weekly = WeeklyShift();
        weekly.DayOfWeek = date.DayOfWeek;

        var shift = AvailabilityRules.GetEffectiveShift(date, [weekly], []);

        Assert.Equal(19, AvailabilityCalculator.Calculate(60, Salon(), shift, null).Count);
    }

    [Fact]
    public void GetEffectiveShift_OtherDateException_DoesNotReplaceSchedule()
    {
        var weekly = WeeklyShift();

        Assert.Same(weekly, AvailabilityRules.GetEffectiveShift(Monday, [weekly], [new ScheduleException { Date = Monday.AddDays(7) }]));
        Assert.Null(AvailabilityRules.GetEffectiveShift(Monday.AddDays(1), [weekly], []));
    }

    private static SalonWorkingHours Salon() => new(true, new TimeOnly(10, 0), new TimeOnly(20, 0));

    private static WorkSchedule WeeklyShift() => new()
    {
        DayOfWeek = DayOfWeek.Monday, IsWorkingDay = true, StartTime = new TimeOnly(10, 0),
        EndTime = new TimeOnly(20, 0), EndDayOffset = 0
    };
}
