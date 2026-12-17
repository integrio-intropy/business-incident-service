using System.Text.Json;
using System.Text.Json.Serialization;
using Intropy.BusinessIncidentService.Domain;
using Intropy.BusinessIncidentService.Models;

namespace Intropy.BusinessIncidentService.Webhooks;

/// <summary>
/// The webhook's body: the lifecycle event and the whole incident as it stood after it, with the
/// component in place of the source, so the subscriber never has to call back. It doesn't name
/// the organization: the subscriber knows the install's organization from the URL and the secret, and
/// trusts nothing the body says about it.
/// </summary>
public sealed record IncidentWebhookPayload(
    string Type,
    DateTimeOffset OccurredAt,
    WebhookIncident Incident)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public const string Triggered = "triggered";
    public const string Retried = "retried";
    public const string Resolved = "resolved";
    public const string Recurred = "recurred";

    /// <summary>
    /// The webhook's type for one of the service's own event types. A new incident that
    /// names a previous one is <c>recurred</c>; manual and automatic resolving are both
    /// <c>resolved</c>, told apart by <c>resolvedBy</c>.
    /// </summary>
    public static string TypeOf(string incidentEventType, BusinessIncident incident) => incidentEventType switch
    {
        IncidentEventTypes.Triggered => incident.PreviousId.HasValue ? Recurred : Triggered,
        IncidentEventTypes.Recurred => Recurred,
        IncidentEventTypes.Retried => Retried,
        IncidentEventTypes.ResolvedAuto or IncidentEventTypes.ResolvedManual => Resolved,
        _ => throw new ArgumentOutOfRangeException(nameof(incidentEventType), incidentEventType,
            "No webhook type for this event type")
    };

    public static IncidentWebhookPayload From(string incidentEventType, DateTimeOffset occurredAt,
        BusinessIncident incident) =>
        new(TypeOf(incidentEventType, incident), occurredAt, WebhookIncident.From(incident));

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

public sealed record WebhookIncident(
    Guid Id,
    Guid? PreviousId,
    string Component,
    string CeId,
    string Subject,
    string Description,
    Dictionary<string, string>? Context,
    string? BatchId,
    string Status,
    int RetryCount,
    DateTimeOffset TriggeredAt,
    DateTimeOffset? LastRetriedAt,
    DateTimeOffset? ResolvedAt,
    string? ResolvedBy)
{
    public static WebhookIncident From(BusinessIncident i) => new(
        Id: i.Id,
        PreviousId: i.PreviousId,
        Component: i.Source,
        CeId: i.CeId,
        Subject: i.Subject,
        Description: i.Description,
        Context: i.Context == null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(i.Context),
        BatchId: i.BatchId,
        Status: i.Status,
        RetryCount: i.RetryCount,
        TriggeredAt: i.TriggeredAt,
        LastRetriedAt: i.LastRetriedAt,
        ResolvedAt: i.ResolvedAt,
        ResolvedBy: i.ResolvedBy);
}
