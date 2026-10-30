using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slotly.Api.Controllers;
using Slotly.Api.Dtos;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Scheduling;

public class SalonSchedulesControllerTests
{
    [Theory]
    [InlineData("7")]
    [InlineData("-1")]
    [InlineData("Unknown")]
    public async Task WeeklyEndpoints_InvalidDay_ReturnBadRequestWithoutDatabaseAccessAsync(string day)
    {
        await using var context = CreateContext();
        var controller = new SalonSchedulesController(context);

        Assert.IsType<BadRequestObjectResult>(await controller.PutScheduleAsync(day,
            new SalonScheduleRequest { IsWorkingDay = false }, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.DeleteScheduleAsync(day, CancellationToken.None));
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("19.10.2026")]
    [InlineData("2026-1-1")]
    public async Task DatedEndpoints_InvalidDate_ReturnBadRequestWithoutDatabaseAccessAsync(string date)
    {
        await using var context = CreateContext();
        var controller = new SalonSchedulesController(context);

        Assert.IsType<BadRequestObjectResult>(await controller.PutExceptionAsync(date,
            new SalonScheduleRequest { IsWorkingDay = false }, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.DeleteExceptionAsync(date, CancellationToken.None));
        var effectiveResult = await controller.GetEffectiveScheduleAsync(date, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(effectiveResult.Result);
    }

    [Fact]
    public async Task PutEndpoints_MissingWorkingDayFlag_ReturnBadRequestWithoutDatabaseAccessAsync()
    {
        await using var context = CreateContext();
        var controller = new SalonSchedulesController(context);
        var request = new SalonScheduleRequest();

        Assert.IsType<BadRequestObjectResult>(await controller.PutScheduleAsync("Monday", request, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.PutExceptionAsync("2026-10-19", request, CancellationToken.None));
    }

    [Fact]
    public async Task PutEndpoints_OvernightHours_ReturnBadRequestWithoutDatabaseAccessAsync()
    {
        await using var context = CreateContext();
        var controller = new SalonSchedulesController(context);
        var request = new SalonScheduleRequest
        {
            IsWorkingDay = true,
            StartTime = new TimeOnly(20, 0),
            EndTime = new TimeOnly(4, 0)
        };

        Assert.IsType<BadRequestObjectResult>(await controller.PutScheduleAsync("Monday", request, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.PutExceptionAsync("2026-10-19", request, CancellationToken.None));
    }

    [Fact]
    public void Request_EndDayOffset_IsRejectedRatherThanIgnored()
    {
        const string json = """{"isWorkingDay":true,"startTime":"10:00","endTime":"20:00","endDayOffset":1}""";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SalonScheduleRequest>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static SlotlyDbContext CreateContext() => new(
        new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
}
