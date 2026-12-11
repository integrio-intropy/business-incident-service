namespace Intropy.BusinessIncidentService.Utils;

public static class SourceParser
{
    public static string Parse(Uri? uri)
    {
        return Parse(uri?.ToString() ?? null);
    }

    /// <summary>
    /// The component of a source <c>urn:&lt;organization&gt;:&lt;component&gt;</c>. The organization
    /// isn't kept: an install serves one organization, and the subscriber knows which from its own setup
    /// (for the webhook, the URL and the secret).
    /// </summary>
    public static string Parse(string? source)
    {
        if (string.IsNullOrEmpty(source))
            throw new ArgumentException("Source is null or empty");

        var segments = source.Split(':');
        if (segments.Length != 3
            || string.IsNullOrWhiteSpace(segments[1])
            || string.IsNullOrWhiteSpace(segments[2]))
            throw new ArgumentException("Invalid source format, expected urn:<organization>:<component>");

        return segments[2];
    }
}
