using System.Data;
using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Availability;
using Slotly.Domain.Entities;
using Slotly.Domain.Scheduling;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Availability;

public sealed class AvailabilityService(SlotlyDbContext dbContext)
{
    public async Task<AvailabilityResult> GetAvailabilityAsync(int masterId, int serviceId, DateOnly date,
        CancellationToken cancellationToken)
    {
        // Все чтения видят один снимок: параллельное изменение графика не смешивает старые и новые данные.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        var master = await dbContext.Masters.AsNoTracking()
            .SingleOrDefaultAsync(master => master.Id == masterId, cancellationToken);
        if (master is null)
            return new(AvailabilityStatus.NotFound, "Мастер не найден.");

        var service = await dbContext.Services.AsNoTracking()
            .SingleOrDefaultAsync(service => service.Id == serviceId, cancellationToken);
        if (service is null)
            return new(AvailabilityStatus.NotFound, "Услуга не найдена.");

        var providesService = await dbContext.MasterServices.AsNoTracking()
            .AnyAsync(link => link.MasterId == masterId && link.ServiceId == serviceId, cancellationToken);
        if (AvailabilityRules.Validate(master, service, providesService) is { } error)
            return new(AvailabilityStatus.Conflict, error);

        var salonException = await dbContext.SalonScheduleExceptions.AsNoTracking()
            .SingleOrDefaultAsync(exception => exception.Date == date, cancellationToken);
        var salonSchedule = await dbContext.SalonWorkSchedules.AsNoTracking()
            .SingleOrDefaultAsync(schedule => schedule.DayOfWeek == date.DayOfWeek, cancellationToken);
        var salonHours = SalonScheduleRules.GetEffectiveSchedule(date, salonSchedule, salonException);

        var previousDate = date == DateOnly.MinValue ? (DateOnly?)null : date.AddDays(-1);
        var previousDay = previousDate?.DayOfWeek;
        var schedules = await dbContext.WorkSchedules.AsNoTracking()
            .Where(schedule => schedule.MasterId == masterId
                && (schedule.DayOfWeek == date.DayOfWeek || schedule.DayOfWeek == previousDay))
            .ToListAsync(cancellationToken);
        var exceptions = await dbContext.ScheduleExceptions.AsNoTracking()
            .Where(exception => exception.MasterId == masterId
                && (exception.Date == date || exception.Date == previousDate))
            .ToListAsync(cancellationToken);

        var currentShift = AvailabilityRules.GetEffectiveShift(date, schedules, exceptions);
        var previousShift = previousDate is { } previous
            ? AvailabilityRules.GetEffectiveShift(previous, schedules, exceptions)
            : null;

        IReadOnlyList<AvailableSlot> slots;
        try
        {
            slots = AvailabilityCalculator.Calculate(service.DurationMinutes, salonHours, currentShift, previousShift);
        }
        catch (ArgumentException)
        {
            return new(AvailabilityStatus.Conflict, "Сохранённое расписание некорректно. Проверьте часы работы и перерывы.");
        }

        await transaction.CommitAsync(cancellationToken);
        return new(AvailabilityStatus.Success, DurationMinutes: service.DurationMinutes, Slots: slots);
    }

}

public enum AvailabilityStatus
{
    Success,
    NotFound,
    Conflict
}

public sealed record AvailabilityResult(AvailabilityStatus Status, string? Message = null,
    int DurationMinutes = 0, IReadOnlyList<AvailableSlot>? Slots = null);
