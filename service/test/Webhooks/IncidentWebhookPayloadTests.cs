using System.Text.Json;
using Intropy.BusinessIncidentService.Domain;
using Intropy.BusinessIncidentService.Models;
using Intropy.BusinessIncidentService.Webhooks;

namespace Intropy.BusinessIncidentService.Test.Webhooks;

public class IncidentWebhookPayloadTests
{
    private static readonly Guid Id = Guid.Parse("0b7d6c1e-4f9a-4e43-9f3c-2a0c6f6f5d11");
    private static readonly Guid PreviousId = Guid.Parse("5a1e0b2c-1111-4c1b-9a8e-2f7d5e6c1a0b");
    private static readonly DateTimeOffset At = new(2026, 11, 22, 14, 5, 0, TimeSpan.Zero);

    private static BusinessIncident Incident(Guid? previousId = null) => new()
    {
        Id = Id,
        PreviousId = previousId,
        Source = "order-importer",
        CeId = "order-88231",
        Subject = "order-processing",
        Description = "Order 88231 was rejected: unknown item 4711.",
        Status = IncidentStatus.Open,
        BatchId = "run-2026-11-22T14:00",
        Context = """{"OrderNo": "88231", "ItemNo": "4711"}""",
        TriggeredAt = At
    };

    [Theory]
    [InlineData(IncidentEventTypes.Triggered, "triggered")]
    [InlineData(IncidentEventTypes.Retried, "retried")]
    [InlineData(IncidentEventTypes.ResolvedAuto, "resolved")]
    [InlineData(IncidentEventTypes.ResolvedManual, "resolved")]
    public void TypeOf_MapsTheServicesEventTypes(string eventType, string expected)
    {
        Assert.Equal(expected, IncidentWebhookPayload.TypeOf(eventType, Incident()));
    }

    [Fact]
    public void TypeOf_NewIncidentNamingAPreviousOne_IsRecurred()
    {
        Assert.Equal("recurred", IncidentWebhookPayload.TypeOf(IncidentEventTypes.Triggered, Incident(PreviousId)));
    }

    [Fact]
    public void ToJson_CarriesTheWholeIncidentWithTheComponentAndNoOrganization()
    {
        var json = IncidentWebhookPayload.From(IncidentEventTypes.Triggered, At, Incident()).ToJson();
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal("triggered", root.GetProperty("type").GetString());
        Assert.Equal(At, root.GetProperty("occurredAt").GetDateTimeOffset());

        var incident = root.GetProperty("incident");
        Assert.Equal(Id, incident.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, incident.GetProperty("previousId").ValueKind);
        Assert.False(incident.TryGetProperty("customer", out _));
        Assert.False(incident.TryGetProperty("organization", out _));
        Assert.Equal("order-importer", incident.GetProperty("component").GetString());
        Assert.False(incident.TryGetProperty("source", out _));
        Assert.Equal("order-88231", incident.GetProperty("ceId").GetString());
        Assert.Equal("order-processing", incident.GetProperty("subject").GetString());
        Assert.Equal("88231", incident.GetProperty("context").GetProperty("OrderNo").GetString());
        Assert.Equal("run-2026-11-22T14:00", incident.GetProperty("batchId").GetString());
        Assert.Equal("open", incident.GetProperty("status").GetString());
        Assert.Equal(0, incident.GetProperty("retryCount").GetInt32());
        Assert.Equal(At, incident.GetProperty("triggeredAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, incident.GetProperty("resolvedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, incident.GetProperty("resolvedBy").ValueKind);
    }

    [Fact]
    public void ToJson_Recurred_NamesThePreviousIncident()
    {
        var json = IncidentWebhookPayload.From(IncidentEventTypes.Triggered, At, Incident(PreviousId)).ToJson();
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal("recurred", root.GetProperty("type").GetString());
        Assert.Equal(PreviousId, root.GetProperty("incident").GetProperty("previousId").GetGuid());
    }

    [Fact]
    public void ToJson_NoContext_IsNull()
    {
        var json = IncidentWebhookPayload.From(IncidentEventTypes.Triggered, At, Incident() with { Context = null })
            .ToJson();

        Assert.Equal(JsonValueKind.Null,
            JsonDocument.Parse(json).RootElement.GetProperty("incident").GetProperty("context").ValueKind);
    }
}
