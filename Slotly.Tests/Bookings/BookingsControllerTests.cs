using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Controllers;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Bookings;

namespace Slotly.Tests.Bookings;

/// <summary>Проверки HTTP-контракта с подменой границы сервиса, без имитации EF Core.</summary>
public class BookingsControllerTests
{
    [Fact]
    public async Task CreateAsync_Success_Returns201AndNamedLocationRoute()
    {
        var service = new StubBookingService();
        var controller = new BookingsController(service);

        var result = await controller.CreateAsync(Request(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtRouteResult>(result.Result);
        Assert.Equal(201, created.StatusCode);
        Assert.Equal("GetBookingById", created.RouteName);
        Assert.Equal(42, created.RouteValues!["id"]);
        var response = Assert.IsType<BookingResponse>(created.Value);
        Assert.Equal(new TimeOnly(11, 0), response.EndTime);
        Assert.Equal(BookingStatus.Confirmed, response.Status);
        Assert.Equal(new DateOnly(2026, 11, 6), service.Command!.Date);
    }

    [Theory]
    [InlineData(BookingResultStatus.BadRequest, 400)]
    [InlineData(BookingResultStatus.NotFound, 404)]
    [InlineData(BookingResultStatus.Conflict, 409)]
    public async Task CreateAsync_ServiceError_MapsHttpCode(BookingResultStatus status, int expected)
    {
        var service = new StubBookingService { Result = new(status, "Понятная ошибка.") };

        var result = await new BookingsController(service).CreateAsync(Request(), CancellationToken.None);

        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>(result.Result).StatusCode);
    }

    [Theory]
    [InlineData(null, "10:00")]
    [InlineData("2026-02-30", "10:00")]
    [InlineData("06.11.2026", "10:00")]
    [InlineData("2026-11-06", null)]
    [InlineData("2026-11-06", "24:00")]
    [InlineData("2026-11-06", "10:99")]
    public async Task CreateAsync_InvalidFormat_Returns400BeforeServiceCall(string? date, string? start)
    {
        var service = new StubBookingService();
        var request = Request();
        request.Date = date;
        request.StartTime = start;

        var result = await new BookingsController(service).CreateAsync(request, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Null(service.Command);
    }

    [Fact]
    public async Task GetByIdAsync_Missing_Returns404()
    {
        var controller = new BookingsController(new StubBookingService { FindResult = null });
        Assert.IsType<NotFoundObjectResult>((await controller.GetByIdAsync(99, CancellationToken.None)).Result);
    }

    [Fact]
    public async Task GetByIdAsync_Existing_Returns200()
    {
        var controller = new BookingsController(new StubBookingService());
        var result = await controller.GetByIdAsync(42, CancellationToken.None);
        Assert.IsType<BookingResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    [Fact]
    public async Task IdEndpoints_InvalidId_Return400()
    {
        var controller = new BookingsController(new StubBookingService());
        Assert.IsType<BadRequestObjectResult>((await controller.GetByIdAsync(0, CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.CancelAsync(-1, CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.CompleteAsync(0, CancellationToken.None)).Result);
    }

    [Theory]
    [InlineData(false, BookingStatus.Cancelled)]
    [InlineData(true, BookingStatus.Completed)]
    public async Task StatusEndpoints_Return200AndPassTarget(bool complete, BookingStatus target)
    {
        var service = new StubBookingService();
        var controller = new BookingsController(service);

        var result = complete ? await controller.CompleteAsync(42, CancellationToken.None)
            : await controller.CancelAsync(42, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(target, service.Target);
    }

    [Theory]
    [InlineData(BookingResultStatus.Conflict, 409)]
    [InlineData(BookingResultStatus.NotFound, 404)]
    public async Task StatusEndpoints_Error_MapsHttpCode(BookingResultStatus status, int expected)
    {
        var controller = new BookingsController(new StubBookingService { Result = new(status, "Ошибка статуса.") });

        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>((await controller.CancelAsync(42, CancellationToken.None)).Result).StatusCode);
        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>((await controller.CompleteAsync(42, CancellationToken.None)).Result).StatusCode);
    }

    [Theory]
    [InlineData(null, "2026-02-30", null, 1, 20)]
    [InlineData(null, null, "Unknown", 1, 20)]
    [InlineData(null, null, "99", 1, 20)]
    [InlineData(0, null, null, 1, 20)]
    [InlineData(null, null, null, 0, 20)]
    [InlineData(null, null, null, 1, 101)]
    public async Task GetPageAsync_InvalidFilters_Returns400(int? master, string? date, string? status, int page, int size)
    {
        var result = await new BookingsController(new StubBookingService()).GetPageAsync(master, date, status,
            CancellationToken.None, page, size);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task GetPageAsync_ForwardsFiltersAndDoesNotExposePersonalData()
    {
        var service = new StubBookingService();
        var result = await new BookingsController(service).GetPageAsync(1, "2026-11-06", "Completed", CancellationToken.None, 2, 10);

        Assert.Equal(new BookingQuery(1, new(2026, 11, 6), BookingStatus.Completed, 2, 10), service.Query);
        var response = Assert.IsType<BookingPageResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var json = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("clientName", json);
        Assert.DoesNotContain("clientPhone", json);
    }

    [Fact]
    public void Request_ClientCannotSupplyEndStatusOrCreatedTime()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BookingRequest>("""{"status":2}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BookingRequest>("""{"endTime":"11:00"}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static BookingRequest Request() => new()
    {
        MasterId = 1, ServiceId = 1, ClientName = "Анна", ClientPhone = "1234567", Date = "2026-11-06", StartTime = "10:00"
    };

    private sealed class StubBookingService : IBookingService
    {
        private static Booking Booking => new()
        {
            Id = 42, MasterId = 1, ServiceId = 1, ClientName = "Анна", ClientPhone = "1234567",
            Date = new(2026, 11, 6), StartTime = new(10, 0), EndTime = new(11, 0), CreatedAtUtc = DateTimeOffset.UnixEpoch
        };

        public BookingResult Result { get; init; } = new(BookingResultStatus.Success, Booking: Booking);
        public Booking? FindResult { get; init; } = Booking;
        public CreateBookingCommand? Command { get; private set; }
        public BookingStatus? Target { get; private set; }
        public BookingQuery? Query { get; private set; }

        public Task<BookingResult> CreateAsync(CreateBookingCommand command, CancellationToken cancellationToken)
        {
            Command = command;
            return Task.FromResult(Result);
        }

        public Task<Booking?> GetByIdAsync(int id, CancellationToken cancellationToken) => Task.FromResult(FindResult);

        public Task<BookingResult> ChangeStatusAsync(int id, BookingStatus target, CancellationToken cancellationToken)
        {
            Target = target;
            return Task.FromResult(Result);
        }

        public Task<BookingPage> GetPageAsync(BookingQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            return Task.FromResult(new BookingPage(query.Page, query.PageSize, 1,
                [new BookingListItem(42, 1, 1, new(2026, 11, 6), new(10, 0), new(11, 0), BookingStatus.Completed)]));
        }
    }
}
