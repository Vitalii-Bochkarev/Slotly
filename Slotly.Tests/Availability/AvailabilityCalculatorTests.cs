using System.Globalization;
using Slotly.Domain.Availability;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;

namespace Slotly.Tests.Availability;

public class AvailabilityCalculatorTests
{
    [Theory]
    [InlineData(30, 20, "19:30")]
    [InlineData(60, 19, "19:00")]
    [InlineData(90, 18, "18:30")]
    public void Calculate_RegularWorkingDay_ReturnsSlotsForServiceDuration(int duration, int expectedCount, string lastStart)
    {
        var slots = AvailabilityCalculator.Calculate(duration, Salon(), Shift(), null);

        Assert.Equal(expectedCount, slots.Count);
        Assert.Equal(Time("10:00"), slots[0].StartTime);
        Assert.Equal(Time(lastStart), slots[^1].StartTime);
        Assert.All(slots, slot =>
        {
            Assert.Equal(TimeSpan.FromMinutes(duration), slot.EndTime - slot.StartTime);
            Assert.Contains(slot.StartTime.Minute, new[] { 0, 30 });
            Assert.Equal(0, slot.StartTime.Second);
        });
    }

    [Theory]
    [InlineData(30, 18)]
    [InlineData(60, 16)]
    [InlineData(90, 14)]
    public void Calculate_Break_RemovesStartsWhoseServiceOverlapsBreak(int duration, int expectedCount)
    {
        var slots = AvailabilityCalculator.Calculate(duration, Salon(), Shift(breakStart: "13:00", breakEnd: "14:00"), null);

        Assert.Equal(expectedCount, slots.Count);
        Assert.All(slots, slot => Assert.True(slot.EndTime <= Time("13:00") || slot.StartTime >= Time("14:00")));
    }

    [Fact]
    public void Calculate_HourServiceWithBreakAt13_DoesNotReturn1230()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon(), Shift(breakStart: "13:00", breakEnd: "14:00"), null);

        Assert.DoesNotContain(slots, slot => slot.StartTime == Time("12:30"));
        Assert.Contains(new AvailableSlot(Time("12:00"), Time("13:00")), slots);
        Assert.Contains(new AvailableSlot(Time("14:00"), Time("15:00")), slots);
    }

    [Fact]
    public void Calculate_GridIsAlignedToCalendar_RoundsUpOpeningTime()
    {
        var slots = AvailabilityCalculator.Calculate(30, Salon("10:10", "12:10"), Shift("10:05", "12:00"), null);

        Assert.Equal(new[] { Time("10:30"), Time("11:00"), Time("11:30") }, slots.Select(slot => slot.StartTime));
    }

    [Fact]
    public void Calculate_FractionalOpeningTime_RoundsUpWithoutDroppingTicks()
    {
        var salon = new SalonWorkingHours(true, Time("10:00").Add(TimeSpan.FromTicks(1)), Time("11:00"));

        var slots = AvailabilityCalculator.Calculate(30, salon, Shift(), null);

        Assert.Equal(new AvailableSlot(Time("10:30"), Time("11:00")), Assert.Single(slots));
    }

    [Fact]
    public void Calculate_SalonAndMasterHaveDifferentHours_UsesTheirIntersection()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("11:00", "18:00"), Shift("12:00", "19:00"), null);

        Assert.Equal(Time("12:00"), slots[0].StartTime);
        Assert.Equal(Time("18:00"), slots[^1].EndTime);
    }

    [Fact]
    public void Calculate_SalonDayOff_ReturnsEmptyList()
    {
        Assert.Empty(AvailabilityCalculator.Calculate(30, new SalonWorkingHours(false, null, null), Shift(), null));
    }

    [Fact]
    public void Calculate_MasterDayOff_ReturnsEmptyList()
    {
        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon(), new WorkSchedule(), null));
    }

    [Fact]
    public void Calculate_MissingMasterSchedules_ReturnsEmptyList()
    {
        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon(), null, null));
    }

    [Fact]
    public void Calculate_DisjointSalonAndMasterHours_ReturnsEmptyList()
    {
        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon("10:00", "12:00"), Shift("14:00", "18:00"), null));
    }

    [Fact]
    public void Calculate_ShiftTouchesSalonClosing_ReturnsEmptyList()
    {
        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon("10:00", "12:00"), Shift("12:00", "18:00"), null));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(int.MaxValue)]
    public void Calculate_IntervalShorterThanService_ReturnsEmptyList(int duration)
    {
        Assert.Empty(AvailabilityCalculator.Calculate(duration, Salon("10:00", "10:45"), Shift(), null));
    }

    [Fact]
    public void Calculate_ServiceExactlyFitsInterval_ReturnsOneSlot()
    {
        var slots = AvailabilityCalculator.Calculate(90, Salon("10:00", "11:30"), Shift(), null);

        Assert.Equal(new AvailableSlot(Time("10:00"), Time("11:30")), Assert.Single(slots));
    }

    [Fact]
    public void Calculate_CurrentNightShift_IsClippedBySalonClosing()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("10:00", "23:00"), Shift("20:00", "04:00", 1), null);

        Assert.Equal(5, slots.Count);
        Assert.Equal(Time("20:00"), slots[0].StartTime);
        Assert.Equal(Time("23:00"), slots[^1].EndTime);
    }

    [Fact]
    public void Calculate_PreviousNightShift_ContributesMorningHours()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("00:00", "12:00"), null, Shift("20:00", "04:00", 1));

        Assert.Equal(7, slots.Count);
        Assert.Equal(Time("00:00"), slots[0].StartTime);
        Assert.Equal(Time("04:00"), slots[^1].EndTime);
    }

    [Theory]
    [InlineData("23:30", "00:30", "00:00", "00:30")]
    [InlineData("01:00", "02:00", "00:30", "02:00")]
    public void Calculate_PreviousNightShiftBreak_IsPlacedOnCorrectDate(string breakStart, string breakEnd,
        string excludedStart, string allowedStart)
    {
        var previous = Shift("20:00", "04:00", 1, breakStart, breakEnd);

        var slots = AvailabilityCalculator.Calculate(60, Salon("00:00", "06:00"), null, previous);

        Assert.DoesNotContain(slots, slot => slot.StartTime == Time(excludedStart));
        Assert.Contains(slots, slot => slot.StartTime == Time(allowedStart));
        Assert.Equal(Time("04:00"), slots[^1].EndTime);
    }

    [Fact]
    public void Calculate_PreviousShiftBreakBeforeMidnight_DoesNotBlockMorning()
    {
        var previous = Shift("20:00", "04:00", 1, "22:00", "23:00");

        var slots = AvailabilityCalculator.Calculate(60, Salon("00:00", "06:00"), null, previous);

        Assert.Equal(7, slots.Count);
    }

    [Fact]
    public void Calculate_CurrentNightShiftBreakCrossingMidnight_ClipsEveningSlots()
    {
        var current = Shift("20:00", "04:00", 1, "22:30", "00:30");

        var slots = AvailabilityCalculator.Calculate(60, Salon("10:00", "23:00"), current, null);

        Assert.Equal(4, slots.Count);
        Assert.Equal(Time("22:30"), slots[^1].EndTime);
    }

    [Fact]
    public void Calculate_PreviousDayShiftWithoutMidnightTransition_DoesNotContribute()
    {
        Assert.Empty(AvailabilityCalculator.Calculate(30, Salon(), null, Shift()));
    }

    [Fact]
    public void Calculate_CurrentDayOff_DoesNotCancelPreviousNightShift()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("00:00", "06:00"), new WorkSchedule(), Shift("20:00", "04:00", 1));

        Assert.Equal(7, slots.Count);
    }

    [Fact]
    public void Calculate_TouchingPreviousAndCurrentShifts_FormContinuousInterval()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("03:00", "06:00"),
            Shift("04:00", "06:00"), Shift("20:00", "04:00", 1));

        Assert.Contains(new AvailableSlot(Time("03:30"), Time("04:30")), slots);
        Assert.Equal(5, slots.Count);
        Assert.Equal(slots.Count, slots.Distinct().Count());
    }

    [Fact]
    public void Calculate_GapBetweenShifts_CannotBeBridgedByService()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("03:00", "07:00"),
            Shift("04:30", "07:00"), Shift("20:00", "04:00", 1));

        Assert.DoesNotContain(slots, slot => slot.StartTime == Time("03:30") || slot.StartTime == Time("04:00"));
    }

    [Fact]
    public void Calculate_24HourShiftWithPreviousDayBreak_UsesCorrectPartOfShift()
    {
        var slots = AvailabilityCalculator.Calculate(60, Salon("00:00", "12:00"), null,
            Shift("10:00", "10:00", 1, "09:00", "10:00"));

        Assert.Equal(17, slots.Count);
        Assert.Equal(Time("09:00"), slots[^1].EndTime);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    public void Calculate_NonPositiveDuration_Throws(int duration)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AvailabilityCalculator.Calculate(duration, Salon(), Shift(), null));
    }

    [Fact]
    public void Calculate_InvalidStoredShift_Throws()
    {
        Assert.Throws<ArgumentException>(() => AvailabilityCalculator.Calculate(30, Salon(), Shift("20:00", "04:00"), null));
    }

    [Fact]
    public void Calculate_InvalidSalonHours_Throws()
    {
        Assert.Throws<ArgumentException>(() => AvailabilityCalculator.Calculate(30, Salon("20:00", "04:00"), Shift(), null));
    }

    private static SalonWorkingHours Salon(string start = "10:00", string end = "20:00") => new(true, Time(start), Time(end));

    private static WorkSchedule Shift(string start = "10:00", string end = "20:00", int offset = 0,
        string? breakStart = null, string? breakEnd = null) => new()
    {
        IsWorkingDay = true,
        StartTime = Time(start),
        EndTime = Time(end),
        EndDayOffset = offset,
        BreakStartTime = breakStart is null ? null : Time(breakStart),
        BreakEndTime = breakEnd is null ? null : Time(breakEnd)
    };

    private static TimeOnly Time(string value) => TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);
}
