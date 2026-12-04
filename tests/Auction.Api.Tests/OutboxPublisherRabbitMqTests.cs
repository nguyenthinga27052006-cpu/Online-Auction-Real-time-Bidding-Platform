using System.Text;
using System.Text.Json;
using Auction.Api.Data;
using Auction.Api.Messaging;
using Auction.Api.Models;
using Auction.Contracts.Events;
using Auction.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Auction.Api.Tests;

[Collection(Stage4RabbitMqIntegrationCollection.Name)]
public sealed class OutboxPublisherRabbitMqTests
{
    [RabbitMqIntegrationFact]
    public async Task PublishesConfirmedPersistentEventToBothQueuesAndMarksOutbox()
    {
        var options = RabbitMqIntegrationTestSupport.CreateRabbitMqOptions();
        var acceptedEvent = RabbitMqIntegrationTestSupport.CreateEvent();
        await using var databaseProvider =
            RabbitMqIntegrationTestSupport.CreateAuctionDatabaseProvider();
        await using (var scope = databaseProvider.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
            await database.Database.MigrateAsync();
            database.OutboxMessages.Add(new OutboxMessage
            {
                EventId = acceptedEvent.EventId,
                AggregateId = acceptedEvent.AuctionId,
                EventType = acceptedEvent.EventType,
                EventVersion = acceptedEvent.EventVersion,
                RoutingKey = AuctionEventTopology.BidAcceptedRoutingKey,
                Payload = JsonSerializer.Serialize(
                    acceptedEvent,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                OccurredAtUtc = acceptedEvent.OccurredAtUtc,
                NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1)
            });
            await database.SaveChangesAsync();
        }

        using var publisher = new OutboxPublisherService(
            databaseProvider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options),
            NullLogger<OutboxPublisherService>.Instance);
        await publisher.StartAsync(CancellationToken.None);
        try
        {
            await RabbitMqIntegrationTestSupport.WaitForAsync(async () =>
            {
                await using var scope = databaseProvider.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
                return await database.OutboxMessages
                    .AsNoTracking()
                    .AnyAsync(message =>
                        message.EventId == acceptedEvent.EventId &&
                        message.PublishedAtUtc != null);
            }, "Publisher did not mark the Outbox event after the broker confirmation.");

            await using var connection =
                await RabbitMqIntegrationTestSupport.CreateConnectionFactory(options)
                    .CreateConnectionAsync();
            await using var channel = await connection.CreateChannelAsync();
            await AssertMessageAsync(
                channel,
                AuctionEventTopology.RealtimeQueueName,
                acceptedEvent);
            await AssertMessageAsync(
                channel,
                AuctionEventTopology.AuditQueueName,
                acceptedEvent);

            await using var verifyScope = databaseProvider.CreateAsyncScope();
            var verifyDatabase = verifyScope.ServiceProvider.GetRequiredService<AuctionDbContext>();
            var storedMessage = await verifyDatabase.OutboxMessages
                .AsNoTracking()
                .SingleAsync(message => message.EventId == acceptedEvent.EventId);
            Assert.NotNull(storedMessage.PublishedAtUtc);
            Assert.Null(storedMessage.LastError);
            Assert.Equal(0, storedMessage.RetryCount);
        }
        finally
        {
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await publisher.StopAsync(stopTimeout.Token);
        }
    }

    private static async Task AssertMessageAsync(
        IChannel channel,
        string queueName,
        BidAcceptedEvent expectedEvent)
    {
        var delivery = await RabbitMqIntegrationTestSupport.ConsumeAndAckMessageAsync(
            channel,
            queueName,
            expectedEvent.EventId,
            TimeSpan.FromSeconds(20));

        Assert.Equal(DeliveryModes.Persistent, delivery.BasicProperties.DeliveryMode);
        Assert.Equal(expectedEvent.EventId.ToString("D"), delivery.BasicProperties.MessageId);
        Assert.Equal(expectedEvent.EventType, delivery.BasicProperties.Type);
        Assert.Equal(expectedEvent.CorrelationId, delivery.BasicProperties.CorrelationId);
        Assert.Equal(
            expectedEvent,
            JsonSerializer.Deserialize<BidAcceptedEvent>(
                Encoding.UTF8.GetString(delivery.Body.ToArray()),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
