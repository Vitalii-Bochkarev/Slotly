using RabbitMQ.Client;

namespace Slotly.Infrastructure.Messaging;

/// <summary>РћР±С‰РёРµ РїР°СЂР°РјРµС‚СЂС‹ AMQP-С‚РѕРїРѕР»РѕРіРёРё РёР·РґР°С‚РµР»СЏ Рё РїРѕС‚СЂРµР±РёС‚РµР»СЏ СЃРѕР±С‹С‚РёР№ Р·Р°РїРёСЃРё.</summary>
public static class BookingEventTopology
{
    /// <summary>Durable topic exchange СЃРѕР±С‹С‚РёР№ Slotly.</summary>
    public const string Exchange = "slotly.events";

    /// <summary>Durable classic queue РїРѕС‚СЂРµР±РёС‚РµР»СЏ СЃРѕР±С‹С‚РёР№ Р·Р°РїРёСЃРё.</summary>
    public const string Queue = "slotly.booking-events";

    /// <summary>Очередь сообщений, которые Worker не смог применить.</summary>
    public const string DeadLetterQueue = "slotly.booking-events.dlq";

    /// <summary>РћР±СЉСЏРІР»СЏРµС‚ exchange, РѕС‡РµСЂРµРґСЊ Рё binding. РљРѕРЅС„Р»РёРєС‚ РїР°СЂР°РјРµС‚СЂРѕРІ РІРѕР·РІСЂР°С‰Р°РµС‚ РѕС€РёР±РєСѓ Р±СЂРѕРєРµСЂР°.</summary>
    public static async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "classic" }, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(Queue, Exchange, "booking.*", cancellationToken: cancellationToken);
    }
}
