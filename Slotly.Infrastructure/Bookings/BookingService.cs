using System.Data;
using Microsoft.Extensions.Options;
using Slotly.Infrastructure.Telegram;
using Slotly.Contracts;
using Slotly.Infrastructure.Messaging;
using Slotly.Infrastructure.Authentication;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Domain.Bookings;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Bookings;

/// <summary>Создание и смена статуса записей. Конечную защиту от пересечений обеспечивает PostgreSQL.</summary>
public sealed class BookingService(SlotlyDbContext dbContext, AvailabilityService availabilityService,
    TimeProvider timeProvider, TimeZoneInfo salonTimeZone, ICurrentUser? currentUser = null, BookingEventDispatcher? events = null,
    IOptions<TelegramOptions>? telegram = null) : IBookingService
{
    /// <summary>Повторно проверяет доступность и сохраняет неизменяемые границы выбранной услуги.</summary>
    public async Task<BookingResult> CreateAsync(CreateBookingCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.MasterId <= 0 || command.ServiceId <= 0)
            return new(BookingResultStatus.BadRequest, "Идентификаторы мастера и услуги должны быть положительными.");
        var error = BookingRules.ValidateClient(command.ClientName, command.ClientPhone)
            ?? BookingRules.ValidateStart(command.Date, command.StartTime, timeProvider.GetUtcNow(), salonTimeZone);
        if (error is not null)
            return new(BookingResultStatus.BadRequest, error);

        Booking? booking = null;
        string? telegramLink = null;
        TelegramLinkToken? linkToken = null;
        try
        {
            // 40001 и 40P01 могут прийти не только при INSERT, но и при чтении/COMMIT. Поэтому try охватывает
            // всю транзакцию, включая её открытие: при отказе BeginTransaction объекта для отката ещё нет.
            // RepeatableRead даёт снимок графика; от двойного INSERT защищает именно GiST constraint.
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var availability = await availabilityService.GetAvailabilityAsync(command.MasterId, command.ServiceId,
                command.Date, cancellationToken);
            if (availability.Status == AvailabilityStatus.NotFound)
                return new(BookingResultStatus.NotFound, availability.Message);
            if (availability.Status == AvailabilityStatus.Conflict)
                return new(BookingResultStatus.Conflict, availability.Message);

            var slot = availability.Slots!.SingleOrDefault(slot => slot.StartTime == command.StartTime);
            if (slot is null)
                return new(BookingResultStatus.Conflict, "Выбранное время недоступно. Обновите список свободных слотов.");
            if (BookingRules.ValidateTimeRange(command.Date, slot, salonTimeZone) is { } rangeError)
                return new(BookingResultStatus.Conflict, rangeError);

            var now = timeProvider.GetUtcNow();
            if (BookingRules.ValidateStart(command.Date, command.StartTime, now, salonTimeZone) is { } timeError)
                return new(BookingResultStatus.BadRequest, timeError);
            booking = BookingRules.Create(command.MasterId, command.ServiceId, command.ClientName,
                command.ClientPhone, command.Date, slot, now);
            dbContext.Bookings.Add(booking);
            if (telegram?.Value is { Enabled: true } options)
            {
                (telegramLink, linkToken) = TelegramToken.Issue(booking, now, options);
                dbContext.TelegramLinkTokens.Add(linkToken);
            }
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (IsExpectedBookingConflict(exception))
        {
            // К этому моменту await using уже освободил транзакцию. Npgsql.DisposeAsync откатывает
            // только ещё активную транзакцию без токена отменённого HTTP-запроса. После 40001 при COMMIT
            // сервер мог уже завершить её: дополнительный RollbackAsync тогда бросил бы InvalidOperationException.
            if (linkToken is not null)
                dbContext.Entry(linkToken).State = EntityState.Detached;
            if (booking is not null)
                dbContext.Entry(booking).State = EntityState.Detached;

            // Одновременная отмена запроса важнее ответа 409. OperationCanceledException не входит
            // в фильтр catch; а здесь проверяется гонка отмены с уже полученной ошибкой PostgreSQL.
            cancellationToken.ThrowIfCancellationRequested();
            // Два GiST INSERT могут взаимно ждать проверки чужих ещё не завершённых строк: PostgreSQL
            // тогда выбирает жертву deadlock (40P01), хотя уникальность времени остаётся защищена.
            // Не повторяем один INSERT в прежнем снимке. Повторный запрос должен заново проверить всю доступность.
            // DETAIL ограничения не возвращаем: он может содержать данные конфликтующих строк.
            return new(BookingResultStatus.Conflict, "Время уже занято или данные изменились. Обновите свободные слоты и повторите запрос.");
        }
        // await using завершён: ни соединение с RabbitMQ, ни confirm не удерживают транзакцию PostgreSQL.
        if (events is not null)
            await events.PublishAfterCommitAsync(new BookingCreated(Guid.NewGuid(), timeProvider.GetUtcNow().ToUniversalTime(),
                booking!.Id, booking.MasterId, booking.ServiceId));
        return new(BookingResultStatus.Success, Booking: booking, TelegramLink: telegramLink);
    }

    /// <summary>Возвращает только доступную пользователю запись; чужой идентификатор скрывается как отсутствующий.</summary>
    public async Task<Booking?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        var actor = await RequireActorAsync(cancellationToken);
        return await AccessibleBookings(actor).SingleOrDefaultAsync(booking => booking.Id == id, cancellationToken);
    }

    private async Task<User> RequireActorAsync(CancellationToken cancellationToken)
    {
        var actor = currentUser is null ? null : await currentUser.GetAsync(cancellationToken);
        if (actor is null) throw new BookingAccessException(false);
        if (actor.Role is not (UserRole.Administrator or UserRole.Master) || actor.Role == UserRole.Master && actor.MasterId is null)
            throw new BookingAccessException(true);
        return actor;
    }

    private IQueryable<Booking> AccessibleBookings(User actor) => actor.Role == UserRole.Administrator
        ? dbContext.Bookings.AsNoTracking()
        : dbContext.Bookings.AsNoTracking().Where(booking => booking.MasterId == actor.MasterId);

    /// <summary>Получает страницу без имени и телефона. Число и элементы страницы читаются из одного снимка.</summary>
    public async Task<BookingPage> GetPageAsync(BookingQuery query, CancellationToken cancellationToken)
    {
        var actor = await RequireActorAsync(cancellationToken);
        if (actor.Role == UserRole.Master && query.MasterId is not null && query.MasterId != actor.MasterId)
            throw new BookingAccessException(true);
        if (query.Validate() is { } error)
            throw new ArgumentException(error, nameof(query));
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var filtered = query.ApplyFilters(AccessibleBookings(actor));
        var totalCount = await filtered.CountAsync(cancellationToken);
        var items = await query.ApplyPagination(filtered)
            .Select(booking => new BookingListItem(booking.Id, booking.MasterId, booking.ServiceId,
                booking.Date, booking.StartTime, booking.EndTime, booking.Status))
            .ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new BookingPage(query.Page, query.PageSize, totalCount, items);
    }

    /// <summary>Атомарно отменяет или завершает подтверждённую запись; повтор возвращает тот же итоговый статус.</summary>
    public async Task<BookingResult> ChangeStatusAsync(int id, BookingStatus target, CancellationToken cancellationToken)
    {
        var actor = await RequireActorAsync(cancellationToken);
        if (target == BookingStatus.Completed && actor.Role != UserRole.Administrator)
            throw new BookingAccessException(true);
        if (target is not (BookingStatus.Cancelled or BookingStatus.Completed))
            return new(BookingResultStatus.BadRequest, "Недопустимый целевой статус записи.");

        // Условный UPDATE предотвращает гонку cancel/complete: только один запрос изменит Confirmed.
        // Completed остаётся в предикате exclusion constraint, Cancelled освобождает интервал после UPDATE.
        // Предикат владельца входит в сам UPDATE: чужая запись не меняется даже при прямом вызове сервиса.
        var snapshot = await GetByIdAsync(id, cancellationToken);
        if (snapshot is null)
            return new(BookingResultStatus.NotFound, "Запись не найдена.");
        var changed = await AccessibleBookings(actor).Where(booking => booking.Id == id && booking.Status == BookingStatus.Confirmed)
            .ExecuteUpdateAsync(setters => setters.SetProperty(booking => booking.Status, target), cancellationToken);
        if (changed == 1)
        {
            // ExecuteUpdate завершил собственную транзакцию. Только победитель условного UPDATE выпускает факт.
            snapshot.Status = target;
            if (events is not null)
            {
                var eventId = Guid.NewGuid();
                var occurred = timeProvider.GetUtcNow().ToUniversalTime();
                BookingEvent message = target == BookingStatus.Cancelled
                    ? new BookingCancelled(eventId, occurred, snapshot.Id, snapshot.MasterId, snapshot.ServiceId)
                    : new BookingCompleted(eventId, occurred, snapshot.Id, snapshot.MasterId, snapshot.ServiceId);
                await events.PublishAfterCommitAsync(message);
            }
            return new(BookingResultStatus.Success, Booking: snapshot);
        }
        var current = await GetByIdAsync(id, cancellationToken);
        if (current is null)
            return new(BookingResultStatus.NotFound, "Запись не найдена.");
        return BookingRules.CanChangeStatus(current.Status, target)
            ? new(BookingResultStatus.Success, Booking: current)
            : new(BookingResultStatus.Conflict, "Нельзя отменить завершённую запись или завершить отменённую.");
    }

    private static bool IsExpectedBookingConflict(Exception exception)
    {
        // SaveChanges может обернуть серверную ошибку в DbUpdateException. Кроме того, стандартная
        // NpgsqlExecutionStrategy оборачивает transient-ошибку в InvalidOperationException.
        // Для этой обёртки разрешены только ошибки отклонённой конкурентной транзакции: 40001 и 40P01.
        var strategyWrapper = exception is InvalidOperationException;
        var postgres = (strategyWrapper ? exception.InnerException : exception) switch
        {
            PostgresException direct => direct,
            DbUpdateException { InnerException: PostgresException inner } => inner,
            _ => null
        };
        return postgres is not null && (postgres.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
            || !strategyWrapper && postgres.SqlState == PostgresErrorCodes.ExclusionViolation
                && postgres.ConstraintName == "EX_Bookings_MasterTime");
    }
}

/// <summary>Проверенные по формату входные данные создания записи.</summary>
public sealed record CreateBookingCommand(int MasterId, int ServiceId, string ClientName, string ClientPhone,
    DateOnly Date, TimeOnly StartTime);

/// <summary>Состояние выполнения операции без зависимости от HTTP.</summary>
public enum BookingResultStatus { Success, BadRequest, NotFound, Conflict }

/// <summary>Запись либо безопасное сообщение об ошибке.</summary>
public sealed record BookingResult(BookingResultStatus Status, string? Message = null, Booking? Booking = null, string? TelegramLink = null);

/// <summary>Краткая запись без персональных данных клиента.</summary>
public sealed record BookingListItem(int Id, int MasterId, int ServiceId, DateOnly Date,
    TimeOnly StartTime, TimeOnly EndTime, BookingStatus Status);

/// <summary>Страница истории записей без имени и телефона.</summary>
public sealed record BookingPage(int Page, int PageSize, int TotalCount, IReadOnlyList<BookingListItem> Items);
