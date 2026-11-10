using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Availability;
using Slotly.Domain.Bookings;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Bookings;

/// <summary>Проверки локального времени, сетки и подменяемых часов.</summary>
public class BookingTimeTests
{
    private static readonly TimeZoneInfo Barnaul = TimeZoneInfo.FindSystemTimeZoneById("Asia/Barnaul");

    [Fact]
    public void ValidateStart_UsesSalonDateRatherThanServerOrUtcDate()
    {
        var now = new DateTimeOffset(2026, 11, 5, 20, 0, 0, TimeSpan.Zero); // В Барнауле уже 6 ноября, 03:00.
        Assert.NotNull(BookingRules.ValidateStart(new(2026, 11, 6), new(2, 30), now, Barnaul));
        Assert.Null(BookingRules.ValidateStart(new(2026, 11, 6), new(3, 30), now, Barnaul));
        Assert.NotNull(BookingRules.ValidateStart(new(2026, 11, 5), new(23, 30), now, Barnaul));
    }

    [Theory]
    [InlineData(10, 15, 0)]
    [InlineData(10, 0, 1)]
    [InlineData(10, 30, 1)]
    public void ValidateStart_NonGridTime_ReturnsError(int hour, int minute, int second)
    {
        Assert.NotNull(BookingRules.ValidateStart(new(2026, 11, 6), new(hour, minute, second),
            new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero), Barnaul));
    }

    [Fact]
    public void ValidateStart_SubsecondAndExtremeDates_AreRejected()
    {
        var now = new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
        Assert.NotNull(BookingRules.ValidateStart(new(2026, 11, 6), new TimeOnly(10, 0).Add(TimeSpan.FromTicks(1)), now, Barnaul));
        Assert.NotNull(BookingRules.ValidateStart(DateOnly.MinValue, new(10, 0), now, Barnaul));
        Assert.NotNull(BookingRules.ValidateStart(DateOnly.MaxValue, new(10, 0), now, Barnaul));
    }

    [Fact]
    public async Task CreateAsync_PastStart_UsesInjectedTimeProviderAndDoesNotAccessDatabase()
    {
        await using var context = new SlotlyDbContext(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
        var clock = new FixedTimeProvider(new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero));
        var service = new BookingService(context, new AvailabilityService(context), clock, Barnaul);

        var result = await service.CreateAsync(new(1, 1, "Анна", "1234567", new(2026, 11, 6), new(16, 30)), CancellationToken.None);

        Assert.Equal(BookingResultStatus.BadRequest, result.Status); // В салоне 17:00.
        Assert.Contains("прошедшую", result.Message);
    }

    [Theory]
    [InlineData(2026, 3, 8, 2, 30)]
    [InlineData(2026, 11, 1, 1, 30)]
    public void ValidateStart_InvalidOrAmbiguousDstTime_ReturnsError(int year, int month, int day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Assert.NotNull(BookingRules.ValidateStart(new(year, month, day), new(hour, minute),
            new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), zone));
    }

    [Fact]
    public void ValidateTimeRange_DstTransition_IsRejected()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Assert.NotNull(BookingRules.ValidateTimeRange(new(2026, 3, 8), new AvailableSlot(new(1, 30), new(3, 30)), zone));
        Assert.NotNull(BookingRules.ValidateTimeRange(new(2026, 3, 8), new AvailableSlot(new(1, 30), new(2, 30)), zone));
        Assert.Null(BookingRules.ValidateTimeRange(new(2026, 11, 6), new AvailableSlot(new(10, 0), new(11, 0)), Barnaul));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
