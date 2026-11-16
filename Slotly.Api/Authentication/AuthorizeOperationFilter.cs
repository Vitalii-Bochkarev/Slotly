using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Slotly.Api.Authentication;

/// <summary>Swagger помечает Bearer только у защищённых операций, учитывая AllowAnonymous.</summary>
public sealed class AuthorizeOperationFilter : IOperationFilter
{
    /// <summary>Добавляет security requirement и ответы 401/403 без изменения публичных контрактов.</summary>
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var attributes = context.MethodInfo.GetCustomAttributes(true)
            .Concat(context.MethodInfo.DeclaringType!.GetCustomAttributes(true)).ToList();
        if (attributes.OfType<IAllowAnonymous>().Any()) return;
        operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = [] }];
        operation.Responses ??= new OpenApiResponses();
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Требуется действующая аутентификация." });
        if (attributes.OfType<IAuthorizeData>().Any(attribute => !string.IsNullOrEmpty(attribute.Policy) || !string.IsNullOrEmpty(attribute.Roles)))
            operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Недостаточно прав для операции." });
    }
}
