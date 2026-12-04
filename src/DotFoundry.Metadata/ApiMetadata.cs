using System.Reflection;
using System.Text.RegularExpressions;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Una página API ya validada (<see cref="ApiPageAttribute"/>): su ruta (publicador, grupo, versión), sus nombres, lo que
/// permite y sus propiedades. La clave de la entidad es siempre <c>id</c>, la <c>SystemId</c> de la fila.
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
    /// <summary>Las otras páginas API que se navegan desde esta (<c>$expand</c>); las resuelve el compilador al final.</summary>
    public IReadOnlyList<ApiPartMetadata> Parts { get; init; } = [];

    /// <summary>Las acciones <see cref="ServiceEnabledAttribute"/>, por su nombre en la API (camelCase del método).</summary>
    public IReadOnlyDictionary<string, PageActionMetadata> Actions { get; init; } = new Dictionary<string, PageActionMetadata>();

    /// <summary>Si se admiten suscripciones a los cambios del conjunto (webhooks): <see cref="ApiPageAttribute.WebhooksAllowed"/>.</summary>
    public bool WebhooksAllowed { get; init; } = true;

    /// <summary>La ruta que agrupa las páginas API publicadas juntas (y su <c>$metadata</c>).</summary>
    public string Route => $"{Publisher}/{Group}/{Version}";

    public ApiFieldMetadata? FindField(string name) => Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Los parámetros de una acción <c>[ServiceEnabled]</c>: los campos de sus opciones (<see cref="PageActionMetadata.Options"/>)
    /// en camelCase, sin los de sistema; vacío si no recibe opciones.
    /// </summary>
    public static IReadOnlyList<ApiFieldMetadata> Parameters(PageActionMetadata action)
        => action.Options is { } options
            ? [.. options.Fields.Where(f => !f.IsSystem && f.Obsolete is null && !f.IsSecret).Select(f => new ApiFieldMetadata(MetadataCompiler.CamelCase(f.Property.Name), f, ReadOnly: false))]
            : [];
}

/// <summary>Una propiedad de la API: su nombre y el campo de la tabla (o de una extensión de tabla).</summary>
public sealed record ApiFieldMetadata(string Name, FieldMetadata Field, bool ReadOnly)
{
    /// <summary>En un <c>$filter</c> sobre una clave de un campo JSON (<c>attributes/segment</c>), las claves; si no, null.</summary>
    public IReadOnlyList<string>? JsonKeys { get; init; }

    /// <summary>Si se escribe por la API: ni de solo lectura, ni calculada, ni de sistema, ni autoincremental.</summary>
    public bool Writable => !ReadOnly && !Field.IsCalculated && !Field.IsSystem && !Field.AutoIncrement && !Field.IsFlowFilter;
}

/// <summary>Una navegación a otra página API, con sus enlaces (campo de la parte = campo del anfitrión).</summary>
public sealed record ApiPartMetadata(string Name, PageMetadata Page, IReadOnlyList<(FieldMetadata Part, FieldMetadata Host)> Links);

public static partial class MetadataCompiler
{
    [GeneratedRegex("^[a-z][A-Za-z0-9]{0,79}$")]
    private static partial Regex ApiName();

    [GeneratedRegex("^(v[0-9]+\\.[0-9]+|beta)$")]
    private static partial Regex ApiVersion();

    /// <summary>Nombre de una propiedad o acción en la API: camelCase del nombre en C#.</summary>
    public static string CamelCase(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>
    /// La propiedad que toda entidad publica con la hora de su último cambio (<c>SystemModifiedAt</c>):
    /// con <c>$filter=lastModifiedDateTime gt …</c> un cliente pide lo que cambió desde una fecha.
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
        // La clave siempre es la SystemId, como «id».
        var systemId = table.Field(nameof(TableEntity.SystemId));
        fields.Insert(0, new ApiFieldMetadata("id", systemId, ReadOnly: true));
        // Y la hora del último cambio, al final, como lastModifiedDateTime (si la página no publica ya SystemModifiedAt).
        // Una consulta (03/12/2026) no tiene hora de cambio ni se escribe: solo GET, todo de solo lectura y sin suscripciones.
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

    /// <summary>Conjuntos únicos por versión, partes enlazadas a otras páginas API de la misma versión y acciones <c>[ServiceEnabled]</c>.</summary>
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
