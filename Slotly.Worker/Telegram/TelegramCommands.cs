using Slotly.Domain.Entities;
using Slotly.Infrastructure.Telegram;

namespace Slotly.Worker.Telegram;

/// <summary>Обрабатывает команды только из личного чата. Доступ к записям определяется привязкой.</summary>
internal sealed class TelegramCommands(TelegramBookingService bookings)
{
    private const string Help = "Slotly — уведомления о записи.\n/start — подключение по ссылке со страницы подтверждения.\n/mybookings — связанные записи.\n/stop — отключить уведомления.\n/help — помощь.";

    /// <summary>Возвращает текст немедленного ответа. Детали после привязки отправляет планировщик.</summary>
    public async Task<string?> ExecuteAsync(TelegramMessage? message, CancellationToken token)
    {
        if (message?.Chat is not { Type: "private", Id: > 0 } chat || string.IsNullOrWhiteSpace(message.Text))
            return null;
        var parts = message.Text.Split((char[]?)null, 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        switch (parts[0])
        {
            case "/start" when parts.Length == 2:
                return await bookings.LinkAsync(parts[1], chat.Id, token)
                    ? "Уведомления подключены. Детали визита скоро появятся здесь."
                    : "Подключить уведомления не удалось. Ссылка недействительна или запись уже недоступна.";
            case "/start":
            case "/help":
                return Help;
            case "/mybookings":
                var list = await bookings.MyBookingsAsync(chat.Id, token);
                if (list.Count == 0) return "У вас пока нет связанных записей.";
                var text = string.Join("\n\n", list.Select(x => $"Запись №{x.Id} · {Status(x.Status)}\n{TelegramBookingService.Details(x)}"));
                return text.Length <= 3800 ? text : text[..3800] + "…";
            case "/stop":
                await bookings.StopAsync(chat.Id, token);
                return "Уведомления по вашим записям отключены.";
            default:
                return null;
        }
    }

    private static string Status(BookingStatus status) => status switch
    {
        BookingStatus.Confirmed => "подтверждена",
        BookingStatus.Cancelled => "отменена",
        _ => "завершена"
    };
}
