using Slotly.Domain.Availability;
using Slotly.Domain.Bookings;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;
using Slotly.Infrastructure.Bookings;

namespace Slotly.Tests.Bookings;

/// <summary>Чистые проверки записи, границ времени и переходов статуса без PostgreSQL.</summary>
public class BookingRulesTests
{
    private static readonly DateOnly Date = new(2026, 11, 6);

    [Theory]
    [InlineData(30, 10, 30)]
    [InlineData(60, 11, 0)]
    [InlineData(90, 11, 30)]
    public void Create_UsesCalculatedEndAndConfirmedStatus(int duration, int hour, int minute)
    {
        var slots = AvailabilityCalculator.Calculate(duration, new SalonWorkingHours(true, new(10, 0), new(20, 0)),
            Shift(), null);
        var now = new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);

        var booking = BookingRules.Create(1, 2, " Анна ", " +7 (999) 123-45-67 ", Date, slots[0], now);

        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(new TimeOnly(hour, minute), booking.EndTime);
        Assert.Equal("Анна", booking.ClientName);
        Assert.Equal("+7 (999) 123-45-67", booking.ClientPhone);
        Assert.Equal(now, booking.CreatedAtUtc);
    }

    [Fact]
    public void Create_ServiceDurationChanges_DoNotChangeExistingEnd()
    {
        var service = new Service { DurationMinutes = 60 };
        var booking = BookingRules.Create(1, 1, "Анна", "1234567", Date,
            new(new TimeOnly(10, 0), new TimeOnly(11, 0)), DateTimeOffset.UtcNow);

        service.DurationMinutes = 90;

        Assert.Equal(new TimeOnly(11, 0), booking.EndTime);
    }

    [Theory]
    [InlineData(null, "1234567")]
    [InlineData(" ", "1234567")]
    [InlineData("А", "1234567")]
    [InlineData("Анна", null)]
    [InlineData("Анна", "123")]
    [InlineData("Анна", "1234567890123456")]
    [InlineData("Анна", "12345abc")]
    [InlineData("Анна", "12+34567")]
    public void ValidateClient_InvalidData_ReturnsError(string? name, string? phone)
    {
        Assert.NotNull(BookingRules.ValidateClient(name, phone));
    }

    [Fact]
    public void ValidateClient_LongNameAndPhone_ReturnErrors()
    {
        Assert.NotNull(BookingRules.ValidateClient(new string('А', 101), "1234567"));
        Assert.NotNull(BookingRules.ValidateClient("Анна", new string(' ', 33) + "1234567" + new string('-', 30)));
        Assert.Null(BookingRules.ValidateClient("Анна", "+7 (999) 123-45-67"));
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed, true)]
    [InlineData(BookingStatus.Cancelled, false)]
    [InlineData(BookingStatus.Completed, true)]
    public void ExcludeOccupiedSlots_StatusDeterminesWhetherTimeIsBlocked(BookingStatus status, bool blocked)
    {
        var slots = new[] { new AvailableSlot(new(10, 0), new(11, 0)) };
        var booking = new Booking { StartTime = new(10, 30), EndTime = new(11, 30), Status = status };

        var result = BookingRules.ExcludeOccupiedSlots(slots, [booking]);

        Assert.Equal(blocked ? 0 : 1, result.Count);
    }

    [Fact]
    public void ExcludeOccupiedSlots_CancelledBooking_RestoresSlotWithoutDeletingHistory()
    {
        var booking = new Booking { StartTime = new(10, 0), EndTime = new(11, 0) };
        var slots = new[] { new AvailableSlot(new(10, 0), new(11, 0)) };
        Assert.Empty(BookingRules.ExcludeOccupiedSlots(slots, [booking]));

        booking.Status = BookingStatus.Cancelled;

        Assert.Single(BookingRules.ExcludeOccupiedSlots(slots, [booking]));
        Assert.Equal(new TimeOnly(11, 0), booking.EndTime);
    }

    [Theory]
    [InlineData(9, 0, 10, 0, false)]
    [InlineData(9, 30, 10, 30, true)]
    [InlineData(10, 0, 11, 0, true)]
    [InlineData(10, 30, 11, 30, true)]
    [InlineData(11, 0, 12, 0, false)]
    public void Overlaps_HalfOpenIntervals_AllowTouchingBoundaries(int startHour, int startMinute,
        int endHour, int endMinute, bool overlaps)
    {
        Assert.Equal(overlaps, BookingRules.Overlaps(new(10, 0), new(11, 0),
            new(startHour, startMinute), new(endHour, endMinute)));
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Cancelled, true)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Completed, true)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.Cancelled, true)]
    [InlineData(BookingStatus.Completed, BookingStatus.Completed, true)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.Completed, false)]
    [InlineData(BookingStatus.Completed, BookingStatus.Cancelled, false)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.Confirmed, false)]
    [InlineData(BookingStatus.Completed, BookingStatus.Confirmed, false)]
    public void CanChangeStatus_OnlyAllowedTransitionsAndIdempotentRepeatsSucceed(BookingStatus current, BookingStatus target, bool allowed)
    {
        Assert.Equal(allowed, BookingRules.CanChangeStatus(current, target));
    }

    [Fact]
    public void OccupiedSlot_DuringPreviousNightShift_IsExcluded()
    {
        var previous = Shift();
        previous.StartTime = new(20, 0);
        previous.EndTime = new(4, 0);
        previous.EndDayOffset = 1;
        var slots = AvailabilityCalculator.Calculate(60, new(true, new(0, 0), new(6, 0)), null, previous);

        var available = BookingRules.ExcludeOccupiedSlots(slots,
            [new Booking { StartTime = new(1, 0), EndTime = new(2, 0) }]);

        Assert.Equal(4, available.Count);
        Assert.Contains(new AvailableSlot(new(0, 0), new(1, 0)), available);
        Assert.Contains(new AvailableSlot(new(2, 0), new(3, 0)), available);
        Assert.DoesNotContain(available, slot => slot.StartTime == new TimeOnly(0, 30));
    }

    [Fact]
    public void BookingCandidates_DoNotIncludeBreakOrOutsideHours()
    {
        var shift = Shift();
        shift.BreakStartTime = new(13, 0);
        shift.BreakEndTime = new(14, 0);
        var slots = AvailabilityCalculator.Calculate(60, new(true, new(10, 0), new(20, 0)), shift, null);

        Assert.DoesNotContain(slots, slot => slot.StartTime == new TimeOnly(12, 30));
        Assert.DoesNotContain(slots, slot => slot.StartTime == new TimeOnly(19, 30));
        Assert.Contains(new AvailableSlot(new(12, 0), new(13, 0)), slots);
    }

    private static WorkSchedule Shift() => new()
    {
        IsWorkingDay = true, StartTime = new(10, 0), EndTime = new(20, 0), EndDayOffset = 0
    };
}
