using Microsoft.AspNetCore.Diagnostics;
using Slotly.Infrastructure.Authentication;

namespace Slotly.Api;

/// <summary>Преобразует ошибки запроса в стабильные ответы и ведёт журнал без исходного исключения.</summary>
internal static class ApiErrors
{
    /// <summary>Сохраняет формат 401, 403 и 500 без текста исключения, URL запроса и его данных.</summary>
    internal static void UseSafeApiErrors(this WebApplication app)
    {
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // Стандартная диагностика может записать исключение целиком, в том числе InnerException.
            SuppressDiagnosticsCallback = _ => true,
            ExceptionHandler = async context =>
            {
                var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
                if (error is BookingAccessException denied)
                {
                    context.Response.StatusCode = denied.Authenticated ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        message = denied.Authenticated ? "Недостаточно прав для операции." : "Требуется действующая аутентификация."
                    });
                    return;
                }

                app.Logger.LogError("Unhandled API failure. TraceId={TraceId} ExceptionType={ExceptionType}",
                    context.TraceIdentifier, error?.GetType().Name);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new { message = "Внутренняя ошибка сервера." });
            }
        });
    }
}
