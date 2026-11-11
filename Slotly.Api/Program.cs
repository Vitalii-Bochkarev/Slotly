using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Slotly.Infrastructure.Persistence;
using Slotly.Infrastructure.Availability;
using Slotly.Infrastructure.Bookings;

var builder = WebApplication.CreateBuilder(args);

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
});

var app = builder.Build();

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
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

app.UseAuthorization();

app.MapControllers();

app.Run();

/// <summary>Точка входа для WebApplicationFactory: тесты поднимают настоящий request pipeline.</summary>
public partial class Program { }
