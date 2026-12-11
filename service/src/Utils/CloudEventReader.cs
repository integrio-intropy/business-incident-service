using CloudNative.CloudEvents;
using CloudNative.CloudEvents.AspNetCore;
using CloudNative.CloudEvents.SystemTextJson;

namespace Intropy.BusinessIncidentService.Utils;

/// <summary>
/// Reads a request as a CloudEvent with the service's extension attributes. Bound as a plain
/// JSON body, a CloudEvent loses its extensions, and with them the producer's batch ID.
/// </summary>
public static class CloudEventReader
{
    public static readonly CloudEventAttribute BatchIdAttribute =
        CloudEventAttribute.CreateExtension("batchid", CloudEventAttributeType.String);

    public static readonly CloudEventFormatter Formatter = new JsonEventFormatter();

    /// <summary>The CloudEvent, or null with why it couldn't be read (a 400, not worth retrying).</summary>
    public static async Task<(CloudEvent? cloudEvent, string? error)> Read(HttpRequest request)
    {
        try
        {
            return (await request.ToCloudEventAsync(Formatter, BatchIdAttribute), null);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.Text.Json.JsonException)
        {
            return (null, ex.Message);
        }
    }

    public static string? BatchId(CloudEvent cloudEvent) =>
        cloudEvent[BatchIdAttribute] is string s && !string.IsNullOrWhiteSpace(s) ? s : null;
}
