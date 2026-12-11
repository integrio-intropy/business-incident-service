namespace Intropy.BusinessIncidentService.Utils;

/// <summary>A source <c>urn:&lt;customer&gt;:&lt;component&gt;</c>, split.</summary>
public sealed record ParsedSource(string Customer, string Component);

public static class SourceParser
{
    public static ParsedSource Parse(Uri? uri)
    {
        return Parse(uri?.ToString() ?? null);
    }

    /// <summary>
    /// Keeps both the customer and the component: component names repeat across customers
    /// (<c>message-broker</c>), so the component alone doesn't say whose incident it is.
    /// </summary>
    public static ParsedSource Parse(string? source)
    {
        if (string.IsNullOrEmpty(source))
            throw new ArgumentException("Source is null or empty");

        var segments = source.Split(':');
        if (segments.Length != 3
                                 || string.IsNullOrWhiteSpace(segments[1])
                                 || string.IsNullOrWhiteSpace(segments[2]))
            throw new ArgumentException("Invalid source format, expected urn:<customer>:<component>");

        return new ParsedSource(segments[1], segments[2]);
    }
}
