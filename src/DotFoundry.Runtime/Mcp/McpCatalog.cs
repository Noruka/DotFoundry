using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Api;
using Microsoft.OData.Edm;
using ModelContextProtocol.Protocol;

namespace DotFoundry.Runtime.Mcp;

/// <summary>What an MCP tool does with its API page.</summary>
public enum McpToolKind
{
    /// <summary>Lists the environment's companies.</summary>
    Companies,
    List,
    Get,
    Create,
    Update,
    Delete,

    /// <summary>Runs a <c>[ServiceEnabled]</c> action on one record.</summary>
    Action,
}

/// <summary>An MCP tool: its name, what it does, the API page (and action) it calls and its MCP definition.</summary>
public sealed record McpTool(string Name, McpToolKind Kind, Tool Definition)
{
    /// <summary>The API route model of the page; null for <see cref="McpToolKind.Companies"/>.</summary>
    public ApiModel? Api { get; init; }

    public ApiEntity? Entity { get; init; }

    /// <summary>The action's API name (<c>markWon</c>), for <see cref="McpToolKind.Action"/>.</summary>
    public string? ActionName { get; init; }

    public PageActionMetadata? Action { get; init; }
}

/// <summary>
/// The tools of an environment's MCP server, generated from its API pages: for each one a <c>list</c> tool, and
/// <c>get</c>, <c>create</c>, <c>update</c> and <c>delete</c> as far as the page allows them, plus one tool per
/// <c>[ServiceEnabled]</c> action. API pages over queries only get <c>list</c>. Names are <c>{entitySet}_{operation}</c>
/// (<c>accounts_list</c>, <c>opportunities_markWon</c>); when two API routes in scope publish the same entity set, the
/// name starts with the route (<c>northwind_crm_v2_0_accounts_list</c>). Built once per metadata model and scope.
/// </summary>
public sealed class McpCatalog
{
    /// <summary>The tool that lists the companies, always present.</summary>
    public const string CompaniesTool = "companies_list";

    /// <summary>The longest tool name: many MCP clients accept no more.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The records a <c>list</c> tool returns when the call does not say.</summary>
    public const int DefaultTop = 20;

    private static readonly string[] Operations = ["list", "get", "create", "update", "delete"];
    private static readonly ConditionalWeakTable<MetadataModel, ConcurrentDictionary<string, McpCatalog>> Cache = new();

    private readonly Dictionary<string, McpTool> _byName;

    private McpCatalog(IReadOnlyList<McpTool> tools)
    {
        Tools = tools;
        _byName = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
    }

    /// <summary>Every tool in scope, before permissions: <see cref="McpService"/> hides the pages the caller cannot run.</summary>
    public IReadOnlyList<McpTool> Tools { get; }

    public McpTool? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>The tools of every API route in the model, or of one route (<c>publisher/group/version</c>).</summary>
    public static McpCatalog For(MetadataModel model, string? route = null)
        => Cache.GetOrCreateValue(model).GetOrAdd(route ?? string.Empty, _ => Build(model, route));

    private static McpCatalog Build(MetadataModel model, string? route)
    {
        var apis = (route is null ? ApiModel.Routes(model) : [route])
            .Select(r => r.Split('/'))
            .Where(p => p.Length == 3)
            .Select(p => ApiModel.For(model, p[0], p[1], p[2]))
            .OfType<ApiModel>()
            .ToList();
        var entities = apis.SelectMany(api => api.Sets.Values.Select(entity => (Api: api, Entity: entity)))
            .OrderBy(e => e.Api.Route, StringComparer.Ordinal).ThenBy(e => e.Entity.Api.EntitySetName, StringComparer.Ordinal)
            .ToList();
        var shared = entities.GroupBy(e => e.Entity.Api.EntitySetName).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

        var tools = new List<McpTool> { Companies() };
        var names = new HashSet<string>(StringComparer.Ordinal) { CompaniesTool };
        string Name(string text)
        {
            var name = ToolName(text);
            for (var i = 2; !names.Add(name); i++) name = ToolName($"{text}_{i}");
            return name;
        }

        foreach (var (api, entity) in entities)
        {
            var metadata = entity.Api;
            var prefix = shared.Contains(metadata.EntitySetName)
                ? $"{metadata.Publisher}_{metadata.Group}_{metadata.Version}_{metadata.EntitySetName}"
                : metadata.EntitySetName;
            var query = entity.Page.Table.IsQuery;
            var list = Name(prefix + "_list");
            tools.Add(new McpTool(list, McpToolKind.List, ListTool(list, prefix, entity)) { Api = api, Entity = entity });
            if (!query)
            {
                var get = Name(prefix + "_get");
                tools.Add(new McpTool(get, McpToolKind.Get, GetTool(get, entity)) { Api = api, Entity = entity });
            }
            if (metadata.InsertAllowed)
            {
                var create = Name(prefix + "_create");
                tools.Add(new McpTool(create, McpToolKind.Create, CreateTool(create, api, entity)) { Api = api, Entity = entity });
            }
            if (metadata.ModifyAllowed)
            {
                var update = Name(prefix + "_update");
                tools.Add(new McpTool(update, McpToolKind.Update, UpdateTool(update, entity)) { Api = api, Entity = entity });
            }
            if (metadata.DeleteAllowed)
            {
                var delete = Name(prefix + "_delete");
                tools.Add(new McpTool(delete, McpToolKind.Delete, DeleteTool(delete, entity)) { Api = api, Entity = entity });
            }
            foreach (var (actionName, action) in metadata.Actions.OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                var name = Name(prefix + (Operations.Contains(actionName) ? "_action_" : "_") + actionName);
                tools.Add(new McpTool(name, McpToolKind.Action, ActionTool(name, entity, action)) { Api = api, Entity = entity, ActionName = actionName, Action = action });
            }
        }
        return new McpCatalog(tools);
    }

    /// <summary>Only letters, digits, <c>_</c> and <c>-</c>, and at most <see cref="MaxNameLength"/> characters (a hash keeps long names unique).</summary>
    public static string ToolName(string text)
    {
        var clean = new string([.. text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);
        if (clean.Length <= MaxNameLength) return clean;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(clean)))[..8];
        return clean[..(MaxNameLength - 9)] + "_" + hash;
    }

    // ---- Tools ----

    private static McpTool Companies() => new(CompaniesTool, McpToolKind.Companies, new Tool
    {
        Name = CompaniesTool,
        Title = "List companies",
        Description = "Lists the companies of this environment: every record belongs to one. Pass a company's name or id as the "
            + "'company' argument of the other tools; it can be left out when there is only one.",
        InputSchema = Schema(new JsonObject()),
        Annotations = ReadOnly("List companies"),
    });

    private static Tool ListTool(string name, string prefix, ApiEntity entity)
    {
        var metadata = entity.Api;
        var title = $"List {metadata.EntitySetName}";
        var description = new StringBuilder(About(entity))
            .Append(CultureInfo.InvariantCulture, $"Lists {metadata.EntityName} records ({metadata.EntitySetName}): {DefaultTop} by default, at most {metadata.PageSize} per call.")
            .Append(" Each record has: ")
            .AppendJoin("; ", metadata.Fields.Select(Describe))
            .Append('.');
        if (metadata.Parts.Count > 0)
            description.Append(" Related lists (expand): ").AppendJoin(", ", metadata.Parts.Select(p => $"{p.Name} ({p.Page.Api!.EntitySetName})")).Append('.');
        if (!entity.Page.Table.IsQuery)
            description.Append(CultureInfo.InvariantCulture, $" The @odata.etag of each record is what {prefix}_update and {prefix}_delete accept as etag.");
        var properties = new JsonObject
        {
            ["company"] = CompanyArgument(),
            ["filter"] = Text("An OData $filter over the properties, such as: city eq 'Lyon' and employees gt 50, or contains(displayName,'bike'). "
                + "Enum values go by name in quotes; dates as 2026-01-31."),
            ["orderby"] = Text("An OData $orderby, such as: displayName desc. Without it, records come in creation order."),
            ["select"] = Text("The properties to return, separated by commas (id,displayName). All by default."),
            ["top"] = new JsonObject
            {
                ["type"] = "integer",
                ["minimum"] = 0,
                ["description"] = $"How many records to return: {DefaultTop} by default, at most {metadata.PageSize}.",
            },
            ["skip"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "How many records to skip, with orderby." },
            ["skiptoken"] = Text("Continues a list without orderby: the next.skiptoken of the previous result."),
            ["count"] = new JsonObject { ["type"] = "boolean", ["description"] = "Also return how many records match the filter." },
        };
        if (metadata.Parts.Count > 0)
            properties["expand"] = Text($"Related lists to include in each record, separated by commas: {string.Join(", ", metadata.Parts.Select(p => p.Name))}.");
        return new Tool
        {
            Name = name,
            Title = title,
            Description = description.ToString(),
            InputSchema = Schema(properties),
            Annotations = ReadOnly(title),
        };
    }

    private static Tool GetTool(string name, ApiEntity entity)
    {
        var metadata = entity.Api;
        var title = $"Get {metadata.EntityName}";
        var properties = new JsonObject
        {
            ["company"] = CompanyArgument(),
            ["id"] = Id(metadata),
            ["select"] = Text("The properties to return, separated by commas (id,displayName). All by default."),
        };
        if (metadata.Parts.Count > 0)
            properties["expand"] = Text($"Related lists to include, separated by commas: {string.Join(", ", metadata.Parts.Select(p => p.Name))}.");
        return new Tool
        {
            Name = name,
            Title = title,
            Description = $"{About(entity)}Reads one {metadata.EntityName} record by its id, with its @odata.etag.",
            InputSchema = Schema(properties, "id"),
            Annotations = ReadOnly(title),
        };
    }

    private static Tool CreateTool(string name, ApiModel api, ApiEntity entity)
    {
        var metadata = entity.Api;
        var title = $"Create {metadata.EntityName}";
        var record = Record(metadata, $"The new {metadata.EntityName}: the properties to fill in. The others get their default values.");
        foreach (var part in metadata.Parts.Where(p => api.Find(p.Page) is { Api.InsertAllowed: true }))
        {
            record["properties"]![part.Name] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = $"Records of {part.Page.Api!.EntitySetName} to create with it, linked to it, in the same transaction.",
                ["items"] = Record(part.Page.Api, null),
            };
        }
        return new Tool
        {
            Name = name,
            Title = title,
            Description = $"{About(entity)}Creates one {metadata.EntityName} record, with the same validation as the application, and returns it.",
            InputSchema = Schema(new JsonObject { ["company"] = CompanyArgument(), ["record"] = record }, "record"),
            Annotations = new ToolAnnotations { Title = title, ReadOnlyHint = false, DestructiveHint = false, IdempotentHint = false, OpenWorldHint = false },
        };
    }

    private static Tool UpdateTool(string name, ApiEntity entity)
    {
        var metadata = entity.Api;
        var title = $"Update {metadata.EntityName}";
        return new Tool
        {
            Name = name,
            Title = title,
            Description = $"{About(entity)}Changes properties of one {metadata.EntityName} record, with the same validation as the application, and returns it.",
            InputSchema = Schema(new JsonObject
            {
                ["company"] = CompanyArgument(),
                ["id"] = Id(metadata),
                ["record"] = Record(metadata, "The properties to change, with their new values. The others stay as they are."),
                ["etag"] = Etag(),
            }, "id", "record"),
            Annotations = new ToolAnnotations { Title = title, ReadOnlyHint = false, DestructiveHint = true, IdempotentHint = true, OpenWorldHint = false },
        };
    }

    private static Tool DeleteTool(string name, ApiEntity entity)
    {
        var metadata = entity.Api;
        var title = $"Delete {metadata.EntityName}";
        return new Tool
        {
            Name = name,
            Title = title,
            Description = $"{About(entity)}Deletes one {metadata.EntityName} record.",
            InputSchema = Schema(new JsonObject { ["company"] = CompanyArgument(), ["id"] = Id(metadata), ["etag"] = Etag() }, "id"),
            Annotations = new ToolAnnotations { Title = title, ReadOnlyHint = false, DestructiveHint = true, IdempotentHint = true, OpenWorldHint = false },
        };
    }

    private static Tool ActionTool(string name, ApiEntity entity, PageActionMetadata action)
    {
        var metadata = entity.Api;
        var title = $"{action.SourceCaption} ({metadata.EntityName})";
        var readOnly = !action.Destructive && string.Equals(action.EffectivePermission, "Read", StringComparison.OrdinalIgnoreCase);
        var description = new StringBuilder(About(entity))
            .Append(CultureInfo.InvariantCulture, $"Runs the action '{action.SourceCaption}' on one {metadata.EntityName} record.");
        if (action.Tooltip is { } tooltip) description.Append(' ').Append(tooltip.TrimEnd('.')).Append('.');
        description.Append(" Returns {\"done\": true}, or the address it produces as value.");
        var properties = new JsonObject { ["company"] = CompanyArgument(), ["id"] = Id(metadata) };
        var parameters = ApiMetadata.Parameters(action);
        if (parameters.Count > 0)
        {
            var options = new JsonObject();
            foreach (var parameter in parameters)
                options[parameter.Name] = Property(parameter);
            properties["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "The action's options. Those left out keep their default values.",
                ["properties"] = options,
                ["additionalProperties"] = false,
            };
        }
        return new Tool
        {
            Name = name,
            Title = title,
            Description = description.ToString(),
            InputSchema = Schema(properties, "id"),
            Annotations = new ToolAnnotations { Title = title, ReadOnlyHint = readOnly, DestructiveHint = !readOnly, IdempotentHint = false, OpenWorldHint = false },
        };
    }

    // ---- Descriptions and schemas ----

    /// <summary>What the page is for (its <c>AboutText</c>) as the opening sentence of a description, or nothing.</summary>
    private static string About(ApiEntity entity)
    {
        if (entity.Page.SourceAboutText?.Trim() is not { Length: > 0 } text) return string.Empty;
        return (text.EndsWith('.') ? text : text + ".") + " ";
    }

    /// <summary>A property as the list description shows it: <c>name (type, read-only): tooltip</c>.</summary>
    private static string Describe(ApiFieldMetadata field)
    {
        var text = new StringBuilder(field.Name).Append(" (").Append(TypeName(field.Field));
        if (!field.Writable) text.Append(", read-only");
        text.Append(')');
        if (field.Field.SourceToolTip is { } tooltip) text.Append(": ").Append(tooltip.TrimEnd('.'));
        return text.ToString();
    }

    private static string TypeName(FieldMetadata field)
    {
        if (field.Enum is { } values)
            return "one of " + string.Join(", ", values.Selectable.Select(v => v.Name));
        var type = FieldControls.Underlying(field.ClrType);
        if (type == typeof(JsonDocument)) return "JSON object";
        return ApiModel.Kind(type) switch
        {
            EdmPrimitiveTypeKind.String => field.MaxLength is { } max ? $"text, up to {max}" : "text",
            EdmPrimitiveTypeKind.Boolean => "true/false",
            EdmPrimitiveTypeKind.Int16 or EdmPrimitiveTypeKind.Int32 or EdmPrimitiveTypeKind.Int64 => "integer",
            EdmPrimitiveTypeKind.Decimal or EdmPrimitiveTypeKind.Double or EdmPrimitiveTypeKind.Single => "number",
            EdmPrimitiveTypeKind.Guid => "uuid",
            EdmPrimitiveTypeKind.Date => "date",
            EdmPrimitiveTypeKind.TimeOfDay => "time",
            EdmPrimitiveTypeKind.DateTimeOffset => "date and time",
            EdmPrimitiveTypeKind.Binary => "base64",
            _ => "text",
        };
    }

    /// <summary>The JSON schema of a writable property, with its tooltip (or caption) as description.</summary>
    private static JsonObject Property(ApiFieldMetadata field)
    {
        var schema = new JsonObject();
        var type = FieldControls.Underlying(field.Field.ClrType);
        if (field.Field.Enum is { } values && !values.IsFlags)
        {
            schema["type"] = "string";
            schema["enum"] = new JsonArray([.. values.Selectable.Select(v => (JsonNode)JsonValue.Create(v.Name))]);
        }
        else if (type == typeof(JsonDocument))
            schema["type"] = "object";
        else
        {
            switch (ApiModel.Kind(type))
            {
                case EdmPrimitiveTypeKind.Boolean:
                    schema["type"] = "boolean";
                    break;
                case EdmPrimitiveTypeKind.Int16 or EdmPrimitiveTypeKind.Int32 or EdmPrimitiveTypeKind.Int64:
                    schema["type"] = "integer";
                    break;
                case EdmPrimitiveTypeKind.Decimal or EdmPrimitiveTypeKind.Double or EdmPrimitiveTypeKind.Single:
                    schema["type"] = "number";
                    break;
                case EdmPrimitiveTypeKind.Guid:
                    schema["type"] = "string";
                    schema["format"] = "uuid";
                    break;
                case EdmPrimitiveTypeKind.Date:
                    schema["type"] = "string";
                    schema["format"] = "date";
                    break;
                case EdmPrimitiveTypeKind.TimeOfDay:
                    schema["type"] = "string";
                    schema["format"] = "time";
                    break;
                case EdmPrimitiveTypeKind.DateTimeOffset:
                    schema["type"] = "string";
                    schema["format"] = "date-time";
                    break;
                case EdmPrimitiveTypeKind.Binary:
                    schema["type"] = "string";
                    schema["contentEncoding"] = "base64";
                    break;
                default:
                    schema["type"] = "string";
                    if (field.Field.MaxLength is { } max) schema["maxLength"] = max;
                    break;
            }
        }
        var description = field.Field.SourceToolTip ?? field.Field.SourceCaption;
        if (!string.IsNullOrWhiteSpace(description)) schema["description"] = description;
        return schema;
    }

    /// <summary>An object with the writable properties of an API page.</summary>
    private static JsonObject Record(ApiMetadata metadata, string? description)
    {
        var properties = new JsonObject();
        foreach (var field in metadata.Fields.Where(f => f.Writable))
            properties[field.Name] = Property(field);
        var record = new JsonObject { ["type"] = "object" };
        if (description is not null) record["description"] = description;
        record["properties"] = properties;
        record["additionalProperties"] = false;
        return record;
    }

    private static JsonObject CompanyArgument()
        => Text($"The company: its name or id. It can be left out when the environment has only one ({CompaniesTool} lists them).");

    private static JsonObject Id(ApiMetadata metadata)
        => new() { ["type"] = "string", ["format"] = "uuid", ["description"] = $"The id of the {metadata.EntityName} record." };

    private static JsonObject Etag()
        => Text("The @odata.etag of the record as it was read: the call fails if someone changed the record since. Without it, it applies to the current version.");

    private static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonElement Schema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Length > 0) schema["required"] = new JsonArray([.. required.Select(r => (JsonNode)JsonValue.Create(r))]);
        schema["additionalProperties"] = false;
        return JsonSerializer.SerializeToElement(schema);
    }

    private static ToolAnnotations ReadOnly(string title)
        => new() { Title = title, ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false };
}
