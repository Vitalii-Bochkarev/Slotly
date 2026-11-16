using Slotly.Domain.Entities;
using Slotly.Infrastructure.Authentication;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Api.Authentication;

/// <summary>Получает субъект только из серверного HttpContext, а актуальные права — из БД.</summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor, SlotlyDbContext context) : ICurrentUser
{
    /// <summary>Повторная проверка защищает и прямое обращение к BookingService в рамках запроса.</summary>
    public Task<User?> GetAsync(CancellationToken cancellationToken) =>
        UserTokenValidation.FindAsync(context, accessor.HttpContext?.User, cancellationToken);
}

/// <summary>Политики описывают разрешённые операции; владение записью дополнительно проверяет сервис.</summary>
public static class AccessPolicies
{
    public const string Administrator = "Administrator";
    public const string BookingStaff = "BookingStaff";
}
