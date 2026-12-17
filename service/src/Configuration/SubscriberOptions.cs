namespace Intropy.BusinessIncidentService.Configuration;

public static class SubscriberTypes
{
    /// <summary>The Dapr notification queue, read by an integration (to a ticket system such as Jira).</summary>
    public const string Notifications = "notifications";

    /// <summary>A signed webhook with the whole incident (an incident management system, such as a service desk).</summary>
    public const string Webhook = "webhook";
}

/// <summary>
/// Who receives the incidents. An install has one subscriber, and only that one is fed, so
/// nothing piles up where nobody reads.
/// </summary>
public class SubscriberOptions
{
    public const string Section = "Subscriber";

    /// <summary><c>notifications</c> (the default) or <c>webhook</c>.</summary>
    public string Type { get; set; } = SubscriberTypes.Notifications;

    public WebhookOptions Webhook { get; set; } = new();

    public bool UsesNotifications => string.Equals(Type, SubscriberTypes.Notifications, StringComparison.OrdinalIgnoreCase);
    public bool UsesWebhook => string.Equals(Type, SubscriberTypes.Webhook, StringComparison.OrdinalIgnoreCase);
}

public class WebhookOptions
{
    /// <summary>The full address, e.g. <c>https://desk.example/webhooks/business-incidents</c>.</summary>
    public string? Url { get; set; }

    /// <summary>The secret shared with the subscriber; its UTF-8 bytes are the HMAC key.</summary>
    public string? Secret { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}
