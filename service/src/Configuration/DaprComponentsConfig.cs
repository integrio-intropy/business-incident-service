using System.ComponentModel.DataAnnotations;

namespace Intropy.BusinessIncidentService.Configuration;

public class DaprComponentsConfig
{
    [Required]
    public required string InternalPubSubName { get; set; }
    [Required]
    public required string InternalTopicName { get; set; }
    // Required only when the notification queue is the subscriber (Program validates it).
    public string? NotificationPubSubName { get; set; }
    public string? NotificationTopicName { get; set; }
}
