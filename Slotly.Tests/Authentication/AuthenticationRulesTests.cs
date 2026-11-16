using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Slotly.Api.Authentication;
using Slotly.Domain.Authentication;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Authentication;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Tests.Authentication;

/// <summary>Чистые правила учётной записи, настройки JWT и безопасные пути без базы данных.</summary>
public sealed class AuthenticationRulesTests
{
    /// <summary>Нормализация одинаково обрабатывает регистр, Unicode и пробелы по краям.</summary>
    [Theory]
    [InlineData("  master.one  ", "MASTER.ONE")]
    [InlineData("Ａdmin", "ADMIN")]
    [InlineData("Мастер", "МАСТЕР")]
    public void Login_NormalizesConsistently(string login, string expected) => Assert.Equal(expected, UserRules.NormalizeLogin(login));

    /// <summary>Неверный логин отклоняется до обращения к БД.</summary>
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("ab")] [InlineData("user name")] [InlineData("user\nname")]
    public void InvalidLogin_IsRejected(string? login) => Assert.NotNull(UserRules.ValidateLogin(login));

    /// <summary>Граничные длины пароля проверяются без удаления пробелов.</summary>
    [Theory]
    [InlineData(0, false)] [InlineData(11, false)] [InlineData(12, true)] [InlineData(128, true)] [InlineData(129, false)]
    public void Password_HasExplicitLengthBounds(int length, bool valid) =>
        Assert.Equal(valid, UserRules.ValidatePassword(new string(' ', length)) is null);

    /// <summary>Роль согласуется с обязательностью или отсутствием MasterId.</summary>
    [Theory]
    [InlineData(UserRole.Administrator, null, true)] [InlineData(UserRole.Administrator, 1, false)]
    [InlineData(UserRole.Master, 1, true)] [InlineData(UserRole.Master, null, false)]
    [InlineData(UserRole.Master, 0, false)] [InlineData((UserRole)99, null, false)]
    public void Role_RequiresCorrectMasterLink(UserRole role, int? masterId, bool valid) =>
        Assert.Equal(valid, UserRules.ValidateRole(role, masterId) is null);

    /// <summary>Соль меняет хеш, а пробелы пароля остаются значимыми.</summary>
    [Fact]
    public void PasswordHasher_UsesSaltAndDoesNotTrimPassword()
    {
        var hasher = new PasswordHasher<User>();
        var user = new User();
        const string password = "  synthetic password  ";
        var first = hasher.HashPassword(user, password);
        Assert.NotEqual(first, hasher.HashPassword(user, password));
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(user, first, password));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, first, password.Trim()));
    }

    /// <summary>Сообщения валидации JWT не включают секретные значения.</summary>
    [Theory]
    [InlineData("key")] [InlineData("issuer")] [InlineData("audience")] [InlineData("lifetime")]
    [InlineData("shortKey")] [InlineData("missingKey")]
    public void JwtConfiguration_RejectsInvalidSettingsWithoutLeakingValues(string setting)
    {
        var options = ValidSettings();
        switch (setting)
        {
            case "key": options.SigningKeyBase64 = "sensitive-invalid-value"; break;
            case "missingKey": options.SigningKeyBase64 = ""; break;
            case "shortKey": options.SigningKeyBase64 = Convert.ToBase64String(new byte[31]); break;
            case "issuer": options.Issuer = " "; break;
            case "audience": options.Audience = ""; break;
            case "lifetime": options.LifetimeMinutes = 121; break;
        }
        var result = new JwtSettingsValidator().Validate(null, options);
        Assert.True(result.Failed);
        Assert.DoesNotContain("sensitive-invalid-value", result.FailureMessage!);
        Assert.StartsWith("Jwt:", result.Failures!.First());
    }

    /// <summary>Документированные границы срока JWT принимаются.</summary>
    [Theory]
    [InlineData(1)] [InlineData(30)] [InlineData(120)]
    public void JwtConfiguration_AcceptsDocumentedBounds(int minutes)
    {
        var settings = ValidSettings(); settings.LifetimeMinutes = minutes;
        Assert.True(new JwtSettingsValidator().Validate(null, settings).Succeeded);
    }

    /// <summary>Даже неизвестный пользователь проходит затратную проверку хеша.</summary>
    [Fact]
    public async Task UnknownUser_PerformsDummyPasswordVerification()
    {
        await using var context = Context();
        var hasher = new RecordingHasher();
        var dummy = new DummyPasswordHash(hasher);
        var service = new UserAccountService(context, hasher, dummy, TimeProvider.System);
        // Некорректный логин позволяет проверить dummy-путь без SELECT и реальной PostgreSQL.
        Assert.Null(await service.AuthenticateAsync(null, "synthetic-password", CancellationToken.None));
        Assert.Equal(1, hasher.Verifications);
        Assert.Equal(dummy.Value, hasher.LastHash);
    }

    /// <summary>Выключенный bootstrap и Production не обращаются к БД.</summary>
    [Theory]
    [InlineData(false, true)] [InlineData(true, false)]
    public async Task Bootstrap_DisabledOrOutsideDevelopmentDoesNotAccessDatabase(bool development, bool enabled)
    {
        await using var context = Context();
        var hasher = new PasswordHasher<User>();
        var accounts = new UserAccountService(context, hasher, new DummyPasswordHash(hasher), TimeProvider.System);
        Assert.False(await new AdministratorBootstrap(context, accounts).RunAsync(development,
            new AdministratorBootstrapOptions { Enabled = enabled }, CancellationToken.None));
    }

    /// <summary>Защита сервиса не зависит от атрибутов контроллера.</summary>
    [Fact]
    public async Task DirectBookingCalls_WithoutActorFailClosedBeforeDatabase()
    {
        await using var context = Context();
        var service = new BookingService(context, new AvailabilityService(context), TimeProvider.System, TimeZoneInfo.Utc);
        Assert.False((await Assert.ThrowsAsync<BookingAccessException>(() => service.GetByIdAsync(1, CancellationToken.None))).Authenticated);
        await Assert.ThrowsAsync<BookingAccessException>(() => service.GetPageAsync(new(null, null, null, 1, 20), CancellationToken.None));
        await Assert.ThrowsAsync<BookingAccessException>(() => service.ChangeStatusAsync(1, BookingStatus.Cancelled, CancellationToken.None));
    }

    private static SlotlyDbContext Context() => new(new DbContextOptionsBuilder<SlotlyDbContext>().UseNpgsql().Options);
    private static JwtSettings ValidSettings() => new() { Issuer = "test", Audience = "test-api",
        SigningKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) };
    private sealed class RecordingHasher : IPasswordHasher<User>
    {
        public int Verifications { get; private set; }
        public string? LastHash { get; private set; }
        public string HashPassword(User user, string password) => "dummy-hash";
        public PasswordVerificationResult VerifyHashedPassword(User user, string hashedPassword, string providedPassword)
        { Verifications++; LastHash = hashedPassword; return PasswordVerificationResult.Failed; }
    }
}
