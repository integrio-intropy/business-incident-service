using CloudNative.CloudEvents;
using CloudNative.CloudEvents.SystemTextJson;
using Dapr.Client;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Database;
using Intropy.BusinessIncidentService.Domain;
using Intropy.BusinessIncidentService.Webhooks;
using Intropy.Contracts.BusinessIncidentService;
using Microsoft.Extensions.Options;

namespace Intropy.BusinessIncidentService.Endpoints;

public static class OutboxEndpoints
{
    private const int OutboxBatchSize = 100;
    private static readonly TimeSpan ClaimTimeOut = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PurgeRetention = TimeSpan.FromDays(7);

    // A batch gone wrong can be tens of thousands of incidents: each run of the webhook cron keeps
    // claiming while there is work, for at most this long, a few deliveries at a time.
    private static readonly TimeSpan WebhookRunBudget = TimeSpan.FromSeconds(20);
    private const int WebhookConcurrency = 8;
    private static readonly CloudEventFormatter CloudEventFormatter = new JsonEventFormatter();

    private static readonly Dictionary<string, string> EventTypeMap = new()
    {
        [IncidentEventTypes.Triggered] = EventTypes.NotificationTriggered,
        [IncidentEventTypes.Retried] = EventTypes.NotificationRetried,
        [IncidentEventTypes.ResolvedAuto] = EventTypes.NotificationResolved,
        [IncidentEventTypes.ResolvedManual] = EventTypes.NotificationResolved,
        [IncidentEventTypes.Recurred] = EventTypes.NotificationRecurred
    };

    public static IEndpointRouteBuilder MapOutboxEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/outbox/process",
                async (IncidentRepository repository,
                    DaprClient dapr,
                    IOptions<DaprComponentsConfig> daprConfig,
                    ILogger<Program> logger) =>
                {
                    var config = daprConfig.Value;
                    var batch = await repository.ClaimOutboxBatch(OutboxBatchSize, ClaimTimeOut);

                    foreach (var (id, incidentId, eventType) in batch)
                    {
                        var cloudEvent = CreateEvent(id, incidentId, eventType);
                        var bytes = CloudEventFormatter.EncodeStructuredModeMessage(cloudEvent, out _);

                        try
                        {
                            await dapr.PublishByteEventAsync(
                                config.NotificationPubSubName!,
                                config.NotificationTopicName!,
                                bytes,
                                "application/cloudevents+json");

                            await repository.MarkOutboxEventPublished(id);
                        }
                        catch (Exception ex)
                        {
                            logger.LogError(ex,
                                "Failed to publish outbox event {outbox.id} for incident {business_incident.id}, " +
                                "claim will expire for retry",
                                id, incidentId);

                            await repository.ReleaseOutboxClaim(id);
                        }
                    }

                    return Results.Ok();
                })
            .ExcludeFromDescription()
            .RequireHost($"*:{Ports.Internal}");

        endpoints.MapPost("/outbox/webhook",
                async (IncidentRepository repository,
                    WebhookSender sender,
                    TimeProvider time,
                    ILogger<Program> logger,
                    CancellationToken ct) =>
                {
                    var started = time.GetTimestamp();
                    int delivered = 0, deferred = 0, rejected = 0;

                    while (time.GetElapsedTime(started) < WebhookRunBudget)
                    {
                        var batch = await repository.ClaimWebhookBatch(OutboxBatchSize, ClaimTimeOut, ct);
                        if (batch.Count == 0)
                            break;

                        await Parallel.ForEachAsync(batch,
                            new ParallelOptions { MaxDegreeOfParallelism = WebhookConcurrency, CancellationToken = ct },
                            async (delivery, token) =>
                            {
                                var result = await sender.Send(delivery.Id.ToString(), delivery.Payload, token);
                                switch (result.Outcome)
                                {
                                    case DeliveryOutcome.Delivered:
                                        await repository.MarkOutboxEventPublished(delivery.Id, token);
                                        Interlocked.Increment(ref delivered);
                                        break;
                                    case DeliveryOutcome.Rejected:
                                        logger.LogError(
                                            "Subscriber refused webhook {outbox.id} for incident {business_incident.id}: {error}",
                                            delivery.Id, delivery.IncidentId, result.Error);
                                        await repository.MarkOutboxEventFailed(delivery.Id, result.Error, token);
                                        Interlocked.Increment(ref rejected);
                                        break;
                                    default:
                                        var notBefore = time.GetUtcNow() + WebhookSender.Backoff(delivery.AttemptCount);
                                        logger.LogWarning(
                                            "Webhook {outbox.id} for incident {business_incident.id} not delivered " +
                                            "(attempt {attempt}), trying again after {not_before}: {error}",
                                            delivery.Id, delivery.IncidentId, delivery.AttemptCount, notBefore, result.Error);
                                        await repository.DeferOutboxEvent(delivery.Id, notBefore, result.Error, token);
                                        Interlocked.Increment(ref deferred);
                                        break;
                                }
                            });
                    }

                    if (delivered + deferred + rejected > 0)
                        logger.LogInformation(
                            "Webhook: {delivered} delivered, {deferred} to try again, {rejected} refused",
                            delivered, deferred, rejected);

                    return Results.Ok(new { delivered, deferred, rejected });
                })
            .ExcludeFromDescription()
            .RequireHost($"*:{Ports.Internal}");

        endpoints.MapPost("/outbox/purge",
                async (IncidentRepository repository, ILogger<Program> logger) =>
                {
                    var deleted = await repository.PurgePublishedOutboxEvents(PurgeRetention);
                    logger.LogInformation("Purged {purge_count} published outbox events", deleted);
                    return Results.Ok(new { deleted });
                })
            .ExcludeFromDescription()
            .RequireHost($"*:{Ports.Internal}");

        return endpoints;
    }

    private static CloudEvent CreateEvent(Guid id, Guid incidentId, string eventType)
    {
        return new CloudEvent
        {
            Source = new Uri("urn:intropy:businessincidentservice"),
            Type = EventTypeMap.GetValueOrDefault(eventType, eventType),
            Id = id.ToString(),
            Subject = incidentId.ToString(),
            Time = DateTimeOffset.UtcNow
        };
    }
}