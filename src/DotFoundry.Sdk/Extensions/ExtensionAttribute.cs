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
}
