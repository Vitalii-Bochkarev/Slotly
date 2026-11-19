using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Controllers;
using Slotly.Api.Dtos;

namespace Slotly.Tests.Api;

/// <summary>Текущая дата салона вычисляется через его зону, а не по календарю UTC или клиента.</summary>
public sealed class SalonInfoControllerTests
{
    /// <summary>В Барнауле уже следующий день, когда календарь UTC ещё показывает предыдущую дату.</summary>
    [Fact]
    public void Get_UsesSalonDateAtUtcDayBoundary()
    {
        var controller = new SalonInfoController(TimeZoneInfo.FindSystemTimeZoneById("Asia/Barnaul"), new FixedClock());
        var response = Assert.IsType<SalonInfoResponse>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value);
        Assert.Equal("Asia/Barnaul", response.TimeZoneId);
        Assert.Equal(new DateOnly(2030, 1, 2), response.Today);
    }
    /// <summary>Windows ID преобразуется в поддерживаемый браузерами IANA ID.</summary>
    [Fact]
    public void Get_ConvertsWindowsTimeZoneToIana()
    {
        var controller = new SalonInfoController(TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"), new FixedClock());
        var response = Assert.IsType<SalonInfoResponse>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value);
        Assert.True(TimeZoneInfo.TryConvertIanaIdToWindowsId(response.TimeZoneId, out _));
        Assert.Equal(new DateOnly(2030, 1, 2), response.Today);
    }
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2030, 1, 1, 20, 0, 0, TimeSpan.Zero);
    }
}
