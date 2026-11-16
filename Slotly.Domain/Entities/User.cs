namespace Slotly.Domain.Entities;

/// <summary>Единственная роль учётной записи; User не является отдельной ролью.</summary>
public enum UserRole { Administrator = 1, Master = 2 }

/// <summary>Учётная запись для входа. Master описывает сотрудника и может существовать без User.</summary>
public sealed class User
{
    public int Id { get; set; }
    public string Login { get; set; } = string.Empty;
    public string NormalizedLogin { get; set; } = string.Empty;
    // Хеш содержит соль и параметры PasswordHasher; исходный пароль не сохраняется.
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public int? MasterId { get; set; }
    public Master? Master { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}
