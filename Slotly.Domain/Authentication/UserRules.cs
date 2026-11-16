using System.Text;
using Slotly.Domain.Entities;

namespace Slotly.Domain.Authentication;

/// <summary>Общая политика логина, пароля и связи учётной записи с сотрудником.</summary>
public static class UserRules
{
    /// <summary>Нормализует только логин: пробелы по краям, Unicode FormKC и регистр.</summary>
    public static string NormalizeLogin(string login) => login.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    /// <summary>Проверяет логин до нормализации и длину результата для ограничения БД.</summary>
    public static string? ValidateLogin(string? login)
    {
        if (string.IsNullOrWhiteSpace(login) || login.Trim().Length is < 3 or > 64
            || login.Any(char.IsControl) || login.Trim().Any(char.IsWhiteSpace))
            return "Логин должен содержать от 3 до 64 символов без пробелов и управляющих символов.";
        try { return NormalizeLogin(login).Length is < 3 or > 64 ? "Нормализованный логин должен содержать от 3 до 64 символов." : null; }
        catch (ArgumentException) { return "Логин содержит некорректные символы Unicode."; }
    }

    /// <summary>Пароль проверяется без Trim и Unicode-нормализации: каждый символ значим.</summary>
    public static string? ValidatePassword(string? password) => password is null || password.Length is < 12 or > 128
        ? "Пароль должен содержать от 12 до 128 символов." : null;

    /// <summary>Мастеру нужна связь с сотрудником, администратору она запрещена.</summary>
    public static string? ValidateRole(UserRole role, int? masterId) => role switch
    {
        UserRole.Administrator when masterId is null => null,
        UserRole.Master when masterId is > 0 => null,
        _ => "Укажите роль Administrator без MasterId или роль Master с положительным MasterId."
    };
}
