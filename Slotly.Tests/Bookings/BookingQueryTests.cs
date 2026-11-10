using Slotly.Domain.Entities;
using Slotly.Infrastructure.Bookings;

namespace Slotly.Tests.Bookings;

/// <summary>Проверки фильтров, стабильной сортировки и безопасной пагинации.</summary>
public class BookingQueryTests
{
    [Theory]
    [InlineData(0, 20)]
    [InlineData(-1, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 100)]
    public void Validate_InvalidPagination_ReturnsError(int page, int size)
    {
        Assert.NotNull(new BookingQuery(Page: page, PageSize: size).Validate());
    }

    [Fact]
    public void Validate_InvalidFilters_ReturnsError()
    {
        Assert.NotNull(new BookingQuery(MasterId: 0).Validate());
        Assert.NotNull(new BookingQuery(Status: (BookingStatus)99).Validate());
        Assert.Null(new BookingQuery().Validate());
    }

    [Fact]
    public void ApplyFilters_CombinesMasterDateAndStatus()
    {
        var date = new DateOnly(2026, 11, 6);
        var rows = new[]
        {
            new Booking { Id = 1, MasterId = 1, Date = date },
            new Booking { Id = 2, MasterId = 2, Date = date },
            new Booking { Id = 3, MasterId = 1, Date = date, Status = BookingStatus.Cancelled },
            new Booking { Id = 4, MasterId = 1, Date = date.AddDays(1) }
        }.AsQueryable();

        var result = new BookingQuery(1, date, BookingStatus.Confirmed).ApplyFilters(rows).ToList();

        Assert.Equal(1, Assert.Single(result).Id);
    }

    [Fact]
    public void ApplyPagination_StableOrderPreventsDuplicateRowsAcrossPages()
    {
        var rows = Enumerable.Range(1, 5).Reverse().Select(id => new Booking
            { Id = id, Date = new(2026, 11, 6), StartTime = new(10, 0) }).AsQueryable();
        var query = new BookingQuery(Page: 2, PageSize: 2);

        Assert.Equal(new[] { 3, 4 }, query.ApplyPagination(query.ApplyFilters(rows)).Select(booking => booking.Id));
        Assert.Empty(new BookingQuery(Page: 4, PageSize: 2).ApplyPagination(query.ApplyFilters(rows)));
    }
}
