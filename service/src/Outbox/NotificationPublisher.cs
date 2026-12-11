using CloudNative.CloudEvents;
using CloudNative.CloudEvents.SystemTextJson;
using Dapr.Client;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Database;
using Intropy.BusinessIncidentService.Domain;
using Intropy.Contracts.BusinessIncidentService;
using Microsoft.Extensions.Options;

namespace Intropy.BusinessIncidentService.Outbox;

/// <summary>
/// Publishes an event to the Dapr notification queue: a CloudEvent naming the incident, which
/// the integration reading the queue fetches from the query API.
/// </summary>
public class NotificationPublisher(DaprClient dapr, IOptions<DaprComponentsConfig> config, TimeProvider time)
    : IOutboxPublisher
{
    private static readonly CloudEventFormatter Formatter = new JsonEventFormatter();

    private static readonly Dictionary<string, string> EventTypeMap = new()
    {
        [IncidentEventTypes.Triggered] = EventTypes.NotificationTriggered,
        [IncidentEventTypes.Retried] = EventTypes.NotificationRetried,
        [IncidentEventTypes.ResolvedAuto] = EventTypes.NotificationResolved,
        [IncidentEventTypes.ResolvedManual] = EventTypes.NotificationResolved,
        [IncidentEventTypes.Recurred] = EventTypes.NotificationRecurred
    };

    public async Task<DeliveryResult> Publish(OutboxEvent outboxEvent, CancellationToken ct = default)
    {
        var bytes = Formatter.EncodeStructuredModeMessage(CreateEvent(outboxEvent), out _);
        try
        {
            await dapr.PublishByteEventAsync(
                config.Value.NotificationPubSubName!,
                config.Value.NotificationTopicName!,
                bytes,
                "application/cloudevents+json",
                cancellationToken: ct);
            return new DeliveryResult(DeliveryOutcome.Delivered);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Dapr or the broker is down: tried again later, with the same CloudEvent ID.
            return new DeliveryResult(DeliveryOutcome.Retry, ex.Message);
        }
    }

    public CloudEvent CreateEvent(OutboxEvent outboxEvent) => new()
    {
        Source = new Uri("urn:intropy:businessincidentservice"),
        Type = EventTypeMap.GetValueOrDefault(outboxEvent.EventType, outboxEvent.EventType),
        Id = outboxEvent.Id.ToString(),
        Subject = outboxEvent.IncidentId.ToString(),
        Time = time.GetUtcNow()
    };
}
