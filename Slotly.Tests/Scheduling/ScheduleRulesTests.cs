using System.Globalization;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;

namespace Slotly.Tests.Scheduling;

public class ScheduleRulesTests
{
    private static readonly DateOnly MondayDate = new(2026, 10, 19);

    [Theory]
    [InlineData("10:00", "19:00", 0)]
    [InlineData("20:00", "04:00", 1)]
    [InlineData("10:00", "10:00", 1)]
    public void Validate_ShiftWithPositiveDurationUpTo24Hours_ReturnsNoError(
        string start, string end, int offset)
    {
        // Arrange
        var shift = CreateShift(DayOfWeek.Monday, start, end, offset);

        // Act
        var error = ScheduleRules.Validate(shift);

        // Assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData("10:00", "10:00", 0)]
    [InlineData("10:00", "11:00", 1)]
    [InlineData("20:00", "04:00", 0)]
    [InlineData("10:00", "19:00", 2)]
    public void Validate_InvalidShiftDurationOrOffset_ReturnsError(
        string start, string end, int offset)
    {
        // Arrange
        var shift = CreateShift(DayOfWeek.Monday, start, end, offset);

        // Act
        var error = ScheduleRules.Validate(shift);

        // Assert
        Assert.NotNull(error);
    }

    [Fact]
    public void Validate_RegularDayOffWithoutTimes_ReturnsNoError()
    {
        // Arrange
        var shift = new WorkSchedule();

        // Act
        var error = ScheduleRules.Validate(shift);

        // Assert
        Assert.Null(error);
    }

    [Fact]
    public void Validate_DateSpecificDayOffWithoutTimes_ReturnsNoError()
    {
        // Arrange
        var exception = CreateException(MondayDate);

        // Act
        var error = ScheduleRules.Validate(exception);

        // Assert
        Assert.Null(error);
    }

    [Fact]
    public void Validate_DateSpecificWorkingShift_ReturnsNoError()
    {
        // Arrange
        var exception = CreateException(MondayDate, working: true);

        // Act
        var error = ScheduleRules.Validate(exception);

        // Assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData("10:00", "19:00", 0, "13:00", "14:00")]
    [InlineData("20:00", "04:00", 1, "23:30", "00:30")]
    [InlineData("20:00", "04:00", 1, "01:00", "02:00")]
    [InlineData("10:00", "10:00", 1, "09:00", "10:00")]
    public void Validate_PositiveBreakWithinShift_ReturnsNoError(
        string start, string end, int offset, string breakStart, string breakEnd)
    {
        // Arrange
        var shift = CreateShift(DayOfWeek.Monday, start, end, offset);
        shift.BreakStartTime = ParseTime(breakStart);
        shift.BreakEndTime = ParseTime(breakEnd);

        // Act
        var error = ScheduleRules.Validate(shift);

        // Assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData("10:00", "19:00", 0, "13:00", "20:00")]
    [InlineData("10:00", "19:00", 0, "13:00", null)]
    [InlineData("10:00", "19:00", 0, "13:00", "13:00")]
    [InlineData("20:00", "04:00", 1, "01:00", "05:00")]
    public void Validate_IncompleteZeroLengthOrOutOfShiftBreak_ReturnsError(
        string start, string end, int offset, string breakStart, string? breakEnd)
    {
        // Arrange
        var shift = CreateShift(DayOfWeek.Monday, start, end, offset);
        shift.BreakStartTime = ParseTime(breakStart);
        shift.BreakEndTime = breakEnd is null ? null : ParseTime(breakEnd);

        // Act
        var error = ScheduleRules.Validate(shift);

        // Assert
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("10:00", null)]
    [InlineData(null, "13:00")]
    public void Validate_DayOffWithShiftOrBreakTime_ReturnsError(string? start, string? breakStart)
    {
        // Arrange
        var shift = new WorkSchedule
        {
            StartTime = start is null ? null : ParseTime(start),
            BreakStartTime = breakStart is null ? null : ParseTime(breakStart)
        };

        // Act
        var error = ScheduleRules.Validate(shift);

        // Assert
        Assert.NotNull(error);
    }

    [Fact]
    public void Overlaps_ShiftsIntersectOnSameDay_ReturnsTrue()
    {
        // Arrange
        var first = CreateShift(DayOfWeek.Monday);
        var second = CreateShift(DayOfWeek.Monday, "18:00", "20:00");

        // Act
        var overlaps = ScheduleRules.Overlaps(first, 1, second, 1);

        // Assert
        Assert.True(overlaps);
    }

    [Fact]
    public void Overlaps_SecondShiftFallsInsideFirstShiftBreak_ReturnsTrue()
    {
        // Arrange
        var first = CreateShift(DayOfWeek.Monday);
        first.BreakStartTime = new TimeOnly(13, 0);
        first.BreakEndTime = new TimeOnly(14, 0);
        var second = CreateShift(DayOfWeek.Monday, "13:00", "14:00");

        // Act
        var overlaps = ScheduleRules.Overlaps(first, 1, second, 1);

        // Assert
        Assert.True(overlaps);
    }

    [Theory]
    [InlineData("03:00", true)]
    [InlineData("04:00", false)]
    public void HasConflicts_NightShiftAndNextDayShift_OnlyIntersectionConflicts(
        string nextStart, bool expectedConflict)
    {
        // Arrange
        WorkSchedule[] schedules =
        [
            CreateShift(DayOfWeek.Monday, "20:00", "04:00", 1),
            CreateShift(DayOfWeek.Tuesday, nextStart, "12:00")
        ];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, []);

        // Assert
        Assert.Equal(expectedConflict, hasConflicts);
    }

    [Fact]
    public void HasConflicts_SaturdayNightOverlapsSundayShift_ReturnsTrue()
    {
        // Arrange
        WorkSchedule[] schedules =
        [
            CreateShift(DayOfWeek.Saturday, "20:00", "04:00", 1),
            CreateShift(DayOfWeek.Sunday, "03:00", "12:00")
        ];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, []);

        // Assert
        Assert.True(hasConflicts);
    }

    [Fact]
    public void HasConflicts_WeeklyShiftsDoNotIntersect_ReturnsFalse()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Monday), CreateShift(DayOfWeek.Tuesday)];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, []);

        // Assert
        Assert.False(hasConflicts);
    }

    [Fact]
    public void HasConflicts_WorkingExceptionReplacesRegularShift_ReturnsFalse()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Monday)];
        ScheduleException[] exceptions = [CreateException(MondayDate, true, "11:00", "18:00")];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.False(hasConflicts);
    }

    [Fact]
    public void HasConflicts_DayOffExceptionReplacesRegularNightShift_ReturnsFalse()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Monday, "20:00", "04:00", 1)];
        ScheduleException[] exceptions = [CreateException(MondayDate)];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.False(hasConflicts);
    }

    [Fact]
    public void HasConflicts_WorkingExceptionOverlapsPreviousRegularNight_ReturnsTrue()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Monday, "20:00", "04:00", 1)];
        ScheduleException[] exceptions = [CreateException(MondayDate.AddDays(1), true, "03:00", "12:00")];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.True(hasConflicts);
    }

    [Fact]
    public void HasConflicts_DayOffAfterRegularNightShift_ReturnsFalse()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Monday, "20:00", "04:00", 1)];
        ScheduleException[] exceptions = [CreateException(MondayDate.AddDays(1))];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.False(hasConflicts);
    }

    [Fact]
    public void HasConflicts_NightExceptionOverlapsNextRegularShift_ReturnsTrue()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Tuesday, "03:00", "12:00")];
        ScheduleException[] exceptions = [CreateException(MondayDate, true, "20:00", "04:00", 1)];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.True(hasConflicts);
    }

    [Fact]
    public void HasConflicts_TwoExceptionsIntersectAcrossMidnight_ReturnsTrue()
    {
        // Arrange
        ScheduleException[] exceptions =
        [
            CreateException(MondayDate, true, "20:00", "04:00", 1),
            CreateException(MondayDate.AddDays(1), true, "03:00", "12:00")
        ];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts([], exceptions);

        // Assert
        Assert.True(hasConflicts);
    }

    [Fact]
    public void HasConflicts_DayOffSuppressesRegularShiftOverlappingNightException_ReturnsFalse()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Tuesday, "03:00", "12:00")];
        ScheduleException[] exceptions =
        [
            CreateException(MondayDate, true, "20:00", "04:00", 1),
            CreateException(MondayDate.AddDays(1))
        ];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.False(hasConflicts);
    }

    [Fact]
    public void HasConflicts_RemovingDayOffRestoresConflictWithNightException_ReturnsTrue()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Tuesday, "03:00", "12:00")];
        ScheduleException[] exceptions = [CreateException(MondayDate, true, "20:00", "04:00", 1)];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.True(hasConflicts);
    }

    [Fact]
    public void HasConflicts_RegularNightShiftOverlapsDistantFutureException_ReturnsTrue()
    {
        // Arrange
        WorkSchedule[] schedules = [CreateShift(DayOfWeek.Monday, "20:00", "04:00", 1)];
        ScheduleException[] exceptions = [CreateException(MondayDate.AddDays(701), true, "03:00", "12:00")];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts(schedules, exceptions);

        // Assert
        Assert.True(hasConflicts);
    }

    [Theory]
    [InlineData(1, 1, 1, "10:00", "19:00", 0)]
    [InlineData(9999, 12, 31, "20:00", "04:00", 1)]
    public void HasConflicts_SingleExceptionAtDateBoundary_ReturnsFalse(
        int year, int month, int day, string start, string end, int offset)
    {
        // Arrange
        var date = new DateOnly(year, month, day);
        ScheduleException[] exceptions = [CreateException(date, true, start, end, offset)];

        // Act
        var hasConflicts = ScheduleRules.HasConflicts([], exceptions);

        // Assert
        Assert.False(hasConflicts);
    }

    private static TimeOnly ParseTime(string value) =>
        TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private static WorkSchedule CreateShift(
        DayOfWeek day, string start = "10:00", string end = "19:00", int offset = 0) => new()
    {
        MasterId = 1,
        DayOfWeek = day,
        IsWorkingDay = true,
        StartTime = ParseTime(start),
        EndTime = ParseTime(end),
        EndDayOffset = offset
    };

    private static ScheduleException CreateException(
        DateOnly date, bool working = false, string start = "10:00", string end = "19:00", int offset = 0) => new()
    {
        MasterId = 1,
        Date = date,
        IsWorkingDay = working,
        StartTime = working ? ParseTime(start) : null,
        EndTime = working ? ParseTime(end) : null,
        EndDayOffset = working ? offset : null
    };
}
