using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Database;
using Intropy.BusinessIncidentService.Outbox;

namespace Intropy.BusinessIncidentService.Endpoints;

public static class OutboxEndpoints
{
    private const int OutboxBatchSize = 100;
    private static readonly TimeSpan ClaimTimeOut = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PurgeRetention = TimeSpan.FromDays(7);

    // A batch gone wrong can be tens of thousands of incidents: each run of the outbox cron keeps
    // claiming while there is work, for at most this long, a few deliveries at a time. A batch
    // holds at most one event per incident, so sending its events at once keeps each incident's
    // events in order.
    private static readonly TimeSpan RunBudget = TimeSpan.FromSeconds(20);
    private const int Concurrency = 8;

    public static IEndpointRouteBuilder MapOutboxEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/outbox/process",
                async (IncidentRepository repository,
                    IOutboxPublisher publisher,
                    TimeProvider time,
                    ILogger<Program> logger,
                    CancellationToken ct) =>
                {
                    var started = time.GetTimestamp();
                    int delivered = 0, deferred = 0, failed = 0;

                    while (time.GetElapsedTime(started) < RunBudget)
                    {
                        var batch = await repository.ClaimOutboxBatch(OutboxBatchSize, ClaimTimeOut, ct);
                        if (batch.Count == 0)
                            break;

                        await Parallel.ForEachAsync(batch,
                            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
                            async (outboxEvent, token) =>
                            {
                                var result = await publisher.Publish(outboxEvent, token);
                                switch (result.Outcome)
                                {
                                    case DeliveryOutcome.Delivered:
                                        await repository.MarkOutboxEventPublished(outboxEvent.Id, token);
                                        Interlocked.Increment(ref delivered);
                                        break;

                                    case DeliveryOutcome.Rejected:
                                        logger.LogError(
                                            "Subscriber refused outbox event {outbox.id} for incident {business_incident.id}: {error}",
                                            outboxEvent.Id, outboxEvent.IncidentId, result.Error);
                                        await repository.GiveUpOutboxEvent(outboxEvent.Id, token);
                                        Interlocked.Increment(ref failed);
                                        break;

                                    case DeliveryOutcome.Retry when outboxEvent.AttemptCount >= IncidentRepository.MaxOutboxAttempts:
                                        logger.LogError(
                                            "Gave up outbox event {outbox.id} for incident {business_incident.id} " +
                                            "after {attempt} attempts: {error}",
                                            outboxEvent.Id, outboxEvent.IncidentId, outboxEvent.AttemptCount, result.Error);
                                        await repository.GiveUpOutboxEvent(outboxEvent.Id, token);
                                        Interlocked.Increment(ref failed);
                                        break;

                                    default:
                                        var notBefore = time.GetUtcNow() + OutboxBackoff.After(outboxEvent.AttemptCount);
                                        logger.LogWarning(
                                            "Outbox event {outbox.id} for incident {business_incident.id} not delivered " +
                                            "(attempt {attempt}), trying again after {not_before}: {error}",
                                            outboxEvent.Id, outboxEvent.IncidentId, outboxEvent.AttemptCount, notBefore,
                                            result.Error);
                                        await repository.DeferOutboxEvent(outboxEvent.Id, notBefore, token);
                                        Interlocked.Increment(ref deferred);
                                        break;
                                }
                            });
                    }

                    if (delivered + deferred + failed > 0)
                        logger.LogInformation(
                            "Outbox: {delivered} delivered, {deferred} to try again, {failed} given up",
                            delivered, deferred, failed);

                    return Results.Ok(new { delivered, deferred, failed });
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
}
