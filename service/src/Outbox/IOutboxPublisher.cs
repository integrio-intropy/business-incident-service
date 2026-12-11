using Intropy.BusinessIncidentService.Database;

namespace Intropy.BusinessIncidentService.Outbox;

/// <summary>
/// Hands a queued event to the install's one subscriber: the notification queue
/// (<see cref="NotificationPublisher"/>) or the webhook (<c>WebhookPublisher</c>).
/// </summary>
public interface IOutboxPublisher
{
    Task<DeliveryResult> Publish(OutboxEvent outboxEvent, CancellationToken ct = default);
}

public enum DeliveryOutcome
{
    /// <summary>The subscriber kept it (for the webhook, any 2xx, also for one it had already kept).</summary>
    Delivered,

    /// <summary>Refused for good (the webhook's 400: a body the subscriber can't read). Never retried.</summary>
    Rejected,

    /// <summary>Down, unreachable or any other answer: tried again later, with the same ID.</summary>
    Retry
}

public sealed record DeliveryResult(DeliveryOutcome Outcome, string? Error = null);

public static class OutboxBackoff
{
    /// <summary>How long to wait before attempt <paramref name="attempts"/> + 1: 30 s doubling, at most an hour.</summary>
    public static TimeSpan After(int attempts)
    {
        var seconds = 30 * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromHours(1).TotalSeconds));
    }
}
