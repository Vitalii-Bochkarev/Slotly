using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Authentication;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Authentication;

/// <summary>Параметры одноразового Development bootstrap; пароль поступает только из внешней конфигурации.</summary>
public sealed class AdministratorBootstrapOptions
{
    public bool Enabled { get; set; }
    public string? Login { get; set; }
    public string? Password { get; set; }
}

/// <summary>Создаёт первого администратора, не изменяя существующие аккаунты и не повышая их права.</summary>
public sealed class AdministratorBootstrap(SlotlyDbContext context, UserAccountService accounts)
{
    /// <summary>Блокировка действует только на эту транзакцию и сериализует bootstrap разных экземпляров API.</summary>
    public async Task<bool> RunAsync(bool isDevelopment, AdministratorBootstrapOptions options, CancellationToken cancellationToken)
    {
        if (!isDevelopment || !options.Enabled) return false;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        // ReadCommitted после ожидания advisory lock увидит User, созданного первым процессом.
        // Не используем HasData: ни пароль, ни изменяемый хеш не должны попасть в миграцию.
        await context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(752419301)", cancellationToken);
        if (await context.Users.AnyAsync(cancellationToken)) return false;
        var error = UserRules.ValidateLogin(options.Login) ?? UserRules.ValidatePassword(options.Password);
        if (error is not null)
            throw new InvalidOperationException($"AdministratorBootstrap: {error}");
        var result = await accounts.CreateAsync(options.Login, options.Password, UserRole.Administrator, null, cancellationToken);
        if (result.User is null) throw new InvalidOperationException("AdministratorBootstrap: не удалось создать первую учётную запись.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
