using Microsoft.EntityFrameworkCore;
using Slotly.Infrastructure.Persistence;

try
{
    var connection = PostgresConnectionSettings.Require(
        Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"));
    var options = new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql(connection).Options;
    await using var db = new SlotlyDbContext(options);
    // EF Core использует историю миграций. Этот процесс не запускает API, Worker и bootstrap.
    await db.Database.MigrateAsync();
    Console.WriteLine("Slotly database migrations are up to date.");
    return 0;
}
catch (Exception error)
{
    // Не выводим текст исключения и строку подключения в журнал контейнера.
    Console.Error.WriteLine($"Slotly database migration failed. ErrorType={error.GetType().Name}");
    return 1;
}
