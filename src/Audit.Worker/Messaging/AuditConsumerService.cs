using System.Text.Json;
using Audit.Worker.Data;
using Audit.Worker.Models;
using Auction.Contracts.Events;
using Auction.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Audit.Worker.Messaging;

public sealed class AuditConsumerService(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> options,
    ILogger<AuditConsumerService> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.HostName,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            AutomaticRecoveryEnabled = false
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await DeclareTopologyAsync(channel, stoppingToken);
                await channel.BasicQosAsync(0, _options.ConsumerPrefetchCount, global: false,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    var body = delivery.Body.ToArray();
                    await HandleDeliveryAsync(channel, delivery.DeliveryTag, body, stoppingToken);
                };
                await channel.BasicConsumeAsync(
                    AuctionEventTopology.AuditQueueName,
                    autoAck: false,
                    consumer,
                    stoppingToken);

                logger.LogInformation("Audit Worker consuming queue {Queue}.",
                    AuctionEventTopology.AuditQueueName);
                var connectionClosed = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, _) =>
                {
                    connectionClosed.TrySetResult();
                    return Task.CompletedTask;
                };
                await connectionClosed.Task.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Audit Worker lost RabbitMQ connection; it will reconnect.");
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(
                        Math.Clamp(_options.PollIntervalMilliseconds, 100, 30000)), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleDeliveryAsync(
        IChannel channel,
        ulong deliveryTag,
        byte[] body,
        CancellationToken cancellationToken)
    {
        BidAcceptedEvent acceptedEvent;
        string payload;
        try
        {
            payload = System.Text.Encoding.UTF8.GetString(body);
            acceptedEvent = JsonSerializer.Deserialize<BidAcceptedEvent>(payload, JsonOptions)
                ?? throw new JsonException("The event payload was empty.");
            Validate(acceptedEvent);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            logger.LogError(exception,
                "Rejecting malformed or unsupported message from the audit queue.");
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false,
                cancellationToken: cancellationToken);
            return;
        }

        try
        {
            await PersistAuditLogAsync(acceptedEvent, payload, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not persist audit event {EventId}; requeueing.",
                acceptedEvent.EventId);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true,
                cancellationToken: cancellationToken);
            return;
        }

        await channel.BasicAckAsync(deliveryTag, multiple: false,
            cancellationToken: cancellationToken);
        logger.LogInformation("Committed audit event {EventId} ({EventType}).",
            acceptedEvent.EventId, acceptedEvent.EventType);
    }

    private async Task PersistAuditLogAsync(
        BidAcceptedEvent acceptedEvent,
        string payload,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO audit_logs
                (event_id, event_type, auction_id, bid_id, bidder_id, amount_vnd,
                 bid_sequence, occurred_at_utc, received_at_utc, payload)
            VALUES
                ({acceptedEvent.EventId}, {acceptedEvent.EventType}, {acceptedEvent.AuctionId},
                 {acceptedEvent.BidId}, {acceptedEvent.BidderId}, {acceptedEvent.AmountVnd},
                 {acceptedEvent.BidSequence}, {acceptedEvent.OccurredAtUtc},
                 {DateTimeOffset.UtcNow}, {payload}::jsonb)
            ON CONFLICT (event_id) DO NOTHING
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void Validate(BidAcceptedEvent acceptedEvent)
    {
        if (acceptedEvent.EventId == Guid.Empty || acceptedEvent.AuctionId == Guid.Empty ||
            acceptedEvent.BidId == Guid.Empty || string.IsNullOrWhiteSpace(acceptedEvent.BidderId) ||
            acceptedEvent.BidderId.Length > 100 || acceptedEvent.AmountVnd <= 0 ||
            acceptedEvent.CurrentPriceVnd != acceptedEvent.AmountVnd ||
            acceptedEvent.BidSequence <= 0 || acceptedEvent.EventVersion != 1 ||
            !string.Equals(acceptedEvent.EventType, AuctionEventTypes.BidAccepted,
                StringComparison.Ordinal) || string.IsNullOrWhiteSpace(acceptedEvent.CorrelationId))
        {
            throw new InvalidDataException("The BidAccepted event failed contract validation.");
        }
    }

    private static async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(AuctionEventTopology.ExchangeName,
            AuctionEventTopology.ExchangeType, durable: true, autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(AuctionEventTopology.AuditQueueName,
            durable: true, exclusive: false, autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(AuctionEventTopology.AuditQueueName,
            AuctionEventTopology.ExchangeName, AuctionEventTopology.BidAcceptedRoutingKey,
            cancellationToken: cancellationToken);
    }
}
