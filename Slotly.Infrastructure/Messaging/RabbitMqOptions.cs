namespace Slotly.Infrastructure.Messaging;

/// <summary>Настройки локального издателя; реквизиты задаются User Secrets или окружением.</summary>
public sealed class RabbitMqOptions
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
    /// <summary>Общий срок попытки, включая ожидание занятого издателя, подключение и confirm.</summary>
    public int PublishTimeoutSeconds { get; set; } = 5;
}
