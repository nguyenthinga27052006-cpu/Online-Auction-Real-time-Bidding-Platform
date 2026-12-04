using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Auction.Api.Data;
using Auction.Contracts.Events;
using Auction.Contracts.Messaging;
using Audit.Worker.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Auction.Api.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Stage4RabbitMqIntegrationCollection
{
    public const string Name = "Stage 4 RabbitMQ integration";
}

public sealed class RabbitMqIntegrationFactAttribute : FactAttribute
{
    public RabbitMqIntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUCTION_TEST_AUCTIONDB")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUCTION_TEST_RABBITMQ_HOST")))
        {
            Skip = "Set AUCTION_TEST_AUCTIONDB and AUCTION_TEST_RABBITMQ_HOST to run Stage 4 and Stage 5 RabbitMQ integration tests.";
        }
    }
}

internal static class RabbitMqIntegrationTestSupport
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string DatabaseConnectionString =>
        Environment.GetEnvironmentVariable("AUCTION_TEST_AUCTIONDB")
        ?? throw new InvalidOperationException("AUCTION_TEST_AUCTIONDB is required.");

    public static RabbitMqOptions CreateRabbitMqOptions()
    {
        var port = Environment.GetEnvironmentVariable("AUCTION_TEST_RABBITMQ_PORT");
        return new RabbitMqOptions
        {
            HostName = Environment.GetEnvironmentVariable("AUCTION_TEST_RABBITMQ_HOST")
                ?? throw new InvalidOperationException("AUCTION_TEST_RABBITMQ_HOST is required."),
            Port = string.IsNullOrWhiteSpace(port)
                ? 5672
                : int.Parse(port, CultureInfo.InvariantCulture),
            VirtualHost = Environment.GetEnvironmentVariable("AUCTION_TEST_RABBITMQ_VHOST") ?? "/",
            UserName = Environment.GetEnvironmentVariable("AUCTION_TEST_RABBITMQ_USERNAME") ?? "guest",
            Password = Environment.GetEnvironmentVariable("AUCTION_TEST_RABBITMQ_PASSWORD") ?? "guest",
            PollIntervalMilliseconds = 100,
            ConsumerPrefetchCount = 1,
            MaximumRetryDelaySeconds = 1
        };
    }

    public static ServiceProvider CreateAuctionDatabaseProvider() =>
        new ServiceCollection()
            .AddDbContext<AuctionDbContext>(options =>
                options.UseNpgsql(DatabaseConnectionString))
            .BuildServiceProvider();

    public static ServiceProvider CreateAuditDatabaseProvider() =>
        new ServiceCollection()
            .AddDbContext<AuditDbContext>(options =>
                options.UseNpgsql(DatabaseConnectionString,
                    postgres => postgres.MigrationsHistoryTable("__AuditMigrationsHistory")))
            .BuildServiceProvider();

    public static ConnectionFactory CreateConnectionFactory(RabbitMqOptions options) =>
        new()
        {
            HostName = options.HostName,
            Port = options.Port,
            VirtualHost = options.VirtualHost,
            UserName = options.UserName,
            Password = options.Password,
            AutomaticRecoveryEnabled = false
        };

    public static async Task DeclareTopologyAsync(
        IChannel channel,
        CancellationToken cancellationToken = default)
    {
        await channel.ExchangeDeclareAsync(
            AuctionEventTopology.ExchangeName,
            AuctionEventTopology.ExchangeType,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            AuctionEventTopology.RealtimeQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            AuctionEventTopology.AuditQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            AuctionEventTopology.RealtimeQueueName,
            AuctionEventTopology.ExchangeName,
            AuctionEventTopology.BidAcceptedRoutingKey,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            AuctionEventTopology.AuditQueueName,
            AuctionEventTopology.ExchangeName,
            AuctionEventTopology.BidAcceptedRoutingKey,
            cancellationToken: cancellationToken);
    }

    public static async Task PublishEventsAsync(
        RabbitMqOptions options,
        CancellationToken cancellationToken,
        params BidAcceptedEvent[] events)
    {
        var factory = CreateConnectionFactory(options);
        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await DeclareTopologyAsync(channel, cancellationToken);

        foreach (var acceptedEvent in events)
        {
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                MessageId = acceptedEvent.EventId.ToString("D"),
                Type = acceptedEvent.EventType,
                CorrelationId = acceptedEvent.CorrelationId
            };
            await channel.BasicPublishAsync(
                AuctionEventTopology.ExchangeName,
                AuctionEventTopology.BidAcceptedRoutingKey,
                mandatory: true,
                basicProperties: properties,
                body: Encoding.UTF8.GetBytes(JsonSerializer.Serialize(acceptedEvent, JsonOptions)),
                cancellationToken: cancellationToken);
        }
    }

    public static async Task<BasicGetResult> ConsumeAndAckMessageAsync(
        IChannel channel,
        string queueName,
        Guid eventId,
        TimeSpan timeout)
    {
        var heldMessages = new List<BasicGetResult>();
        var timer = Stopwatch.StartNew();
        try
        {
            while (timer.Elapsed < timeout)
            {
                var delivery = await channel.BasicGetAsync(queueName, autoAck: false);
                if (delivery is null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50));
                    continue;
                }

                if (string.Equals(
                    delivery.BasicProperties.MessageId,
                    eventId.ToString("D"),
                    StringComparison.Ordinal))
                {
                    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
                    return delivery;
                }

                heldMessages.Add(delivery);
            }

            throw new TimeoutException($"Event {eventId} was not received from queue {queueName}.");
        }
        finally
        {
            foreach (var delivery in heldMessages.AsEnumerable().Reverse())
            {
                await channel.BasicNackAsync(
                    delivery.DeliveryTag,
                    multiple: false,
                    requeue: true);
            }
        }
    }

    public static async Task WaitForAsync(
        Func<Task<bool>> condition,
        string failureMessage,
        TimeSpan? timeout = null)
    {
        var timer = Stopwatch.StartNew();
        var maxWait = timeout ?? TimeSpan.FromSeconds(30);
        while (timer.Elapsed < maxWait)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        throw new TimeoutException(failureMessage);
    }

    public static BidAcceptedEvent CreateEvent() =>
        new(
            Guid.NewGuid(),
            AuctionEventTypes.BidAccepted,
            EventVersion: 1,
            DateTimeOffset.UtcNow,
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "rabbitmq-integration-test",
            AmountVnd: 120000,
            CurrentPriceVnd: 120000,
            BidSequence: 1);
}
