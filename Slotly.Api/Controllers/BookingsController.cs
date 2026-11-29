using Microsoft.AspNetCore.Authorization;
using Slotly.Api.Authentication;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Bookings;

namespace Slotly.Api.Controllers;

/// <summary>Публичное создание записи и защищённое управление с проверкой владельца в сервисе.</summary>
[Authorize(Policy = AccessPolicies.BookingStaff)]
[ApiController]
[Route("api/bookings")]
[Tags("Бронирования")]
public sealed class BookingsController(IBookingService bookingService) : ControllerBase
{
    /// <summary>Создать подтверждённую запись, повторно проверив график и занятость времени.</summary>
    /// <remarks>201 возвращает запись и Location. 400 означает неверные данные или прошедшее время,
    /// 404 — отсутствие мастера или услуги, 409 — недоступный интервал либо конкурентный конфликт.
    /// Окончание вычисляет сервер. Location ведёт на защищённый endpoint чтения записи.</remarks>
    [AllowAnonymous]
    [HttpPost]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingResponse>> CreateAsync(BookingRequest request, CancellationToken cancellationToken)
    {
        if (!TryParseDate(request.Date, out var date))
            return BadRequest(new { message = "Укажите существующую дату в формате ГГГГ-ММ-ДД." });
        if (!TimeOnly.TryParseExact(request.StartTime, ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
            return BadRequest(new { message = "Укажите время начала в формате ЧЧ:ММ или ЧЧ:ММ:СС." });
        var result = await bookingService.CreateAsync(new CreateBookingCommand(request.MasterId, request.ServiceId,
            request.ClientName ?? string.Empty, request.ClientPhone ?? string.Empty, date, start), cancellationToken);
        if (result.Status != BookingResultStatus.Success)
            return ToError(result);
        if (result.TelegramLink is not null) Response.Headers.CacheControl = "no-store";
        var response = ToResponse(result.Booking!) with { TelegramLink = result.TelegramLink };
        return CreatedAtRoute("GetBookingById", new { id = response.Id }, response);
    }

    /// <summary>Получить запись по идентификатору, включая данные клиента.</summary>
    [HttpGet("{id:int}", Name = "GetBookingById")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookingResponse>> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return BadRequest(new { message = "Идентификатор записи должен быть положительным." });
        var booking = await bookingService.GetByIdAsync(id, cancellationToken);
        return booking is null ? NotFound(new { message = "Запись не найдена." }) : Ok(ToResponse(booking));
    }

    /// <summary>Получить список с фильтрами и пагинацией, без имени и телефона клиента.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(BookingPageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<BookingPageResponse>> GetPageAsync([FromQuery] int? masterId,
        [FromQuery] string? date, [FromQuery] string? status, CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        DateOnly? parsedDate = null;
        BookingStatus? parsedStatus = null;
        if (date is not null)
        {
            if (!TryParseDate(date, out var value))
                return BadRequest(new { message = "Укажите дату фильтра в формате ГГГГ-ММ-ДД." });
            parsedDate = value;
        }
        if (status is not null)
        {
            if (!Enum.TryParse<BookingStatus>(status, true, out var value) || !Enum.IsDefined(value))
                return BadRequest(new { message = "Неизвестный статус. Используйте Confirmed, Cancelled или Completed." });
            parsedStatus = value;
        }
        var query = new BookingQuery(masterId, parsedDate, parsedStatus, page, pageSize);
        if (query.Validate() is { } error)
            return BadRequest(new { message = error });
        var result = await bookingService.GetPageAsync(query, cancellationToken);
        return Ok(new BookingPageResponse(result.Page, result.PageSize, result.TotalCount,
            result.Items.Select(item => new BookingListItemResponse(item.Id, item.MasterId, item.ServiceId,
                item.Date, item.StartTime, item.EndTime, item.Status)).ToList()));
    }

    /// <summary>Отменить запись без удаления истории. Повторная отмена возвращает 200, завершённая запись — 409.</summary>
    [HttpPatch("{id:int}/cancel")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public Task<ActionResult<BookingResponse>> CancelAsync(int id, CancellationToken cancellationToken) =>
        ChangeStatusAsync(id, BookingStatus.Cancelled, cancellationToken);

    /// <summary>Завершить запись. Повторное завершение возвращает 200, отменённая запись — 409.</summary>
    [Authorize(Policy = AccessPolicies.Administrator)]
    [HttpPatch("{id:int}/complete")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public Task<ActionResult<BookingResponse>> CompleteAsync(int id, CancellationToken cancellationToken) =>
        ChangeStatusAsync(id, BookingStatus.Completed, cancellationToken);

    private async Task<ActionResult<BookingResponse>> ChangeStatusAsync(int id, BookingStatus target, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return BadRequest(new { message = "Идентификатор записи должен быть положительным." });
        var result = await bookingService.ChangeStatusAsync(id, target, cancellationToken);
        return result.Status == BookingResultStatus.Success ? Ok(ToResponse(result.Booking!)) : ToError(result);
    }

    private ObjectResult ToError(BookingResult result) => result.Status switch
    {
        BookingResultStatus.BadRequest => BadRequest(new { message = result.Message }),
        BookingResultStatus.NotFound => NotFound(new { message = result.Message }),
        _ => Conflict(new { message = result.Message })
    };

    private static BookingResponse ToResponse(Booking booking) => new(booking.Id, booking.MasterId, booking.ServiceId,
        booking.ClientName, booking.ClientPhone, booking.Date, booking.StartTime, booking.EndTime, booking.Status, booking.CreatedAtUtc);

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
