using System.Reflection;
using System.Text.RegularExpressions;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// A validated API page (<see cref="ApiPageAttribute"/>): its route (publisher, group, version), its names, what it
/// allows and its properties. The entity key is always <c>id</c>, the row's <c>SystemId</c>.
/// </summary>
public sealed record ApiMetadata(
    string Publisher,
    string Group,
    string Version,
    string EntityName,
    string EntitySetName,
    bool InsertAllowed,
    bool ModifyAllowed,
    bool DeleteAllowed,
    int PageSize,
    IReadOnlyList<ApiFieldMetadata> Fields)
{
    /// <summary>The other API pages navigable from this one (<c>$expand</c>); the compiler resolves them at the end.</summary>
    public IReadOnlyList<ApiPartMetadata> Parts { get; init; } = [];

    /// <summary>The <see cref="ServiceEnabledAttribute"/> actions, by their API name (camelCase of the method).</summary>
    public IReadOnlyDictionary<string, PageActionMetadata> Actions { get; init; } = new Dictionary<string, PageActionMetadata>();

    /// <summary>Whether subscriptions to changes in the entity set (webhooks) are allowed: <see cref="ApiPageAttribute.WebhooksAllowed"/>.</summary>
    public bool WebhooksAllowed { get; init; } = true;

    /// <summary>The route grouping the API pages published together (and their <c>$metadata</c>).</summary>
    public string Route => $"{Publisher}/{Group}/{Version}";

    public ApiFieldMetadata? FindField(string name) => Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// The parameters of a <c>[ServiceEnabled]</c> action: the fields of its options (<see cref="PageActionMetadata.Options"/>)
    /// in camelCase, without system fields; empty if it takes no options.
    /// </summary>
    public static IReadOnlyList<ApiFieldMetadata> Parameters(PageActionMetadata action)
        => action.Options is { } options
            ? [.. options.Fields.Where(f => !f.IsSystem && f.Obsolete is null && !f.IsSecret).Select(f => new ApiFieldMetadata(MetadataCompiler.CamelCase(f.Property.Name), f, ReadOnly: false))]
            : [];
}

/// <summary>An API property: its name and the table field (or table extension field).</summary>
public sealed record ApiFieldMetadata(string Name, FieldMetadata Field, bool ReadOnly)
{
    /// <summary>In a <c>$filter</c> on a key of a JSON field (<c>attributes/segment</c>), the keys; otherwise null.</summary>
    public IReadOnlyList<string>? JsonKeys { get; init; }

    /// <summary>Whether it is writable through the API: not read-only, calculated, system or autoincrement.</summary>
    public bool Writable => !ReadOnly && !Field.IsCalculated && !Field.IsSystem && !Field.AutoIncrement && !Field.IsFlowFilter;
}

/// <summary>A navigation to another API page, with its links (part field = host field).</summary>
public sealed record ApiPartMetadata(string Name, PageMetadata Page, IReadOnlyList<(FieldMetadata Part, FieldMetadata Host)> Links);

public static partial class MetadataCompiler
{
    [GeneratedRegex("^[a-z][A-Za-z0-9]{0,79}$")]
    private static partial Regex ApiName();

    [GeneratedRegex("^(v[0-9]+\\.[0-9]+|beta)$")]
    private static partial Regex ApiVersion();

    /// <summary>Name of a property or action in the API: camelCase of the C# name.</summary>
    public static string CamelCase(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>
    /// The property every entity publishes with the time of its last change (<c>SystemModifiedAt</c>):
    /// with <c>$filter=lastModifiedDateTime gt …</c> a client requests what changed since a date.
    /// </summary>
    public const string LastModifiedProperty = "lastModifiedDateTime";

    private static ApiMetadata? CompileApi(Type type, TableMetadata table, PageLayout layout, List<MetadataError> errors)
    {
        var attribute = type.GetCustomAttribute<ApiPageAttribute>();
        void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidApiPage, message, type.FullName));
        if (attribute is null)
        {
            Error($"API page '{type.Name}' needs [ApiPage(Publisher = ..., Group = ..., EntityName = ..., EntitySetName = ...)].");
            return null;
        }
        foreach (var (what, value) in new[] { ("Publisher", attribute.Publisher), ("Group", attribute.Group), ("EntityName", attribute.EntityName), ("EntitySetName", attribute.EntitySetName) })
            if (!ApiName().IsMatch(value))
                Error($"API page '{type.Name}' has {what} '{value}': it must be camelCase (^[a-z][A-Za-z0-9]*$).");
        if (!ApiVersion().IsMatch(attribute.Version))
            Error($"API page '{type.Name}' has Version '{attribute.Version}': use vX.Y (v1.0, v2.0) or beta.");
        if (attribute.PageSize is < 1 or > 1000)
            Error($"API page '{type.Name}' has PageSize {attribute.PageSize}: it must be between 1 and 1000.");

        var fields = new List<ApiFieldMetadata>();
        foreach (var item in layout.Api?.Fields ?? [])
        {
            var field = table.FindField(item.Property);
            if (field is null || field.IsFlowFilter)
            {
                Error($"API page '{type.Name}' publishes '{item.Property.DeclaringType?.Name}.{item.Property.Name}', which is not a field of {table.ClrType.Name}.");
                continue;
            }
            var name = item.Name ?? (field.Property.Name == nameof(TableEntity.SystemId) ? "id" : CamelCase(field.Property.Name));
            if (!ApiName().IsMatch(name))
                Error($"API page '{type.Name}' names '{field.Key}' '{name}': it must be camelCase (^[a-z][A-Za-z0-9]*$).");
            else if (name == "id" && field.Property.Name != nameof(TableEntity.SystemId))
                Error($"API page '{type.Name}' names '{field.Key}' 'id', which is reserved for the SystemId (the key of the entity).");
            else if (name == LastModifiedProperty && field.Property.Name != nameof(TableEntity.SystemModifiedAt))
                Error($"API page '{type.Name}' names '{field.Key}' '{LastModifiedProperty}', which is reserved for the SystemModifiedAt of the row.");
            else if (fields.Any(f => f.Name == name))
                Error($"API page '{type.Name}' publishes two properties named '{name}'.");
            else if (field.IsSecret)
                Error($"API page '{type.Name}' publishes '{field.Key}', which is a [Secret]: secrets never leave the platform through the API.");
            else if (field.Property.Name != nameof(TableEntity.SystemId))
                fields.Add(new ApiFieldMetadata(name, field, item.ReadOnly));
        }
        // The key is always the SystemId, as "id".
        var systemId = table.Field(nameof(TableEntity.SystemId));
        fields.Insert(0, new ApiFieldMetadata("id", systemId, ReadOnly: true));
        // Then the last change time, at the end, as lastModifiedDateTime (unless the page already publishes SystemModifiedAt).
        // A query has no change time and is not writable: GET only, everything read-only and no subscriptions.
        var query = table.IsQuery;
        if (table.FindField(nameof(TableEntity.SystemModifiedAt)) is { } modified && fields.All(f => f.Field != modified))
            fields.Add(new ApiFieldMetadata(LastModifiedProperty, modified, ReadOnly: true));
        if (query)
            fields = [.. fields.Select(f => f with { ReadOnly = true })];

        return new ApiMetadata(attribute.Publisher, attribute.Group, attribute.Version, attribute.EntityName, attribute.EntitySetName,
            attribute.InsertAllowed && !query, attribute.ModifyAllowed && !query, attribute.DeleteAllowed && !query, attribute.PageSize, fields)
        {
            WebhooksAllowed = attribute.WebhooksAllowed && !query,
        };
    }

    /// <summary>Entity sets unique per version, parts linked to other API pages of the same version, and <c>[ServiceEnabled]</c> actions.</summary>
    private static List<PageMetadata> CompileApis(List<PageMetadata> pages, List<MetadataError> errors)
    {
        var apis = pages.Where(p => p.Api is not null).ToDictionary(p => p.ClrType);
        foreach (var group in apis.Values.GroupBy(p => (p.Api!.Route, p.Api.EntitySetName)).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.InvalidApiPage, $"API pages {string.Join(", ", group.Select(p => p.ClrType.Name))} publish the same entity set '{group.Key.EntitySetName}' in {group.Key.Route}.", group.First().ClrType.FullName));
        foreach (var group in apis.Values.GroupBy(p => (p.Api!.Route, p.Api.EntityName)).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.InvalidApiPage, $"API pages {string.Join(", ", group.Select(p => p.ClrType.Name))} use the same entity name '{group.Key.EntityName}' in {group.Key.Route}.", group.First().ClrType.FullName));

        return pages.Select(page =>
        {
            if (page.Api is not { } api) return page;
            void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidApiPage, message, page.ClrType.FullName));
            var parts = new List<ApiPartMetadata>();
            foreach (var part in page.Layout.Api?.Parts ?? [])
            {
                if (!apis.TryGetValue(part.PageType, out var target) || target.Api!.Route != api.Route)
                {
                    Error($"API page '{page.ClrType.Name}' has the part '{part.Name}' on {part.PageType.Name}, which is not an API page of {api.Route}.");
                    continue;
                }
                if (!ApiName().IsMatch(part.Name) || api.FindField(part.Name) is not null || parts.Any(p => p.Name == part.Name))
                {
                    Error($"API page '{page.ClrType.Name}' has the part '{part.Name}': the name must be camelCase and different from its properties and other parts.");
                    continue;
                }
                var links = new List<(FieldMetadata, FieldMetadata)>();
                foreach (var link in part.Links)
                {
                    var partField = target.Table.FindField(link.PartProperty);
                    var hostField = page.Table.FindField(link.HostProperty);
                    if (partField is null || hostField is null || FieldControls.Underlying(partField.ClrType) != FieldControls.Underlying(hostField.ClrType))
                        Error($"API page '{page.ClrType.Name}' links the part '{part.Name}' by {link.PartProperty.Name} = {link.HostProperty.Name}, which are not fields of the same type of {target.Table.ClrType.Name} and {page.Table.ClrType.Name}.");
                    else
                        links.Add((partField, hostField));
                }
                if (part.Links.Count == 0)
                    Error($"API page '{page.ClrType.Name}' has the part '{part.Name}' without Link(...).");
                parts.Add(new ApiPartMetadata(part.Name, target, links));
            }
            var actions = new Dictionary<string, PageActionMetadata>(StringComparer.Ordinal);
            foreach (var action in page.Actions.Where(a => a.Method.GetCustomAttribute<ServiceEnabledAttribute>() is not null))
            {
                if (action.Scope != ActionScope.Record)
                    Error($"Action '{action.Name}' of API page '{page.ClrType.Name}' is [ServiceEnabled] but does not act on one row: it is published bound to an entity.");
                else
                    actions[CamelCase(action.Name)] = action;
            }
            return page with { Api = api with { Parts = parts, Actions = actions } };
        }).ToList();
    }
}
