using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slotly.Api.Controllers;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Availability;

public class AvailabilityControllerTests
{
    [Theory]
    [InlineData(0, 1, "2026-11-02")]
    [InlineData(-1, 1, "2026-11-02")]
    [InlineData(1, 0, "2026-11-02")]
    [InlineData(1, -1, "2026-11-02")]
    [InlineData(1, 1, null)]
    [InlineData(1, 1, "")]
    [InlineData(1, 1, "2026-02-30")]
    [InlineData(1, 1, "2026-1-1")]
    [InlineData(1, 1, "02.11.2026")]
    [InlineData(1, 1, "10000-01-01")]
    public async Task GetAvailabilityAsync_InvalidParameters_Returns400WithoutDatabaseAccess(int masterId, int serviceId, string? date)
    {
        await using var context = new SlotlyDbContext(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
        var controller = new AvailabilityController(new AvailabilityService(context));

        var response = await controller.GetAvailabilityAsync(masterId, serviceId, date, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(response.Result);
    }
}
