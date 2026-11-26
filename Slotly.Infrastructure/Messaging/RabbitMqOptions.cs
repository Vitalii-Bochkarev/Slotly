namespace Slotly.Infrastructure.Messaging;

/// <summary>Общие настройки подключения RabbitMQ и срок отправки издателя.</summary>
public class RabbitMqOptions
{
    /// <summary>По умолчанию старый запуск не требует брокера.</summary>
    public bool Enabled { get; set; }
    /// <summary>Имя хоста без URI и реквизитов.</summary>
    public string HostName { get; set; } = "localhost";
    /// <summary>Порт AMQP; Compose публикует его только на loopback.</summary>
    public int Port { get; set; } = 5672;
    /// <summary>Отдельный virtual host учебного Slotly.</summary>
    public string VirtualHost { get; set; } = "slotly";
    /// <summary>Локальная учётная запись брокера; отсутствует в отслеживаемой конфигурации.</summary>
    public string UserName { get; set; } = "";
    /// <summary>Пароль брокера; не выводится в диагностику.</summary>
    public string Password { get; set; } = "";
    /// <summary>Срок попытки издателя API, включая ожидание, подключение и confirm.</summary>
    public int PublishTimeoutSeconds { get; set; } = 5;
}
