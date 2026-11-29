using Slotly.Domain.Entities;

namespace Slotly.Api.Dtos;

/// <summary>Подробная запись. Содержит персональные данные и доступна только в локальном учебном API.</summary>
public sealed record BookingResponse(int Id, int MasterId, int ServiceId, string ClientName, string ClientPhone,
    DateOnly Date, TimeOnly StartTime, TimeOnly EndTime, BookingStatus Status, DateTimeOffset CreatedAtUtc,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? TelegramLink = null);

/// <summary>Элемент списка без имени и телефона клиента.</summary>
public sealed record BookingListItemResponse(int Id, int MasterId, int ServiceId, DateOnly Date,
    TimeOnly StartTime, TimeOnly EndTime, BookingStatus Status);

/// <summary>Ограниченная страница истории бронирований.</summary>
public sealed record BookingPageResponse(int Page, int PageSize, int TotalCount, IReadOnlyList<BookingListItemResponse> Items);
