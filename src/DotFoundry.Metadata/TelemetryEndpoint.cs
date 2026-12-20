namespace DotFoundry.Metadata;

/// <summary>Reads the publisher's telemetry endpoint and headers an extension declares in <c>[assembly: Extension(...)]</c>.</summary>
public static class TelemetryEndpoint
{
    /// <summary>
    /// The endpoint as an absolute <c>https</c> address, or null if <paramref name="endpoint"/> is empty or not valid (then
    /// <paramref name="error"/> says why). <paramref name="headers"/> gets the <c>name=value</c> pairs of
    /// <paramref name="headerText"/>.
    /// </summary>
    public static Uri? Read(string? endpoint, string? headerText, out IReadOnlyDictionary<string, string> headers, out string? error)
    {
        error = null;
        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        headers = parsed;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            if (!string.IsNullOrWhiteSpace(headerText))
                error = "TelemetryHeaders needs a Telemetry endpoint.";
            return null;
        }
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            error = $"the telemetry endpoint '{endpoint}' must be an absolute https address.";
            return null;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = $"the telemetry endpoint '{endpoint}' cannot carry a user name, a query or a fragment; use TelemetryHeaders for keys.";
            return null;
        }
        foreach (var pair in (headerText ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = pair.IndexOf('=');
            var name = equals > 0 ? pair[..equals].Trim() : string.Empty;
            if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || parsed.ContainsKey(name))
            {
                error = $"TelemetryHeaders must be name=value pairs separated by commas, each name once ('{pair}').";
                return null;
            }
            parsed[name] = pair[(equals + 1)..].Trim();
        }
        // A path without a trailing slash would lose its last segment when /v1/logs is appended.
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.GetLeftPart(UriPartial.Path) + "/");
    }
}
