using System.Text.Json;
using Dapper;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Domain;
using Intropy.BusinessIncidentService.Models;
using Intropy.BusinessIncidentService.Webhooks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Intropy.BusinessIncidentService.Database;

/// <summary>The outbox row's destination: the install's subscriber (<see cref="SubscriberTypes"/>).</summary>
public static class OutboxDestination
{
    public const string Notifications = SubscriberTypes.Notifications;
    public const string Webhook = SubscriberTypes.Webhook;
}

public sealed record WebhookOutboxEvent(Guid Id, Guid IncidentId, string Payload, int AttemptCount);

public class IncidentRepository(NpgsqlDataSource dataSource, IOptions<SubscriberOptions> subscriber)
{
    public async Task<(Guid id, bool wasInserted)> UpsertTriggered(TriggeredCommand cmd, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var previousId = await FindPreviousClosedIncident(conn, tx, cmd.Customer, cmd.Source, cmd.CeId, ct);
        var contextJson = cmd.Context != null ? JsonSerializer.Serialize(cmd.Context) : null;

        var result = await conn.QuerySingleAsync<(Guid id, bool was_inserted, int retry_count)>(
            new CommandDefinition(
                $"""
                INSERT INTO business_incident
                    (previous_id, customer, source, ce_id, subject, description,
                     status, batch_id, context, retry_count, triggered_at)
                VALUES
                    (@PreviousId, @Customer, @Source, @CeId, @Subject, @Description,
                     @OpenStatus::incident_status, @BatchId, @Context::jsonb, 0, @TriggeredAt)
                ON CONFLICT (customer, source, ce_id) WHERE status = '{IncidentStatus.Open}' DO UPDATE SET
                    retry_count     = business_incident.retry_count + 1,
                    last_retried_at = EXCLUDED.triggered_at
                RETURNING id, (xmax = 0) AS was_inserted, retry_count
                """,
                new
                {
                    PreviousId = previousId,
                    cmd.Customer, cmd.Source, cmd.CeId, cmd.Subject, cmd.Description, cmd.BatchId,
                    Context = contextJson,
                    TriggeredAt = cmd.Time,
                    OpenStatus = IncidentStatus.Open
                },
                transaction: tx, cancellationToken: ct));

        if (result.was_inserted)
            await WriteInsertEvents(conn, tx, result.id, previousId, cmd, ct);
        else
            await WriteRetryEvents(conn, tx, result.id, cmd, ct);

        await tx.CommitAsync(ct);
        return (result.id, result.was_inserted);
    }

    public async Task<bool> ResolveAuto(ResolvedCommand cmd, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var incidentId = await conn.QuerySingleOrDefaultAsync<Guid?>(
            new CommandDefinition(
                """
                UPDATE business_incident
                SET status = @ResolvedStatus::incident_status, resolved_at = @Time, resolved_by = @ResolvedByAuto
                WHERE customer = @Customer AND source = @Source AND ce_id = @CeId
                  AND status = @OpenStatus::incident_status
                RETURNING id
                """,
                new
                {
                    cmd.Customer, cmd.Source, cmd.CeId, cmd.Time,
                    ResolvedStatus = IncidentStatus.Resolved,
                    OpenStatus = IncidentStatus.Open,
                    ResolvedByAuto = ResolvedBy.Auto
                },
                transaction: tx, cancellationToken: ct));

        if (incidentId == null)
        {
            await tx.CommitAsync(ct);
            return false;
        }

        await WriteResolveEvents(conn, tx, incidentId.Value, IncidentEventTypes.ResolvedAuto, null, cmd.Time, ct);

        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> ResolveManual(Guid id, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var now = DateTimeOffset.UtcNow;
        var affected = await conn.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE business_incident
                SET status = @ResolvedStatus::incident_status, resolved_at = @Now, resolved_by = @ResolvedByManual
                WHERE id = @Id AND status = @OpenStatus::incident_status
                """,
                new
                {
                    Id = id, Now = now,
                    ResolvedStatus = IncidentStatus.Resolved,
                    OpenStatus = IncidentStatus.Open,
                    ResolvedByManual = ResolvedBy.Manual
                },
                transaction: tx, cancellationToken: ct));

        if (affected == 0)
        {
            await tx.CommitAsync(ct);
            return false;
        }

        await WriteResolveEvents(conn, tx, id, IncidentEventTypes.ResolvedManual, null, now, ct);

        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<BusinessIncident?> GetById(Guid id, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<BusinessIncident>(
            new CommandDefinition(
                "SELECT * FROM business_incident WHERE id = @Id",
                new { Id = id }, cancellationToken: ct));
    }

    public async Task<(List<BusinessIncident> items, int total)> List(
        string? source, string? status,
        int page, int pageSize, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);

        var (where, parameters) = BuildWhereClause(source, status);
        var whereClause = where.Length > 0 ? $"WHERE {where}" : "";

        var offset = (page - 1) * pageSize;
        parameters.Add("Offset", offset);
        parameters.Add("PageSize", pageSize);

        await using var multi = await conn.QueryMultipleAsync(
            new CommandDefinition(
                $"""
                 SELECT COUNT(*) FROM business_incident {whereClause};
                 SELECT * FROM business_incident {whereClause} ORDER BY triggered_at DESC OFFSET @Offset LIMIT @PageSize
                 """,
                parameters, cancellationToken: ct));

        var total = await multi.ReadSingleAsync<int>();
        var items = (await multi.ReadAsync<BusinessIncident>()).ToList();

        return (items, total);
    }

    public async Task<List<IncidentEvent>> GetEvents(Guid incidentId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<IncidentEvent>(
            new CommandDefinition(
                "SELECT * FROM incident_event WHERE incident_id = @IncidentId ORDER BY occurred_at",
                new { IncidentId = incidentId }, cancellationToken: ct))).ToList();
    }

    public async Task<List<(Guid id, Guid incidentId, string eventType)>> ClaimOutboxBatch(
        int batchSize, TimeSpan claimTimeout, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<(Guid id, Guid incident_id, string event_type)>(
            new CommandDefinition(
                """
                UPDATE outbox_event
                SET claimed_at = now(),
                    attempt_count = attempt_count + 1
                WHERE id IN (
                    SELECT id FROM outbox_event
                    WHERE destination = @Destination
                      AND published_at IS NULL
                      AND failed_at IS NULL
                      AND attempt_count < 10
                      AND (claimed_at IS NULL OR claimed_at < now() - @ClaimTimeout::interval)
                    ORDER BY created_at
                    LIMIT @BatchSize
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING id, incident_id, event_type
                """,
                new
                {
                    BatchSize = batchSize, ClaimTimeout = claimTimeout,
                    Destination = OutboxDestination.Notifications
                },
                cancellationToken: ct))).ToList();
    }

    /// <summary>
    /// Claims the webhook deliveries that are due: not delivered, not refused, not
    /// claimed by another pod (or the claim timed out) and past their backoff.
    /// </summary>
    public async Task<List<WebhookOutboxEvent>> ClaimWebhookBatch(
        int batchSize, TimeSpan claimTimeout, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<(Guid id, Guid incident_id, string payload, int attempt_count)>(
            new CommandDefinition(
                """
                UPDATE outbox_event
                SET claimed_at = now(),
                    attempt_count = attempt_count + 1
                WHERE id IN (
                    SELECT id FROM outbox_event
                    WHERE destination = @Destination
                      AND published_at IS NULL
                      AND failed_at IS NULL
                      AND attempt_count < 10
                      AND (not_before IS NULL OR not_before <= now())
                      AND (claimed_at IS NULL OR claimed_at < now() - @ClaimTimeout::interval)
                    ORDER BY created_at
                    LIMIT @BatchSize
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING id, incident_id, payload::text, attempt_count
                """,
                new
                {
                    BatchSize = batchSize, ClaimTimeout = claimTimeout,
                    Destination = OutboxDestination.Webhook
                },
                cancellationToken: ct)))
            .Select(r => new WebhookOutboxEvent(r.id, r.incident_id, r.payload, r.attempt_count))
            .ToList();
    }

    /// <summary>Tries a delivery again no sooner than <paramref name="notBefore"/>.</summary>
    public async Task DeferOutboxEvent(Guid id, DateTimeOffset notBefore, string? error,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE outbox_event
                SET claimed_at = NULL, not_before = @NotBefore, last_error = @Error
                WHERE id = @Id
                """,
                new { Id = id, NotBefore = notBefore, Error = error }, cancellationToken: ct));
    }

    /// <summary>Gives a delivery up for good: the receiver refused it.</summary>
    public async Task MarkOutboxEventFailed(Guid id, string? error, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE outbox_event SET failed_at = now(), claimed_at = NULL, last_error = @Error WHERE id = @Id",
                new { Id = id, Error = error }, cancellationToken: ct));
    }

    public async Task MarkOutboxEventPublished(Guid id, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE outbox_event SET published_at = now() WHERE id = @Id",
                new { Id = id }, cancellationToken: ct));
    }

    public async Task ReleaseOutboxClaim(Guid id, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE outbox_event SET claimed_at = NULL WHERE id = @Id",
                new { Id = id }, cancellationToken: ct));
    }

    public async Task<int> PurgePublishedOutboxEvents(TimeSpan retention, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(
            new CommandDefinition(
                "DELETE FROM outbox_event WHERE published_at IS NOT NULL AND published_at < now() - @Retention::interval",
                new { Retention = retention }, cancellationToken: ct));
    }

    // --- Private helpers ---

    private static async Task<Guid?> FindPreviousClosedIncident(
        NpgsqlConnection conn, NpgsqlTransaction tx, string customer, string source, string ceId,
        CancellationToken ct)
    {
        return await conn.QuerySingleOrDefaultAsync<Guid?>(
            new CommandDefinition(
                """
                SELECT id FROM business_incident
                WHERE customer = @Customer AND source = @Source AND ce_id = @CeId
                  AND status = @ResolvedStatus::incident_status
                ORDER BY resolved_at DESC
                LIMIT 1
                """,
                new { Customer = customer, Source = source, CeId = ceId, ResolvedStatus = IncidentStatus.Resolved },
                transaction: tx, cancellationToken: ct));
    }

    private async Task WriteInsertEvents(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid id, Guid? previousId, TriggeredCommand cmd, CancellationToken ct)
    {
        await InsertIncidentEvent(conn, tx, id, IncidentEventTypes.Triggered, null, cmd.Time, ct);

        if (previousId.HasValue)
        {
            var metadata = JsonSerializer.Serialize(new RecurredMetadata(previousId.Value));
            await InsertIncidentEvent(conn, tx, id, IncidentEventTypes.Recurred, metadata, cmd.Time, ct);
        }

        await QueueForSubscriber(conn, tx, id, IncidentEventTypes.Triggered, cmd.Time, ct);
    }

    private async Task WriteRetryEvents(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid id, TriggeredCommand cmd, CancellationToken ct)
    {
        var metadata = JsonSerializer.Serialize(new RetriedMetadata(cmd.Time));
        await InsertIncidentEvent(conn, tx, id, IncidentEventTypes.Retried, metadata, cmd.Time, ct);
        await QueueForSubscriber(conn, tx, id, IncidentEventTypes.Retried, cmd.Time, ct);
    }

    private async Task WriteResolveEvents(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid id, string eventType, string? metadata, DateTimeOffset time, CancellationToken ct)
    {
        await InsertIncidentEvent(conn, tx, id, eventType, metadata, time, ct);
        await QueueForSubscriber(conn, tx, id, eventType, time, ct);
    }

    /// <summary>
    /// Queues the event for the install's one subscriber, in the event's own transaction: a
    /// notification for the Dapr queue, or a webhook delivery carrying the incident as it
    /// stands now. Only the chosen subscriber is fed.
    /// </summary>
    private async Task QueueForSubscriber(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid incidentId, string eventType, DateTimeOffset occurredAt, CancellationToken ct)
    {
        if (subscriber.Value.UsesWebhook)
            await QueueWebhook(conn, tx, incidentId, eventType, occurredAt, ct);
        else
            await InsertOutboxEvent(conn, tx, incidentId, eventType, ct);
    }

    private static async Task QueueWebhook(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid incidentId, string eventType, DateTimeOffset occurredAt, CancellationToken ct)
    {

        var incident = await conn.QuerySingleAsync<BusinessIncident>(
            new CommandDefinition(
                "SELECT * FROM business_incident WHERE id = @Id",
                new { Id = incidentId }, transaction: tx, cancellationToken: ct));

        var payload = IncidentWebhookPayload.From(eventType, occurredAt, incident).ToJson();

        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO outbox_event (incident_id, event_type, destination, payload)
                VALUES (@IncidentId, @EventType, @Destination, @Payload::jsonb)
                """,
                new
                {
                    IncidentId = incidentId, EventType = eventType,
                    Destination = OutboxDestination.Webhook, Payload = payload
                },
                transaction: tx, cancellationToken: ct));
    }

    private static async Task InsertIncidentEvent(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid incidentId, string eventType, string? metadata, DateTimeOffset occurredAt, CancellationToken ct)
    {
        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO incident_event (incident_id, event_type, metadata, occurred_at)
                VALUES (@IncidentId, @EventType, @Metadata::jsonb, @OccurredAt)
                """,
                new { IncidentId = incidentId, EventType = eventType, Metadata = metadata, OccurredAt = occurredAt },
                transaction: tx, cancellationToken: ct));
    }

    private static async Task InsertOutboxEvent(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid incidentId, string eventType, CancellationToken ct)
    {
        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO outbox_event (incident_id, event_type, destination)
                VALUES (@IncidentId, @EventType, @Destination)
                """,
                new { IncidentId = incidentId, EventType = eventType, Destination = OutboxDestination.Notifications },
                transaction: tx, cancellationToken: ct));
    }

    private static (string where, DynamicParameters parameters) BuildWhereClause(
        string? source, string? status)
    {
        var conditions = new List<string>();
        var parameters = new DynamicParameters();

        if (!string.IsNullOrEmpty(source)) { conditions.Add("source = @Source"); parameters.Add("Source", source); }
        if (!string.IsNullOrEmpty(status)) { conditions.Add("status = @Status::incident_status"); parameters.Add("Status", status); }

        return (string.Join(" AND ", conditions), parameters);
    }
}
