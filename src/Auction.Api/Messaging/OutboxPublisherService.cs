using System.Text;
using System.Text.Json;
using Auction.Api.Data;
using Auction.Contracts.Events;
using Auction.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Auction.Api.Messaging;

public sealed class OutboxPublisherService(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> options,
    ILogger<OutboxPublisherService> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.HostName,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            AutomaticRecoveryEnabled = true
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(
                    new CreateChannelOptions(
                        publisherConfirmationsEnabled: true,
                        publisherConfirmationTrackingEnabled: true),
                    stoppingToken);
                await DeclareTopologyAsync(channel, stoppingToken);
                logger.LogInformation("Outbox publisher connected to RabbitMQ at {Host}:{Port}.",
                    _options.HostName, _options.Port);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var published = await PublishPendingAsync(channel, stoppingToken);
                    if (published == 0)
                    {
                        await Task.Delay(PollInterval, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Outbox publisher could not reach RabbitMQ or publish a batch; it will retry.");
                await DelayAfterFailureAsync(stoppingToken);
            }
        }
    }

    private TimeSpan PollInterval => TimeSpan.FromMilliseconds(
        Math.Clamp(_options.PollIntervalMilliseconds, 100, 30000));

    private static string ReadCorrelationId(string payload, Guid eventId)
    {
        var acceptedEvent = JsonSerializer.Deserialize<BidAcceptedEvent>(
            payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return string.IsNullOrWhiteSpace(acceptedEvent?.CorrelationId)
            ? eventId.ToString("D")
            : acceptedEvent.CorrelationId;
    }

    private async Task<int> PublishPendingAsync(IChannel channel, CancellationToken cancellationToken)
    {
        List<PendingOutboxMessage> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
            var now = DateTimeOffset.UtcNow;
            pending = await database.OutboxMessages
                .AsNoTracking()
                .Where(message => message.PublishedAtUtc == null && message.NextAttemptAtUtc <= now)
                .OrderBy(message => message.OccurredAtUtc)
                .Take(50)
                .Select(message => new PendingOutboxMessage(
                    message.EventId,
                    message.RoutingKey,
                    message.EventType,
                    message.Payload,
                    message.RetryCount))
                .ToListAsync(cancellationToken);
        }

        var publishedCount = 0;
        foreach (var message in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var properties = new BasicProperties
                {
                    ContentType = "application/json",
                    DeliveryMode = DeliveryModes.Persistent,
                    MessageId = message.EventId.ToString("D"),
                    Type = message.EventType,
                    CorrelationId = ReadCorrelationId(message.Payload, message.EventId)
                };
                await channel.BasicPublishAsync(
                    AuctionEventTopology.ExchangeName,
                    message.RoutingKey,
                    mandatory: true,
                    basicProperties: properties,
                    body: Encoding.UTF8.GetBytes(message.Payload),
                    cancellationToken: cancellationToken);

                await using var scope = scopeFactory.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
                var outboxMessage = await database.OutboxMessages
                    .SingleOrDefaultAsync(item => item.EventId == message.EventId, cancellationToken);
                if (outboxMessage is not null && outboxMessage.PublishedAtUtc is null)
                {
                    outboxMessage.PublishedAtUtc = DateTimeOffset.UtcNow;
                    outboxMessage.LastError = null;
                    await database.SaveChangesAsync(cancellationToken);
                }

                publishedCount++;
                logger.LogInformation("Published outbox event {EventId} ({EventType}).",
                    message.EventId, message.EventType);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                await RecordFailureAsync(message.EventId, message.RetryCount, exception, cancellationToken);
                logger.LogWarning(exception, "Publishing outbox event {EventId} failed.", message.EventId);
                throw;
            }
        }

        return publishedCount;
    }

    private async Task RecordFailureAsync(
        Guid eventId,
        int retryCount,
        Exception exception,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
        var message = await database.OutboxMessages
            .SingleOrDefaultAsync(item => item.EventId == eventId, cancellationToken);
        if (message is null || message.PublishedAtUtc is not null)
        {
            return;
        }

        message.RetryCount = checked(retryCount + 1);
        message.LastError = exception.Message.Length <= 2000
            ? exception.Message
            : exception.Message[..2000];
        var delaySeconds = Math.Min(
            _options.MaximumRetryDelaySeconds,
            Math.Pow(2, Math.Min(message.RetryCount, 10)));
        message.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
        await database.SaveChangesAsync(cancellationToken);
    }

    private async Task DelayAfterFailureAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(PollInterval, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    internal static async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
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

    private sealed record PendingOutboxMessage(
        Guid EventId,
        string RoutingKey,
        string EventType,
        string Payload,
        int RetryCount);
}
