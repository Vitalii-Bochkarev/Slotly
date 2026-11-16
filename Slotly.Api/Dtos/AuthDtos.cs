using System.Text.Json.Serialization;
using Slotly.Domain.Entities;

namespace Slotly.Api.Dtos;

/// <summary>Данные входа; пароль используется только при проверке хеша.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LoginRequest(string? Login, string? Password);

/// <summary>Запрос администратора на создание учётной записи.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateUserRequest(string? Login, string? Password,
    [property: JsonConverter(typeof(JsonStringEnumConverter<UserRole>))] UserRole Role, int? MasterId);

/// <summary>Безопасные сведения об учётной записи без пароля и хеша.</summary>
public sealed record UserResponse(int Id, string Login, string Role, bool IsActive, int? MasterId, DateTimeOffset CreatedAtUtc)
{
    /// <summary>Явная проекция исключает случайную сериализацию PasswordHash и навигаций EF.</summary>
    public static UserResponse From(User user) => new(user.Id, user.Login, user.Role.ToString(), user.IsActive, user.MasterId, user.CreatedAtUtc);
}

/// <summary>Токен доступа и безопасные сведения о вошедшем пользователе.</summary>
public sealed record LoginResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAtUtc, UserResponse User);
