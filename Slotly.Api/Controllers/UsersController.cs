using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Slotly.Api.Authentication;
using Slotly.Api.Dtos;
using Slotly.Infrastructure.Authentication;

namespace Slotly.Api.Controllers;

/// <summary>Создание аккаунтов администратором; публичной регистрации нет.</summary>
[ApiController]
[Route("api/users")]
[Tags("Учётные записи")]
[Authorize(Policy = AccessPolicies.Administrator)]
public sealed class UsersController(UserAccountService accounts) : ControllerBase
{
    /// <summary>Создать администратора или учётную запись существующего мастера.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> CreateAsync(CreateUserRequest request, CancellationToken cancellationToken)
    {
        var result = await accounts.CreateAsync(request.Login, request.Password, request.Role, request.MasterId, cancellationToken);
        if (result.User is null)
            return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });
        return StatusCode(StatusCodes.Status201Created, UserResponse.From(result.User));
    }
}
