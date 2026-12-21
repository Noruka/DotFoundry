namespace DotFoundry.Extensions;

/// <summary>
/// Declares the assembly as a platform extension: its identity, name and dependencies. The <paramref name="id"/> matches
/// the NuGet package id. Each extension has its own PostgreSQL schema, by default the id with dots replaced by
/// underscores (<c>acme.customers</c> → <c>acme_customers</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class ExtensionAttribute(string id) : Attribute
{
    public string Id { get; } = id;

    /// <summary>Display name of the extension; defaults to the id.</summary>
    public string? Name { get; init; }

    /// <summary>PostgreSQL schema of its tables; defaults to the id in snake_case.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// The extensions it depends on (besides the platform): their id and, if needed, the minimum version with
    /// <c>"acme.customers&gt;=1.2"</c> (<see cref="ExtensionDependency"/>). Checked when compiling the model
    /// (<c>DF0290</c>–<c>DF0292</c>), when validating and installing a package, and at startup.
    /// </summary>
    public string[] Dependencies { get; init; } = [];

    /// <summary>
    /// Whether developers who download the extension from an environment's symbol feed get its code. <c>true</c> (the
    /// default): the package as it was installed, with its symbols, so they can step into it. <c>false</c>: a reference
    /// assembly with the types and member signatures but no method bodies and no symbols, enough to build an extension on
    /// top of it but not to read or debug its code; the extension is not instrumented for debug sessions either. The real
    /// assemblies stay on the server.
    /// </summary>
    public bool ShowMyCode { get; init; } = true;

    /// <summary>
    /// The publisher's OpenTelemetry endpoint (OTLP over HTTP), such as <c>https://otlp.example.com</c>: the extension's
    /// events (<see cref="DotFoundry.Telemetry.ITelemetry{T}"/>) and the platform's signals about it are also sent there, as log records
    /// posted to <c>/v1/logs</c>. Nothing is sent until platform staff allow it for this extension and endpoint, in the
    /// Admin center. It must be an <c>https</c> address without user name, query or fragment (<c>DF0610</c>).
    /// </summary>
    public string? Telemetry { get; init; }

    /// <summary>
    /// Headers sent with every export to <see cref="Telemetry"/>, as <c>name=value</c> pairs separated by commas
    /// (<c>"api-key=abc123"</c>). Anyone with the package can read them: use a key that can only write telemetry.
    /// </summary>
    public string? TelemetryHeaders { get; init; }
}
