using System.Globalization;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;

namespace Slotly.Tests.Scheduling;

public class SalonScheduleRulesTests
{
    private static readonly DateOnly Monday = new(2026, 10, 19);

    [Theory]
    [InlineData("10:00", "20:00")]
    [InlineData("11:00", "18:00")]
    [InlineData("00:00", "00:01")]
    [InlineData("23:00", "23:59")]
    public void Validate_WorkingDayWithIncreasingTimes_ReturnsNoError(string start, string end)
    {
        var schedule = CreateWeeklySchedule(start, end);

        Assert.Null(SalonScheduleRules.Validate(schedule));
    }

    [Theory]
    [InlineData("10:00", "10:00")]
    [InlineData("20:00", "10:00")]
    [InlineData("20:00", "04:00")]
    [InlineData("10:00", "00:00")]
    [InlineData(null, "20:00")]
    [InlineData("10:00", null)]
    [InlineData(null, null)]
    public void Validate_InvalidWorkingHours_ReturnsError(string? start, string? end)
    {
        var schedule = CreateWeeklySchedule(start, end);

        Assert.NotNull(SalonScheduleRules.Validate(schedule));
    }

    [Fact]
    public void Validate_DayOffWithoutTimes_ReturnsNoError()
    {
        Assert.Null(SalonScheduleRules.Validate(new SalonWorkSchedule()));
        Assert.Null(SalonScheduleRules.Validate(new SalonScheduleException()));
    }

    [Theory]
    [InlineData("10:00", null)]
    [InlineData(null, "20:00")]
    [InlineData("10:00", "20:00")]
    public void Validate_DayOffWithTimes_ReturnsError(string? start, string? end)
    {
        var schedule = CreateWeeklySchedule(start, end);
        schedule.IsWorkingDay = false;

        Assert.NotNull(SalonScheduleRules.Validate(schedule));
    }

    [Theory]
    [InlineData(true, "12:00", "16:00", true)]
    [InlineData(false, null, null, true)]
    [InlineData(true, "20:00", "04:00", false)]
    [InlineData(true, "12:00", "12:00", false)]
    [InlineData(true, null, "16:00", false)]
    [InlineData(false, "12:00", "16:00", false)]
    public void Validate_Exception_UsesSalonHoursRules(bool working, string? start, string? end, bool valid)
    {
        var exception = CreateException(working, start, end);

        Assert.Equal(valid, SalonScheduleRules.Validate(exception) is null);
    }

    [Fact]
    public void GetEffectiveSchedule_WithoutException_ReturnsWeeklyHours()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, CreateWeeklySchedule(), null);

        Assert.Equal(new SalonWorkingHours(true, new TimeOnly(10, 0), new TimeOnly(20, 0)), hours);
    }

    [Fact]
    public void GetEffectiveSchedule_WorkingException_ReplacesWeeklyHours()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, CreateWeeklySchedule(),
            CreateException(true, "12:00", "16:00"));

        Assert.Equal(new SalonWorkingHours(true, new TimeOnly(12, 0), new TimeOnly(16, 0)), hours);
    }

    [Fact]
    public void GetEffectiveSchedule_DayOffException_ClosesRegularWorkingDay()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, CreateWeeklySchedule(),
            CreateException(false));

        Assert.Equal(new SalonWorkingHours(false, null, null), hours);
    }

    [Fact]
    public void GetEffectiveSchedule_WorkingException_OpensRegularDayOff()
    {
        var schedule = new SalonWorkSchedule { DayOfWeek = DayOfWeek.Monday };
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, schedule,
            CreateException(true, "12:00", "16:00"));

        Assert.True(hours.IsWorkingDay);
        Assert.Equal(new TimeOnly(12, 0), hours.StartTime);
    }

    [Fact]
    public void GetEffectiveSchedule_WithoutWeeklyScheduleOrException_ReturnsClosedDay()
    {
        Assert.Equal(new SalonWorkingHours(false, null, null),
            SalonScheduleRules.GetEffectiveSchedule(Monday, null, null));
    }

    [Fact]
    public void GetEffectiveSchedule_WithoutWeeklySchedule_UsesWorkingException()
    {
        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, null,
            CreateException(true, "12:00", "16:00"));

        Assert.Equal(new SalonWorkingHours(true, new TimeOnly(12, 0), new TimeOnly(16, 0)), hours);
    }

    [Fact]
    public void GetEffectiveSchedule_ExceptionForAnotherDate_DoesNotReplaceWeeklyHours()
    {
        var exception = CreateException(false);
        exception.Date = Monday.AddDays(7);

        var hours = SalonScheduleRules.GetEffectiveSchedule(Monday, CreateWeeklySchedule(), exception);

        Assert.True(hours.IsWorkingDay);
        Assert.Equal(new TimeOnly(10, 0), hours.StartTime);
    }

    [Fact]
    public void GetEffectiveSchedule_WeeklyScheduleForAnotherDay_ReturnsClosedDay()
    {
        var schedule = CreateWeeklySchedule();
        schedule.DayOfWeek = DayOfWeek.Tuesday;

        Assert.False(SalonScheduleRules.GetEffectiveSchedule(Monday, schedule, null).IsWorkingDay);
    }

    private static SalonWorkSchedule CreateWeeklySchedule(string? start = "10:00", string? end = "20:00") => new()
    {
        DayOfWeek = DayOfWeek.Monday,
        IsWorkingDay = true,
        StartTime = ParseTime(start),
        EndTime = ParseTime(end)
    };

    private static SalonScheduleException CreateException(bool working, string? start = null, string? end = null) => new()
    {
        Date = Monday,
        IsWorkingDay = working,
        StartTime = ParseTime(start),
        EndTime = ParseTime(end)
    };

    private static TimeOnly? ParseTime(string? value) => value is null
        ? null
        : TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);
}
