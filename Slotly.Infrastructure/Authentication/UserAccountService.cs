using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotly.Domain.Authentication;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Authentication;

/// <summary>Фиктивный хеш вычисляется один раз, а проверяется и для неизвестного логина.</summary>
public sealed class DummyPasswordHash(IPasswordHasher<User> hasher)
{
    public string Value { get; } = hasher.HashPassword(new User(), Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
}

/// <summary>Результат создания без выдачи пароля и его хеша наружу.</summary>
public sealed record UserCreationResult(User? User, string? Error = null, bool Conflict = false);

/// <summary>Создание аккаунта и проверка паролей стандартным PasswordHasher без полной схемы Identity.</summary>
public sealed class UserAccountService(SlotlyDbContext context, IPasswordHasher<User> hasher, DummyPasswordHash dummyHash, TimeProvider clock)
{
    /// <summary>Проверяет пароль одинаковым алгоритмом для существующего и неизвестного пользователя.</summary>
    public async Task<User?> AuthenticateAsync(string? login, string? password, CancellationToken cancellationToken)
    {
        var normalized = UserRules.ValidateLogin(login) is null ? UserRules.NormalizeLogin(login!) : null;
        var user = normalized is null ? null : await context.Users.AsNoTracking()
            .SingleOrDefaultAsync(user => user.NormalizedLogin == normalized, cancellationToken);
        // Ограничение размера пароля не позволяет послать PasswordHasher неограниченную строку.
        var validLength = UserRules.ValidatePassword(password) is null;
        var result = hasher.VerifyHashedPassword(user ?? new User(), user?.PasswordHash ?? dummyHash.Value,
            validLength ? password! : string.Empty);
        if (!validLength || user is null || !user.IsActive || result == PasswordVerificationResult.Failed)
            return null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            // Compare-and-swap не перезапишет пароль, параллельно обновлённый другим запросом.
            var replacement = hasher.HashPassword(user, password!);
            var changed = await context.Users.Where(item => item.Id == user.Id && item.PasswordHash == user.PasswordHash)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.PasswordHash, replacement), cancellationToken);
            if (changed == 0) return null;
        }
        return user;
    }

    /// <summary>Создаёт пользователя; ограничения БД разрешают гонку между предварительной проверкой и INSERT.</summary>
    public async Task<UserCreationResult> CreateAsync(string? login, string? password, UserRole role, int? masterId, CancellationToken cancellationToken)
    {
        var error = UserRules.ValidateLogin(login) ?? UserRules.ValidatePassword(password) ?? UserRules.ValidateRole(role, masterId);
        if (error is not null) return new(null, error);
        if (masterId is not null && !await context.Masters.AnyAsync(master => master.Id == masterId, cancellationToken))
            return new(null, "Мастер не найден.");
        var user = new User { Login = login!.Trim(), NormalizedLogin = UserRules.NormalizeLogin(login), Role = role,
            MasterId = masterId, IsActive = true, CreatedAtUtc = clock.GetUtcNow() };
        user.PasswordHash = hasher.HashPassword(user, password!);
        context.Users.Add(user);
        try { await context.SaveChangesAsync(cancellationToken); return new(user); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres
            && (postgres.SqlState == PostgresErrorCodes.UniqueViolation
                && postgres.ConstraintName is "IX_Users_NormalizedLogin" or "IX_Users_MasterId"
                || postgres.SqlState == PostgresErrorCodes.ForeignKeyViolation && postgres.ConstraintName == "FK_Users_Masters_MasterId"))
        {
            context.Entry(user).State = EntityState.Detached;
            cancellationToken.ThrowIfCancellationRequested();
            return new(null, "Логин или мастер уже связан с учётной записью, либо мастер больше не существует.", true);
        }
    }
}
