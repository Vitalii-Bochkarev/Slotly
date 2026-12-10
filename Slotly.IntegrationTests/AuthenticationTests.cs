using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Authentication;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Authentication;
using Slotly.Infrastructure.Bookings;
using Slotly.Infrastructure.Persistence;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Настоящие JwtBearer, HTTP, PasswordHasher и ограничения PostgreSQL без поддельной аутентификации.</summary>
[Collection("PostgreSQL")]
[Trait("Category", "PostgreSQL")]
public sealed class AuthenticationTests(PostgresFixture fixture)
{
    /// <summary>Администратор создаёт аккаунт без выдачи хеша и дубликатов логина.</summary>
    [PostgresFact]
    public async Task AdministratorCreatesUser_NormalizationUniquenessAndResponsePrivacy()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var login = "staff-" + Guid.NewGuid().ToString("N");
        using var response = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest("  " + login + "  ", Password(), UserRole.Administrator, null));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.TryGetProperty("password", out _));
        Assert.False(json.RootElement.TryGetProperty("passwordHash", out _));
        var user = (await response.Content.ReadFromJsonAsync<UserResponse>())!;
        Assert.Equal(login, user.Login);
        await using var context = fixture.CreateContext();
        var stored = await context.Users.SingleAsync(item => item.Id == user.Id);
        Assert.Equal(login.ToUpperInvariant(), stored.NormalizedLogin);
        Assert.True(stored.PasswordHash.Length > 40);
        using var duplicate = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(login.ToUpperInvariant(), Password(), UserRole.Administrator, null));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    /// <summary>Уникальный индекс защищает нормализованный логин при гонке INSERT.</summary>
    [PostgresFact]
    public async Task ConcurrentUserCreation_SameNormalizedLoginYieldsOne201AndOne409()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var login = "race-" + Guid.NewGuid().ToString("N");
        var responses = await Task.WhenAll(admin.PostAsJsonAsync("/api/users", new CreateUserRequest(login, Password(), UserRole.Administrator, null)),
            admin.PostAsJsonAsync("/api/users", new CreateUserRequest(login.ToUpperInvariant(), Password(), UserRole.Administrator, null)));
        try
        {
            Assert.Single(responses, item => item.StatusCode == HttpStatusCode.Created);
            Assert.Single(responses, item => item.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    /// <summary>HTTP проверяет пароль и связь роли с существующим мастером.</summary>
    [PostgresFact]
    public async Task UserCreation_ValidatesMasterRelationshipAndPasswordPolicy()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        foreach (var request in new[] {
            new CreateUserRequest(UniqueLogin(), Password(), UserRole.Master, null),
            new CreateUserRequest(UniqueLogin(), Password(), UserRole.Administrator, scenario.MasterId),
            new CreateUserRequest(UniqueLogin(), Password(), UserRole.Master, int.MaxValue),
            new CreateUserRequest(UniqueLogin(), "short", UserRole.Administrator, null),
            new CreateUserRequest(UniqueLogin(), new string('x',129), UserRole.Administrator, null) })
        {
            using var invalid = await admin.PostAsJsonAsync("/api/users", request);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using var first = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(UniqueLogin(), Password(), UserRole.Master, scenario.MasterId));
        using var duplicate = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(UniqueLogin(), Password(), UserRole.Master, scenario.MasterId));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    /// <summary>Настоящий вход выдаёт минимальные claims и безопасный профиль.</summary>
    [PostgresFact]
    public async Task LoginAndMe_UseNormalizedLoginAndSafeJwtClaims()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var account = await CreateAccountAsync(admin, UserRole.Administrator);
        using var client = factory.CreateApiClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("  " + account.User.Login.ToUpperInvariant() + " ", account.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.Equal("Bearer", login.TokenType);
        Assert.Equal(factory.Clock.GetUtcNow().AddMinutes(30), login.ExpiresAtUtc);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(login.AccessToken);
        Assert.Equal("HS256", token.Header.Alg);
        Assert.Equal(account.User.Id.ToString(), token.Subject);
        Assert.Equal("Administrator", token.Claims.Single(item => item.Type == "role").Value);
        Assert.Contains(token.Claims, item => item.Type == "iat");
        Assert.Contains(token.Claims, item => item.Type == "exp");
        Assert.False(string.IsNullOrWhiteSpace(token.Id));
        Assert.DoesNotContain(token.Claims, item => item.Type.Contains("password", StringComparison.OrdinalIgnoreCase) || item.Type.Contains("client", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { "aud", "exp", "iat", "iss", "jti", "nbf", "role", "sub" }, token.Claims.Select(item => item.Type).Order());
        Authorize(client, login.AccessToken);
        Assert.Equal(account.User, await client.GetFromJsonAsync<UserResponse>("/api/auth/me"));
        using var me = await client.GetAsync("/api/auth/me");
        var text = await me.Content.ReadAsStringAsync();
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("normalizedLogin", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Причины неудачного входа не раскрываются клиенту.</summary>
    [PostgresFact]
    public async Task FailedLogins_HaveIdentical401ForUnknownWrongPasswordAndInactive()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var account = await CreateAccountAsync(admin, UserRole.Administrator);
        using var client = factory.CreateApiClient();
        var first = await FailureAsync(account.User.Login, Password());
        Assert.Equal(first, await FailureAsync(UniqueLogin(), account.Password));
        await using var context = fixture.CreateContext();
        await context.Users.Where(user => user.Id == account.User.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.IsActive, false));
        Assert.Equal(first, await FailureAsync(account.User.Login, account.Password));

        async Task<string> FailureAsync(string login, string password)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(login, password));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
    }

    /// <summary>Вход обновляет устаревшие параметры хеширования.</summary>
    [PostgresFact]
    public async Task PasswordHasher_RehashesOldParametersWithoutChangingPassword()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var account = await CreateAccountAsync(admin, UserRole.Administrator);
        await using var context = fixture.CreateContext();
        var user = await context.Users.SingleAsync(item => item.Id == account.User.Id);
        var oldHasher = new PasswordHasher<User>(Options.Create(new PasswordHasherOptions { IterationCount = 10_000 }));
        var oldHash = oldHasher.HashPassword(user, account.Password);
        var currentHasher = factory.Services.GetRequiredService<IPasswordHasher<User>>();
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, currentHasher.VerifyHashedPassword(user, oldHash, account.Password));
        user.PasswordHash = oldHash; await context.SaveChangesAsync();
        using var client = factory.CreateApiClient();
        await LoginAsync(client, account);
        await context.Entry(user).ReloadAsync();
        Assert.True(oldHash != user.PasswordHash, "При входе параметры PasswordHasher должны обновиться.");
        Assert.Equal(PasswordVerificationResult.Success, currentHasher.VerifyHashedPassword(user, user.PasswordHash, account.Password));
    }

    /// <summary>JwtBearer проверяет время, подпись, алгоритм, издателя и получателя.</summary>
    [PostgresFact]
    public async Task JwtBearer_RejectsExpiredWrongSignatureIssuerAudienceAndAlgorithm()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var account = await CreateAccountAsync(admin, UserRole.Administrator);
        using var client = factory.CreateApiClient();
        foreach (var invalid in new[] { "expired", "signature", "issuer", "audience", "algorithm", "future" })
        {
            Authorize(client, Token(factory, account.User, invalid));
            using var response = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        Authorize(client, Token(factory, account.User));
        using var valid = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    /// <summary>БД отменяет действие токена после изменения доступности или прав.</summary>
    [PostgresFact]
    public async Task DisabledDeletedRoleOrMasterLinkChange_InvalidatesExistingJwt()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var other = await ApiScenario.CreateAsync(admin, fixture);
        using var client = factory.CreateApiClient();
        foreach (var change in new[] { "disabled", "deleted", "role", "master" })
        {
            var account = await CreateAccountAsync(admin, UserRole.Master, scenario.MasterId);
            var token = await LoginAsync(client, account);
            Authorize(client, token);
            await using var context = fixture.CreateContext();
            var user = await context.Users.SingleAsync(item => item.Id == account.User.Id);
            if (change == "disabled") user.IsActive = false;
            if (change == "deleted") context.Users.Remove(user);
            if (change == "role") { user.Role = UserRole.Administrator; user.MasterId = null; }
            if (change == "master") user.MasterId = other.MasterId;
            await context.SaveChangesAsync();
            using var denied = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            // Освобождаем только тестовую связь, не удаляя учётные записи/данные приложения.
            if (change == "disabled") { user.Role = UserRole.Administrator; user.MasterId = null; await context.SaveChangesAsync(); }
        }
    }

    /// <summary>Подмена владельца блокируется HTTP и прямым вызовом бизнес-сервиса.</summary>
    [PostgresFact]
    public async Task Master_ReadsAndCancelsOwnBookingsButCannotSwapIdentifiers_EvenThroughService()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var own = await ApiScenario.CreateAsync(admin, fixture);
        var other = await ApiScenario.CreateAsync(admin, fixture);
        using var visitor = factory.CreateApiClient();
        using var ownCreated = await visitor.PostAsJsonAsync("/api/bookings", own.Request());
        using var otherCreated = await visitor.PostAsJsonAsync("/api/bookings", other.Request());
        Assert.Equal(HttpStatusCode.Created, ownCreated.StatusCode); // Публичное создание сохранено.
        Assert.True(ownCreated.Headers.CacheControl?.NoStore);
        var ownBooking = (await ownCreated.Content.ReadFromJsonAsync<BookingResponse>())!;
        var otherBooking = (await otherCreated.Content.ReadFromJsonAsync<BookingResponse>())!;
        using var master = factory.CreateApiClient();
        var account = await CreateAccountAsync(admin, UserRole.Master, own.MasterId);
        var token = await LoginAsync(master, account); Authorize(master, token);
        using var ownRead = await master.GetAsync($"/api/bookings/{ownBooking.Id}");
        Assert.Equal(HttpStatusCode.OK, ownRead.StatusCode);
        Assert.True(ownRead.Headers.CacheControl?.NoStore);
        using var otherRead = await master.GetAsync($"/api/bookings/{otherBooking.Id}");
        using var otherCancel = await master.PatchAsync($"/api/bookings/{otherBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.NotFound, otherRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherCancel.StatusCode);
        using (var state = fixture.CreateContext())
            Assert.False(await state.BookingOutboxEvents.AnyAsync(e => e.BookingId == otherBooking.Id && e.EventType == "booking.cancelled"));
        using var swappedList = await master.GetAsync($"/api/bookings?masterId={other.MasterId}");
        Assert.Equal(HttpStatusCode.Forbidden, swappedList.StatusCode);
        var page = (await master.GetFromJsonAsync<BookingPageResponse>("/api/bookings"))!;
        Assert.NotEmpty(page.Items); Assert.All(page.Items, item => Assert.Equal(own.MasterId, item.MasterId));
        using var complete = await master.PatchAsync($"/api/bookings/{ownBooking.Id}/complete", null);
        Assert.Equal(HttpStatusCode.Forbidden, complete.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            // Прямой вызов сервиса минует MVC и Authorize. Claims здесь только вход адаптера;
            // HttpCurrentUser всё равно сверит их с реальной User в PostgreSQL.
            var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                new JwtSecurityTokenHandler().ReadJwtToken(token).Claims, "direct-service-test", "sub", "role")) };
            try
            {
                var service = scope.ServiceProvider.GetRequiredService<IBookingService>();
                Assert.Null(await service.GetByIdAsync(otherBooking.Id, CancellationToken.None));
                Assert.Equal(BookingResultStatus.NotFound, (await service.ChangeStatusAsync(otherBooking.Id, BookingStatus.Cancelled, CancellationToken.None)).Status);
                await Assert.ThrowsAsync<BookingAccessException>(() => service.GetPageAsync(new(other.MasterId, null, null, 1, 20), CancellationToken.None));
                await Assert.ThrowsAsync<BookingAccessException>(() => service.ChangeStatusAsync(ownBooking.Id, BookingStatus.Completed, CancellationToken.None));
            }
            finally { accessor.HttpContext = null; }
        }
        using var cancel = await master.PatchAsync($"/api/bookings/{ownBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(BookingStatus.Confirmed, (await admin.GetFromJsonAsync<BookingResponse>($"/api/bookings/{otherBooking.Id}"))!.Status);
        using var adminCancel = await admin.PatchAsync($"/api/bookings/{otherBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, adminCancel.StatusCode);
    }

    /// <summary>Policies различают отсутствие аутентификации и отсутствие разрешения.</summary>
    [PostgresFact]
    public async Task EndpointPolicies_Anonymous401Master403AndPublicCatalogsRemainAvailable()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var anonymous = factory.CreateApiClient();
        using var master = factory.CreateApiClient();
        var account = await CreateAccountAsync(admin, UserRole.Master, scenario.MasterId);
        Authorize(master, await LoginAsync(master, account));
        foreach (var (method, path) in new[] {
            ("POST", "/api/users"), ("POST", "/api/masters"), ("POST", "/api/services"),
            ("PUT", $"/api/masters/{scenario.MasterId}"), ("DELETE", $"/api/services/{scenario.ServiceId}"),
            ("POST", $"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}"),
            ("GET", "/api/salon/schedule"), ("GET", $"/api/masters/{scenario.MasterId}/schedule"),
            ("GET", "/api/salon/schedule-exceptions"), ("PUT", "/api/salon/schedule/Monday"),
            ("PATCH", "/api/bookings/1/complete") })
        {
            using var anonRequest = new HttpRequestMessage(new HttpMethod(method), path);
            using var masterRequest = new HttpRequestMessage(new HttpMethod(method), path);
            using var anonResponse = await anonymous.SendAsync(anonRequest);
            using var masterResponse = await master.SendAsync(masterRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, anonResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, masterResponse.StatusCode);
        }
        foreach (var path in new[] { "/api/auth/me", "/api/bookings", "/api/bookings/1" })
        { using var response = await anonymous.GetAsync(path); Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); }
        using var anonymousCancel = await anonymous.PatchAsync("/api/bookings/1/cancel", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousCancel.StatusCode);
        foreach (var path in new[] { "/api/masters", "/api/services", $"/api/masters/{scenario.MasterId}/services", scenario.AvailabilityUrl })
        { using var response = await anonymous.GetAsync(path); Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
    }

    /// <summary>Прежние проверки ввода сохраняются после добавления авторизации.</summary>
    [PostgresFact]
    public async Task ProtectedValidationChecks_StillRunAfterRealAdministratorLogin()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        foreach (var path in new[] { "/api/bookings?page=0", "/api/bookings?status=Unknown", "/api/bookings?date=2030-02-30" })
        { using var response = await admin.GetAsync(path); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        using var invalidPrice = await admin.PostAsJsonAsync("/api/services", new { name = "Тест", durationMinutes = 60, price = 10000000000m });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPrice.StatusCode);
    }

    /// <summary>Настоящая PostgreSQL защищает роли, связи и уникальность User.</summary>
    [PostgresFact]
    public async Task DatabaseConstraints_RejectInvalidRoleLinksUniqueLoginAndMasterDeletion()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        await using var context = fixture.CreateContext();
        var master = new Master { FirstName = "Тест", LastName = "Ограничение" };
        context.Masters.Add(master); await context.SaveChangesAsync();
        var account = await CreateAccountAsync(admin, UserRole.Master, master.Id);
        var original = await context.Users.AsNoTracking().SingleAsync(item => item.Id == account.User.Id);
        foreach (var kind in new[] { "login", "master", "role", "foreignKey", "unknownRole", "missingLink", "emptyLogin" })
        {
            var login = UniqueLogin();
            var user = new User { Login = kind == "emptyLogin" ? "" : login, NormalizedLogin = kind == "login" ? original.NormalizedLogin : login.ToUpperInvariant(),
                PasswordHash = original.PasswordHash, Role = kind == "unknownRole" ? (UserRole)99 : kind is "master" or "foreignKey" or "missingLink" ? UserRole.Master : UserRole.Administrator,
                MasterId = kind == "master" ? master.Id : kind == "role" ? master.Id : kind == "foreignKey" ? int.MaxValue : null,
                CreatedAtUtc = factory.Clock.GetUtcNow() };
            context.Users.Add(user);
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
            var postgres = Assert.IsType<PostgresException>(exception.InnerException);
            Assert.Equal(kind switch { "login" or "master" => PostgresErrorCodes.UniqueViolation,
                "foreignKey" => PostgresErrorCodes.ForeignKeyViolation, _ => PostgresErrorCodes.CheckViolation }, postgres.SqlState);
            context.Entry(user).State = EntityState.Detached;
        }
        var deletion = await Assert.ThrowsAsync<PostgresException>(() => context.Masters.Where(item => item.Id == master.Id).ExecuteDeleteAsync());
        // PostgreSQL различает RESTRICT (23001) и обычное нарушение FK (23503).
        Assert.Equal(PostgresErrorCodes.RestrictViolation, deletion.SqlState);
        Assert.Equal("FK_Users_Masters_MasterId", deletion.ConstraintName);
        Assert.True(await context.Users.AnyAsync(item => item.Id == original.Id));
    }

    /// <summary>Транзакционная блокировка делает первый запуск безопасным и повторяемым.</summary>
    [PostgresFact]
    public async Task Bootstrap_ConcurrentStartsCreateOneAdministratorAndRepeatedStartNeverChangesIt()
    {
        // Отдельная база внутри временного контейнера, поскольку bootstrap требует пустую Users.
        var connection = await fixture.CreateIsolatedDatabaseAsync();
        await using var factory = new SlotlyApiFactory(connection);
        using var client = factory.CreateApiClient();
        var password = Password();
        var settings = new AdministratorBootstrapOptions { Enabled = true, Login = "first-admin", Password = password };
        var results = await Task.WhenAll(RunAsync(settings), RunAsync(settings));
        Assert.Single(results, created => created);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SlotlyDbContext>();
        var user = await context.Users.AsNoTracking().SingleAsync(); var hash = user.PasswordHash;
        Assert.Equal(UserRole.Administrator, user.Role);
        Assert.False(await RunAsync(new() { Enabled = true, Login = "other-admin", Password = Password() }));
        await context.Entry(user).ReloadAsync();
        Assert.True(hash == user.PasswordHash, "Повторный bootstrap не должен менять хеш.");
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("first-admin", password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await context.Users.CountAsync());
        var master = new Master { FirstName = "Первый", LastName = "Мастер" };
        context.Masters.Add(master); await context.SaveChangesAsync();
        var existing = await context.Users.SingleAsync();
        existing.Role = UserRole.Master; existing.MasterId = master.Id; await context.SaveChangesAsync();
        Assert.False(await RunAsync(settings));
        await context.Entry(existing).ReloadAsync();
        Assert.Equal(UserRole.Master, existing.Role);
        Assert.Equal(master.Id, existing.MasterId);
        Assert.True(hash == existing.PasswordHash, "Bootstrap не должен повышать роль или менять пароль существующего мастера.");
        async Task<bool> RunAsync(AdministratorBootstrapOptions options)
        {
            using var inner = factory.Services.CreateScope();
            return await inner.ServiceProvider.GetRequiredService<AdministratorBootstrap>().RunAsync(true, options, CancellationToken.None);
        }
    }

    private static string UniqueLogin() => "user-" + Guid.NewGuid().ToString("N");
    private static string Password() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    private static void Authorize(HttpClient client, string token) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    private static async Task<(UserResponse User, string Password)> CreateAccountAsync(HttpClient admin, UserRole role, int? masterId = null)
    {
        var password = Password();
        using var response = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(UniqueLogin(), password, role, masterId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await response.Content.ReadFromJsonAsync<UserResponse>())!, password);
    }
    private static async Task<string> LoginAsync(HttpClient client, (UserResponse User, string Password) account)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(account.User.Login, account.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken;
    }
    private static string Token(SlotlyApiFactory factory, UserResponse user, string? invalid = null)
    {
        var now = factory.Clock.GetUtcNow().UtcDateTime;
        var key = invalid == "signature" ? RandomNumberGenerator.GetBytes(64) : Convert.FromBase64String(factory.SigningKeyBase64);
        var token = new JwtSecurityToken(invalid == "issuer" ? "wrong" : "Slotly.IntegrationTests",
            invalid == "audience" ? "wrong" : "Slotly.IntegrationTests.Api",
            [new Claim("sub", user.Id.ToString()), new Claim("role", user.Role)],
            invalid == "expired" ? now.AddHours(-2) : invalid == "future" ? now.AddHours(1) : now,
            invalid == "expired" ? now.AddHours(-1) : now.AddHours(2),
            new SigningCredentials(new SymmetricSecurityKey(key), invalid == "algorithm" ? SecurityAlgorithms.HmacSha384 : SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
