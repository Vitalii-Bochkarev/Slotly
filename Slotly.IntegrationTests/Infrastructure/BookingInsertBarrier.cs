using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Slotly.IntegrationTests.Infrastructure;

/// <summary>Тестовая синхронизация двух запросов после SELECT доступности и до настоящего INSERT.</summary>
public sealed class BookingInsertBarrier : DbCommandInterceptor
{
    private int arrivals;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Оба HTTP-запроса должны дойти до БД: так проверяется constraint, а не удачный порядок предварительных SELECT.</summary>
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("INSERT INTO \"Bookings\"", StringComparison.Ordinal))
        {
            if (Interlocked.Increment(ref arrivals) == 2)
                ready.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
        return result;
    }
}
