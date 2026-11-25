using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Slotly.Contracts;
using Slotly.Infrastructure.Messaging;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Реальный AMQP: routing, confirms, mandatory, конкуренция и восстановление без локальной рабочей очереди.</summary>
[Collection("RabbitMQ")]
[Trait("Category", "RabbitMQ")]
public sealed class RabbitMqPublicationTests(RabbitMqFixture fixture)
{
    /// <summary>Параллельные отправки сопоставляются по EventId, routing key и AMQP-свойствам без предположения порядка.</summary>
    [RabbitMqFact]
    public async Task ContractsAndConcurrentPublications_ArriveWithMatchingMetadata()
    {
        await using var publisher = fixture.Publisher();
        var messages = Enumerable.Range(1, 18).Select(i => Message(i % 3, i)).ToArray();
        await Task.WhenAll(messages.Select(m => publisher.PublishAsync(m, CancellationToken.None)));
        await using var connection = await fixture.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        var received = await ReadAsync(channel, messages.Length);
        Assert.Equal(messages.Select(m => m.EventId).Order(), received.Order());
        Assert.Equal(0u, await channel.MessageCountAsync(RabbitMqBookingEventPublisher.Queue));
        var topology = await channel.QueueDeclarePassiveAsync(RabbitMqBookingEventPublisher.Queue);
        Assert.Equal(0u, topology.ConsumerCount);
    }

    /// <summary>Удалённый binding вызывает basic.return; новое соединение восстанавливает согласованный маршрут.</summary>
    [RabbitMqFact]
    public async Task Unroutable_IsFailure_AndNextConnectionReestablishesBinding()
    {
        await using var publisher = fixture.Publisher();
        await publisher.PublishAsync(Message(0), CancellationToken.None);
        await using var connection = await fixture.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await ReadAsync(channel, 1);
        await channel.QueueUnbindAsync(RabbitMqBookingEventPublisher.Queue, RabbitMqBookingEventPublisher.Exchange, "booking.*");
        var error = await Assert.ThrowsAnyAsync<PublishException>(() => publisher.PublishAsync(Message(0), CancellationToken.None));
        Assert.True(error.IsReturn);
        Assert.Equal(0u, await channel.MessageCountAsync(RabbitMqBookingEventPublisher.Queue));
        var next = Message(1);
        await publisher.PublishAsync(next, CancellationToken.None);
        Assert.Equal(next.EventId, Assert.Single(await ReadAsync(channel, 1)));
    }

    /// <summary>Остановка приложения брокера сохраняет durable сообщение; восстанавливаются новый и ранее живой издатели.</summary>
    [RabbitMqFact]
    public async Task BrokerRestart_PreservesDurableMessage_AndRecoversWarmAndInitialConnectionFailure()
    {
        await using var warm = fixture.Publisher();
        var first = Message(0);
        await warm.PublishAsync(first, CancellationToken.None);
        await fixture.StopAsync();
        await using var cold = fixture.Publisher();
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => warm.PublishAsync(Message(1), CancellationToken.None));
            await Assert.ThrowsAnyAsync<Exception>(() => cold.PublishAsync(Message(1), CancellationToken.None));
        }
        finally { await fixture.StartAsync(); }
        var afterWarm = Message(1);
        var afterCold = Message(2);
        await warm.PublishAsync(afterWarm, CancellationToken.None);
        await cold.PublishAsync(afterCold, CancellationToken.None);
        await using var connection = await fixture.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        Assert.Equal(new[] { first.EventId, afterWarm.EventId, afterCold.EventId }.Order(), (await ReadAsync(channel, 3)).Order());
    }

    /// <summary>Конфликт параметров очереди возвращает 406 и не удаляет существующий объект.</summary>
    [RabbitMqFact]
    public async Task IncompatibleQueue_IsReportedWithoutDeletingExistingQueue()
    {
        await using var connection = await fixture.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        // Тест не зависит от порядка запуска: сначала создаём и читаем собственный контрольный факт.
        await using (var bootstrap = fixture.Publisher())
            await bootstrap.PublishAsync(Message(0), CancellationToken.None);
        await ReadAsync(channel, 1);
        // Это только собственная тестовая очередь; production издатель никогда не выполняет QueueDelete.
        await channel.QueueDeleteAsync(RabbitMqBookingEventPublisher.Queue);
        await channel.QueueDeclareAsync(RabbitMqBookingEventPublisher.Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" });
        try
        {
            await using var publisher = fixture.Publisher();
            var error = await Assert.ThrowsAsync<OperationInterruptedException>(() => publisher.PublishAsync(Message(0), CancellationToken.None));
            Assert.Equal(406, error.ShutdownReason!.ReplyCode);
            await channel.QueueDeclarePassiveAsync(RabbitMqBookingEventPublisher.Queue);
        }
        finally { await channel.QueueDeleteAsync(RabbitMqBookingEventPublisher.Queue); }
    }

    private static BookingEvent Message(int type, int booking = 10) => type switch
    {
        0 => new BookingCreated(Guid.NewGuid(), DateTimeOffset.UtcNow, booking, 2, 3),
        1 => new BookingCancelled(Guid.NewGuid(), DateTimeOffset.UtcNow, booking, 2, 3),
        _ => new BookingCompleted(Guid.NewGuid(), DateTimeOffset.UtcNow, booking, 2, 3)
    };
    private static async Task<List<Guid>> ReadAsync(IChannel channel, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var delivery = await channel.BasicGetAsync(RabbitMqBookingEventPublisher.Queue, autoAck: false);
            Assert.NotNull(delivery);
            using var body = JsonDocument.Parse(delivery.Body);
            var root = body.RootElement;
            var id = root.GetProperty("eventId").GetGuid();
            ids.Add(id);
            Assert.Equal(id.ToString("D"), delivery.BasicProperties.MessageId);
            Assert.Equal("application/json", delivery.BasicProperties.ContentType);
            Assert.Equal("utf-8", delivery.BasicProperties.ContentEncoding);
            Assert.True(delivery.BasicProperties.Persistent);
            Assert.Equal(root.GetProperty("eventType").GetString(), delivery.RoutingKey);
            Assert.Equal(delivery.RoutingKey, delivery.BasicProperties.Type);
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(7, root.EnumerateObject().Count());
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
        }
        return ids;
    }
}
