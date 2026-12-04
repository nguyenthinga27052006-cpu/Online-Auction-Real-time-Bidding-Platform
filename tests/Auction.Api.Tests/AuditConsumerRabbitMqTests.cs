using Audit.Worker.Data;
using Audit.Worker.Messaging;
using Auction.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auction.Api.Tests;

[Collection(Stage4RabbitMqIntegrationCollection.Name)]
public sealed class AuditConsumerRabbitMqTests
{
    [RabbitMqIntegrationFact]
    public async Task PersistsAndAcknowledgesEventsWhileDeduplicatingRepeatedEventIds()
    {
        var options = RabbitMqIntegrationTestSupport.CreateRabbitMqOptions();
        var acceptedEvent = RabbitMqIntegrationTestSupport.CreateEvent();
        var markerEvent = RabbitMqIntegrationTestSupport.CreateEvent();
        await using var databaseProvider =
            RabbitMqIntegrationTestSupport.CreateAuditDatabaseProvider();
        await using (var scope = databaseProvider.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            await database.Database.MigrateAsync();
        }

        using var consumer = new AuditConsumerService(
            databaseProvider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options),
            NullLogger<AuditConsumerService>.Instance);
        await consumer.StartAsync(CancellationToken.None);
        try
        {
            await RabbitMqIntegrationTestSupport.PublishEventsAsync(
                options,
                CancellationToken.None,
                acceptedEvent);
            await WaitForAuditEventAsync(databaseProvider, acceptedEvent.EventId);

            await RabbitMqIntegrationTestSupport.PublishEventsAsync(
                options,
                CancellationToken.None,
                acceptedEvent,
                markerEvent);
            await WaitForAuditEventAsync(databaseProvider, markerEvent.EventId);

            await using var verifyScope = databaseProvider.CreateAsyncScope();
            var verifyDatabase = verifyScope.ServiceProvider.GetRequiredService<AuditDbContext>();
            Assert.Equal(
                1,
                await verifyDatabase.AuditLogs
                    .AsNoTracking()
                    .CountAsync(log => log.EventId == acceptedEvent.EventId));
            Assert.Equal(
                1,
                await verifyDatabase.AuditLogs
                    .AsNoTracking()
                    .CountAsync(log => log.EventId == markerEvent.EventId));
        }
        finally
        {
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await consumer.StopAsync(stopTimeout.Token);
        }
    }

    private static async Task WaitForAuditEventAsync(
        IServiceProvider serviceProvider,
        Guid eventId)
    {
        await RabbitMqIntegrationTestSupport.WaitForAsync(async () =>
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            return await database.AuditLogs
                .AsNoTracking()
                .AnyAsync(log => log.EventId == eventId);
        }, $"Audit Worker did not persist event {eventId}.");
    }
}
