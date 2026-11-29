using Slotly.Infrastructure.Messaging;
using Slotly.Api.Authentication;
using Slotly.Infrastructure.Authentication;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;

var builder = WebApplication.CreateBuilder(args);
Slotly.Infrastructure.Telegram.TelegramOptions.Register(builder.Services, builder.Configuration);

builder.Services.AddSlotlyAuthentication(builder.Configuration);
builder.Services.AddBookingMessaging(builder.Configuration);
builder.Services.AddControllers();
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = _ =>
        new BadRequestObjectResult(new { message = "Некорректный формат данных запроса." });
});
builder.Services.AddDbContext<SlotlyDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddSingleton(TimeProvider.System);
// Часовой пояс одного салона задаётся конфигурацией, а не часовым поясом компьютера с API.
var salonTimeZoneId = builder.Configuration["Salon:TimeZoneId"]
    ?? throw new InvalidOperationException("Укажите Salon:TimeZoneId в конфигурации салона.");
builder.Services.AddSingleton(TimeZoneInfo.FindSystemTimeZoneById(salonTimeZoneId));
builder.Services.AddScoped<IBookingService, BookingService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    var xmlPath = Path.Combine(AppContext.BaseDirectory, "Slotly.Api.xml");
    options.IncludeXmlComments(xmlPath);
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        Description = "Вставьте accessToken без префикса Bearer."
    });
    options.OperationFilter<AuthorizeOperationFilter>();
});

var app = builder.Build();
// Ранняя валидация настроек/однократная диагностика no-op, без подключения к брокеру.
_ = app.Services.GetRequiredService<IBookingEventPublisher>();
// Проверяем JWT до bootstrap: некорректная конфигурация не должна предварительно менять БД.
_ = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<JwtSettings>>().Value;

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    if (context.Features.Get<IExceptionHandlerFeature>()?.Error is BookingAccessException denied)
    {
        context.Response.StatusCode = denied.Authenticated ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { message = denied.Authenticated ? "Недостаточно прав для операции." : "Требуется действующая аутентификация." });
        return;
    }
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { message = "Внутренняя ошибка сервера." });
}));

// Тестовый host проверяет настоящий OpenAPI в Testing без автоматической загрузки Development User Secrets.
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

// Bootstrap не применяет миграции. Его включают явно после ручного обновления выбранной БД.
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("AdministratorBootstrap:Enabled"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AdministratorBootstrap>().RunAsync(true,
        builder.Configuration.GetSection("AdministratorBootstrap").Get<AdministratorBootstrapOptions>()!, CancellationToken.None);
}

app.Run();

/// <summary>Точка входа для WebApplicationFactory: тесты поднимают настоящий request pipeline.</summary>
public partial class Program { }
