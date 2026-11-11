using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slotly.Api.Controllers;
using Slotly.Api.Dtos;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Api;

/// <summary>Регрессия числового переполнения цены: ошибка определяется до обращения к PostgreSQL.</summary>
public class ServicePriceValidationTests
{
    [Fact]
    public async Task Create_PriceExceedsDatabasePrecision_Returns400WithoutDatabase()
    {
        await using var context = Context();
        var result = await new ServicesController(context).Create(Request());
        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task Update_PriceExceedsDatabasePrecision_Returns400WithoutDatabase()
    {
        await using var context = Context();
        var result = await new ServicesController(context).Update(1, Request());
        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    private static ServiceRequest Request() => new() { Name = "Тестовая услуга", DurationMinutes = 60, Price = 10_000_000_000m };
    private static SlotlyDbContext Context() => new(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
}
