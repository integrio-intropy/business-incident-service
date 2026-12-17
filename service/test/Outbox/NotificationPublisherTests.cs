using Dapr.Client;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Database;
using Intropy.BusinessIncidentService.Domain;
using Intropy.BusinessIncidentService.Outbox;
using Intropy.Contracts.BusinessIncidentService;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Intropy.BusinessIncidentService.Test.Outbox;

public class NotificationPublisherTests
{
    private static readonly OutboxEvent Event = new(
        Guid.Parse("0c8a6a0e-6a0b-4f0e-9d9b-1d1f2b3c4d5e"),
        Guid.Parse("6f1c2b9e-3d4a-4c1b-9a8e-2f7d5e6c1a0b"),
        IncidentEventTypes.ResolvedManual,
        DateTimeOffset.UnixEpoch,
        Payload: null,
        AttemptCount: 1);

    private readonly DaprClient _dapr = Substitute.For<DaprClient>();

    private NotificationPublisher Publisher() => new(_dapr,
        Options.Create(new DaprComponentsConfig
        {
            InternalPubSubName = "internal", InternalTopicName = "internal",
            NotificationPubSubName = "notifications", NotificationTopicName = "incident-notifications"
        }),
        TimeProvider.System);

    [Fact]
    public async Task Publish_SendsACloudEventNamingTheIncident()
    {
        var result = await Publisher().Publish(Event);

        Assert.Equal(DeliveryOutcome.Delivered, result.Outcome);
        await _dapr.Received(1).PublishByteEventAsync("notifications", "incident-notifications",
            Arg.Any<ReadOnlyMemory<byte>>(), "application/cloudevents+json",
            Arg.Any<Dictionary<string, string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void CreateEvent_UsesTheOutboxIdAndTheNotificationType()
    {
        var cloudEvent = Publisher().CreateEvent(Event);

        Assert.Equal(Event.Id.ToString(), cloudEvent.Id);
        Assert.Equal(Event.IncidentId.ToString(), cloudEvent.Subject);
        Assert.Equal(EventTypes.NotificationResolved, cloudEvent.Type);
    }

    [Fact]
    public async Task Publish_DaprFails_IsTriedAgain()
    {
        _dapr.PublishByteEventAsync(default!, default!, default, default!, default, default)
            .ThrowsAsyncForAnyArgs(new InvalidOperationException("sidecar down"));

        var result = await Publisher().Publish(Event);

        Assert.Equal(DeliveryOutcome.Retry, result.Outcome);
        Assert.Equal("sidecar down", result.Error);
    }
}
