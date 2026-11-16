using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Infrastructure.Authentication;

/// <summary>Проверенный субъект запроса; HTTP реализация предоставляет claims, но права читаются из БД.</summary>
public interface ICurrentUser
{
    /// <summary>Возвращает актуального активного пользователя либо null для отсутствующего/устаревшего токена.</summary>
    Task<User?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Единая проверка актуальности роли и связи Master как в middleware, так и в сервисе.</summary>
public static class UserTokenValidation
{
    /// <summary>Сверяет снимок прав JWT с БД; идентификатор владельца берётся только из возвращённого User.</summary>
    public static async Task<User?> FindAsync(SlotlyDbContext context, ClaimsPrincipal? principal, CancellationToken cancellationToken)
    {
        if (principal?.Identity?.IsAuthenticated != true
            || !int.TryParse(principal.FindFirst("sub")?.Value, out var id) || id <= 0)
            return null;
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == id, cancellationToken);
        if (user is null || !user.IsActive || !Enum.IsDefined(user.Role)
            || principal.FindFirst("role")?.Value != user.Role.ToString()
            || principal.FindFirst("master_id")?.Value != user.MasterId?.ToString(System.Globalization.CultureInfo.InvariantCulture))
            return null;
        return user;
    }
}

/// <summary>Сервисный отказ доступа, независимый от HTTP; API переводит его в 401 или 403.</summary>
public sealed class BookingAccessException(bool authenticated) : Exception("Недостаточно прав для операции.")
{
    public bool Authenticated { get; } = authenticated;
}
