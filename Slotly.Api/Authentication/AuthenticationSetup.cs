using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Slotly.Domain.Entities;
using Slotly.Infrastructure.Authentication;
using Slotly.Infrastructure.Persistence;

namespace Slotly.Api.Authentication;

/// <summary>Регистрация локальной выдачи JWT и стандартной проверки JwtBearer.</summary>
public static class AuthenticationSetup
{
    /// <summary>Настраивает аутентификацию и авторизацию; секреты берутся из IConfiguration без логирования.</summary>
    public static IServiceCollection AddSlotlyAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtSettings>().Bind(configuration.GetSection("Jwt")).ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtSettings>, JwtSettingsValidator>();
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddSingleton<DummyPasswordHash>();
        services.AddScoped<UserAccountService>();
        services.AddScoped<AdministratorBootstrap>();
        services.AddScoped<JwtTokenService>();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtSettings>, TimeProvider>((options, configured, clock) =>
            {
                var settings = configured.Value;
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(settings.SigningKeyBase64)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateIssuer = true, ValidIssuer = settings.Issuer,
                    ValidateAudience = true, ValidAudience = settings.Audience,
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ClockSkew = JwtSettings.ClockSkew, NameClaimType = "sub", RoleClaimType = "role",
                    // Та же TimeProvider при выдаче и проверке: тесты истечения срока не зависят от Sleep.
                    LifetimeValidator = (notBefore, expires, _, _) => expires is not null
                        && (notBefore is null || notBefore <= expires)
                        && (notBefore is null || notBefore <= clock.GetUtcNow().UtcDateTime + JwtSettings.ClockSkew)
                        && expires > clock.GetUtcNow().UtcDateTime - JwtSettings.ClockSkew
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var database = context.HttpContext.RequestServices.GetRequiredService<SlotlyDbContext>();
                        // Подпись подтверждает выдачу токена, но не гарантирует актуальность прав.
                        // Роль и связь Master должны совпадать с текущим состоянием активного аккаунта.
                        if (await UserTokenValidation.FindAsync(database, context.Principal, context.HttpContext.RequestAborted) is null)
                            context.Fail("Учётная запись недоступна или права изменились.");
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.Headers.WWWAuthenticate = "Bearer";
                        await context.Response.WriteAsJsonAsync(new { message = "Требуется действующая аутентификация." }, context.HttpContext.RequestAborted);
                    },
                    OnForbidden = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return context.Response.WriteAsJsonAsync(new { message = "Недостаточно прав для операции." }, context.HttpContext.RequestAborted);
                    }
                };
            });
        services.AddAuthorization(options =>
        {
            // Новый endpoint защищён по умолчанию; публичный доступ требует явного AllowAnonymous.
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            options.AddPolicy(AccessPolicies.Administrator, policy => policy.RequireRole(nameof(UserRole.Administrator)));
            options.AddPolicy(AccessPolicies.BookingStaff, policy => policy.RequireRole(nameof(UserRole.Administrator), nameof(UserRole.Master)));
        });
        return services;
    }
}
