using Slotly.Worker.Configuration;
using Slotly.Worker.Consumers;

namespace Slotly.Worker;

/// <summary>Точка входа отдельного Generic Host потребителя событий.</summary>
internal static class Program
{
    /// <summary>Запускает хост и возвращает код 1 при аварийной остановке потребителя.</summary>
    public static async Task<int> Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddBookingConsumer(builder.Configuration);
        var host = builder.Build();
        var consumer = host.Services.GetRequiredService<BookingConsumer>();
        await host.RunAsync();
        return consumer.Failed ? 1 : 0;
    }
}
