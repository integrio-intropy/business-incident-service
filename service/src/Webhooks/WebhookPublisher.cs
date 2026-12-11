using Intropy.BusinessIncidentService.Database;
using Intropy.BusinessIncidentService.Outbox;

namespace Intropy.BusinessIncidentService.Webhooks;

/// <summary>Sends an event to the webhook, signed, with the incident as it stood after the event.</summary>
public class WebhookPublisher(WebhookSender sender, IncidentRepository repository) : IOutboxPublisher
{
    public async Task<DeliveryResult> Publish(OutboxEvent outboxEvent, CancellationToken ct = default)
    {
        var body = outboxEvent.Payload ?? await CurrentSnapshot(outboxEvent, ct);
        return await sender.Send(outboxEvent.Id.ToString(), body, ct);
    }

    /// <summary>
    /// For an event queued before the outbox kept the incident with it: the incident as it is
    /// now, the closest there is to how it stood then.
    /// </summary>
    private async Task<string> CurrentSnapshot(OutboxEvent outboxEvent, CancellationToken ct)
    {
        var incident = await repository.GetById(outboxEvent.IncidentId, ct)
                       ?? throw new InvalidOperationException($"Incident {outboxEvent.IncidentId} not found");
        return IncidentWebhookPayload.From(outboxEvent.EventType, outboxEvent.CreatedAt, incident).ToJson();
    }
}
