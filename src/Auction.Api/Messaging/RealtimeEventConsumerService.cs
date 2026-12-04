using System.Text;
using System.Text.Json;
using Auction.Api.Hubs;
using Auction.Contracts.Events;
using Auction.Contracts.Messaging;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Auction.Api.Messaging;

public sealed class RealtimeEventConsumerService(
    IHubContext<AuctionHub> hubContext,
    IOptions<RabbitMqOptions> options,
    ILogger<RealtimeEventConsumerService> logger) : BackgroundService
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
                await using var channel = await connection.CreateChannelAsync(
                    cancellationToken: stoppingToken);
                await OutboxPublisherService.DeclareTopologyAsync(channel, stoppingToken);
                await channel.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: _options.ConsumerPrefetchCount,
                    global: false,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    var body = delivery.Body.ToArray();
                    await HandleDeliveryAsync(channel, delivery.DeliveryTag, body, stoppingToken);
                };
                await channel.BasicConsumeAsync(
                    AuctionEventTopology.RealtimeQueueName,
                    autoAck: false,
                    consumer,
                    stoppingToken);

                logger.LogInformation("Realtime consumer connected to queue {Queue}.",
                    AuctionEventTopology.RealtimeQueueName);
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
                    "Realtime consumer lost RabbitMQ connection; it will reconnect.");
                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private TimeSpan PollInterval => TimeSpan.FromMilliseconds(
        Math.Clamp(_options.PollIntervalMilliseconds, 100, 30000));

    private async Task HandleDeliveryAsync(
        IChannel channel,
        ulong deliveryTag,
        byte[] body,
        CancellationToken cancellationToken)
    {
        BidAcceptedEvent acceptedEvent;
        try
        {
            var payload = Encoding.UTF8.GetString(body);
            acceptedEvent = JsonSerializer.Deserialize<BidAcceptedEvent>(payload, JsonOptions)
                ?? throw new JsonException("The event payload was empty.");
            Validate(acceptedEvent);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            logger.LogError(exception, "Rejecting malformed or unsupported realtime event.");
            await channel.BasicNackAsync(
                deliveryTag,
                multiple: false,
                requeue: false,
                cancellationToken: cancellationToken);
            return;
        }

        try
        {
            await hubContext.Clients
                .Group(AuctionHub.GetGroupName(acceptedEvent.AuctionId))
                .SendAsync("BidAccepted", acceptedEvent, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception,
                "Could not forward realtime event {EventId} for auction {AuctionId}; requeueing.",
                acceptedEvent.EventId,
                acceptedEvent.AuctionId);
            await channel.BasicNackAsync(
                deliveryTag,
                multiple: false,
                requeue: true,
                cancellationToken: cancellationToken);
            return;
        }

        await channel.BasicAckAsync(
            deliveryTag,
            multiple: false,
            cancellationToken: cancellationToken);
        logger.LogInformation(
            "Forwarded event {EventId} for auction {AuctionId}, sequence {BidSequence}, correlation {CorrelationId}.",
            acceptedEvent.EventId,
            acceptedEvent.AuctionId,
            acceptedEvent.BidSequence,
            acceptedEvent.CorrelationId);
    }

    private static void Validate(BidAcceptedEvent acceptedEvent)
    {
        if (acceptedEvent.EventId == Guid.Empty ||
            acceptedEvent.AuctionId == Guid.Empty ||
            acceptedEvent.BidId == Guid.Empty ||
            string.IsNullOrWhiteSpace(acceptedEvent.BidderId) ||
            acceptedEvent.AmountVnd <= 0 ||
            acceptedEvent.CurrentPriceVnd != acceptedEvent.AmountVnd ||
            acceptedEvent.BidSequence <= 0 ||
            acceptedEvent.EventVersion != 1 ||
            !string.Equals(acceptedEvent.EventType, AuctionEventTypes.BidAccepted,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("The BidAccepted event failed contract validation.");
        }
    }
}
