using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;

namespace Slotly.Api.Authentication;

/// <summary>Выдаёт короткоживущий JWT; токен не содержит логина, пароля и клиентских данных.</summary>
public sealed class JwtTokenService(IOptions<JwtSettings> options, TimeProvider clock)
{
    /// <summary>Подписывает минимальные claims; master_id — снимок связи для отзыва устаревших прав.</summary>
    public LoginResponse Create(User user)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(settings.LifetimeMinutes);
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString(CultureInfo.InvariantCulture)), new("jti", Guid.NewGuid().ToString("N")),
            new("iat", now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("role", user.Role.ToString())
        };
        if (user.MasterId is { } masterId) claims.Add(new("master_id", masterId.ToString(CultureInfo.InvariantCulture)));
        var token = new JwtSecurityToken(settings.Issuer, settings.Audience, claims, now.UtcDateTime, expires.UtcDateTime,
            new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(settings.SigningKeyBase64)), SecurityAlgorithms.HmacSha256));
        return new(new JwtSecurityTokenHandler().WriteToken(token), "Bearer", expires, UserResponse.From(user));
    }
}
