using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Authentication;
using Slotly.Api.Dtos;
using Slotly.Infrastructure.Authentication;

namespace Slotly.Api.Controllers;

/// <summary>Аутентификация подтверждает личность; разрешения на операции определяют policies и сервисы.</summary>
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/auth")]
[Tags("Авторизация")]
public sealed class AuthController(UserAccountService accounts, JwtTokenService tokens, ICurrentUser currentUser) : ControllerBase
{
    /// <summary>Войти с логином и паролем; причина неудачного входа не раскрывается.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<LoginResponse>> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var user = await accounts.AuthenticateAsync(request.Login, request.Password, cancellationToken);
        return user is null ? Unauthorized(new { message = "Неверный логин или пароль." }) : Ok(tokens.Create(user));
    }

    /// <summary>Получить актуальную учётную запись по проверенному токену.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UserResponse>> MeAsync(CancellationToken cancellationToken)
    {
        var user = await currentUser.GetAsync(cancellationToken);
        return user is null ? Unauthorized(new { message = "Требуется действующая аутентификация." }) : Ok(UserResponse.From(user));
    }
}
