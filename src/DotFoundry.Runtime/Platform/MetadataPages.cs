using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

// Queryable metadata: the environment model's tables, fields and pages exposed as virtual tables
// (*Table Information*, *Fields* and *Page Information*).
// They use regular table permissions (not admin-only) and never show row data.

public enum TableInformationKind
{
    Normal,
    Virtual,
    [Caption("Table extension")] TableExtension,
    Setup,
    Query,
}

public enum FieldInformationClass
{
    Normal,
    FlowField,
    FlowFilter,
    [Caption("Page variable")] PageVariable,
    Computed,
}

/// <summary>A model table, with its row count and PostgreSQL size (estimates: the table is not scanned).</summary>
[Table("table_information", Type = TableType.Virtual), Caption("Table Information")]
public class TableInformation : TableEntity
{
    /// <summary><c>schema.table</c>: the table name as used in permissions.</summary>
    [Key, MaxLength(130), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string TableCaption { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    [MaxLength(100), Field("extension_id"), Caption("Extension ID")]
    public string ExtensionId { get; set; } = string.Empty;

    [Field("kind"), Caption("Type")]
    public TableInformationKind Kind { get; set; }

    [Field("per_company"), Caption("Per company")]
    public bool PerCompany { get; set; }

    [Field("field_count"), Caption("Fields")]
    public int FieldCount { get; set; }

    /// <summary>Rows according to PostgreSQL statistics (<c>pg_class.reltuples</c>); empty if the table has not been analyzed yet.</summary>
    [Field("records"), Caption("Records (approx.)")]
    public long? Records { get; set; }

    /// <summary>Data and indexes, in KB (<c>pg_total_relation_size</c>).</summary>
    [Field("size_kb"), Caption("Size (KB)")]
    public long? SizeKb { get; set; }

    [MaxLength(20), Field("obsolete"), Caption("Obsolete")]
    public string? Obsolete { get; set; }
}

/// <summary>A field of a model table, including those added by its table extensions.</summary>
[Table("field", Type = TableType.Virtual), Caption("Field")]
public class FieldInformation : TableEntity
{
    [Key, MaxLength(130), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    /// <summary>The field key used in filters and sorting: the property, or <c>Class.Property</c> when a table extension adds it.</summary>
    [Key, MaxLength(200), Field("field_key"), Caption("Field")]
    public string FieldKey { get; set; } = string.Empty;

    /// <summary>The physical column name; empty for fields without a column (computed, FlowFilter).</summary>
    [MaxLength(63), Field("column_name"), Caption("Column")]
    public string ColumnName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string FieldCaption { get; set; } = string.Empty;

    [MaxLength(100), Field("data_type"), Caption("Type")]
    public string DataType { get; set; } = string.Empty;

    [Field("length"), Caption("Length")]
    public int? Length { get; set; }

    [Field("class"), Caption("Class")]
    public FieldInformationClass FieldClass { get; set; }

    [Field("is_key"), Caption("Key")]
    public bool IsKey { get; set; }

    [Field("required"), Caption("Required")]
    public bool Required { get; set; }

    [Field("system"), Caption("System")]
    public bool IsSystem { get; set; }

    [MaxLength(130), Field("relation"), Caption("Relation")]
    public string? Relation { get; set; }

    [MaxLength(20), Field("obsolete"), Caption("Obsolete")]
    public string? Obsolete { get; set; }

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>A model page, with the page extensions that modify it.</summary>
[Table("page_information", Type = TableType.Virtual), Caption("Page Information")]
public class PageInformation : TableEntity
{
    /// <summary>The page class name: the page name as used in permissions.</summary>
    [Key, MaxLength(300), Field("page_name"), Caption("Page")]
    public string PageName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string PageCaption { get; set; } = string.Empty;

    [Field("kind"), Caption("Type")]
    public PageKind Kind { get; set; }

    [MaxLength(130), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    /// <summary>The built-in usage category or the caption of the extension's own one; empty if the page is not searchable.</summary>
    [MaxLength(100), Field("category"), Caption("Usage category")]
    public string Category { get; set; } = string.Empty;

    [Field("action_count"), Caption("Actions")]
    public int ActionCount { get; set; }

    /// <summary>The page extensions (<c>[ExtendsPage]</c>) that add fields or actions to it, as <c>Extension (Class)</c>, comma-separated.</summary>
    [MaxLength(2000), Field("extended_by"), Caption("Extended by")]
    public string ExtendedBy { get; set; } = string.Empty;
}

[Page(UsageCategory.Administration), Caption("Table Information")]
public class TableInformationList : ListPage<TableInformation>
{
    protected override void Build(ListBuilder<TableInformation> list)
    {
        list.Column(t => t.TableName).Width(260);
        list.Column(t => t.TableCaption);
        list.Column(t => t.ExtensionName).Width(200);
        list.Column(t => t.Kind).Width(140);
        list.Column(t => t.PerCompany).Width(110);
        list.Column(t => t.FieldCount).Width(90);
        list.Column(t => t.Records).Width(140);
        list.Column(t => t.SizeKb).Width(110);
        list.CardPage<TableInformationCard>();
        list.OrderBy(t => t.TableName);
    }

    [PageAction("Fields", Icon = Icon.List, Promoted = true, Area = ActionArea.Navigation, Tooltip = "The fields of this table.")]
    public void Fields(TableInformation table, ActionContext<TableInformation> context) => MetadataActions.Fields(table, context);

    [PageAction("Count records", Icon = Icon.Hash, Permission = "Read", Tooltip = "Counts the rows of this table exactly, per company.")]
    public Task Count(TableInformation table, ActionContext<TableInformation> context, MetadataInformationService metadata, CancellationToken cancellationToken)
        => MetadataActions.CountAsync(table, context, metadata, cancellationToken);
}

[Page, Caption("Table Information")]
public class TableInformationCard : CardPage<TableInformation>
{
    protected override void Build(CardBuilder<TableInformation> card)
    {
        card.Group("General", g =>
        {
            g.Field(t => t.TableName);
            g.Field(t => t.TableCaption);
            g.Field(t => t.ExtensionName);
            g.Field(t => t.ExtensionId);
            g.Field(t => t.Kind);
            g.Field(t => t.PerCompany);
            g.Field(t => t.Obsolete);
        });
        card.Group("Size", g =>
        {
            g.Field(t => t.FieldCount);
            g.Field(t => t.Records);
            g.Field(t => t.SizeKb);
        });
        card.Part<FieldInformationPart>().Link<FieldInformation>(f => f.TableName, t => t.TableName);
    }

    [PageAction("Count records", Icon = Icon.Hash, Permission = "Read", Promoted = true, Tooltip = "Counts the rows of this table exactly, per company.")]
    public Task Count(TableInformation table, ActionContext<TableInformation> context, MetadataInformationService metadata, CancellationToken cancellationToken)
        => MetadataActions.CountAsync(table, context, metadata, cancellationToken);
}

[Page(UsageCategory.Administration), Caption("Fields")]
public class FieldInformationList : ListPage<FieldInformation>
{
    protected override void Build(ListBuilder<FieldInformation> list)
    {
        list.Column(f => f.TableName).Width(240);
        list.Column(f => f.FieldKey).Width(200);
        list.Column(f => f.ColumnName).Width(180);
        list.Column(f => f.FieldCaption);
        list.Column(f => f.DataType).Width(150);
        list.Column(f => f.Length).Width(90);
        list.Column(f => f.FieldClass).Width(120);
        list.Column(f => f.IsKey).Width(80);
        list.Column(f => f.Relation).Width(200);
        list.Column(f => f.ExtensionName).Width(180);
        list.OrderBy(f => f.TableName);
    }
}

[Page, Caption("Fields")]
public class FieldInformationPart : ListPartPage<FieldInformation>
{
    protected override void Build(ListBuilder<FieldInformation> list)
    {
        list.Column(f => f.FieldKey).Width(200);
        list.Column(f => f.ColumnName).Width(180);
        list.Column(f => f.FieldCaption);
        list.Column(f => f.DataType).Width(150);
        list.Column(f => f.Length).Width(90);
        list.Column(f => f.FieldClass).Width(120);
        list.Column(f => f.IsKey).Width(80);
        list.Column(f => f.Relation).Width(200);
        list.Column(f => f.ExtensionName).Width(180);
    }
}

[Page(UsageCategory.Administration), Caption("Page Information")]
public class PageInformationList : ListPage<PageInformation>
{
    protected override void Build(ListBuilder<PageInformation> list)
    {
        list.Column(p => p.PageCaption).Width(220);
        list.Column(p => p.PageName).Width(320);
        list.Column(p => p.Kind).Width(110);
        list.Column(p => p.TableName).Width(240);
        list.Column(p => p.ExtensionName).Width(200);
        list.Column(p => p.Category).Width(150);
        list.Column(p => p.ActionCount).Width(90);
        list.Column(p => p.ExtendedBy);
        list.OrderBy(p => p.PageCaption);
    }

    [PageAction("Fields", Icon = Icon.List, Promoted = true, Area = ActionArea.Navigation, Tooltip = "The fields of the page's table.")]
    public void Fields(PageInformation page, ActionContext<PageInformation> context)
        => context.OpenFiltered<FieldInformationList>(new() { [nameof(FieldInformation.TableName)] = page.TableName });
}

internal static class MetadataActions
{
    public static void Fields(TableInformation table, ActionContext context)
        => context.OpenFiltered<FieldInformationList>(new() { [nameof(FieldInformation.TableName)] = table.TableName });

    public static async Task CountAsync(TableInformation table, ActionContext context, MetadataInformationService metadata, CancellationToken cancellationToken)
    {
        var counts = await PlatformErrors.RunAsync(() => metadata.CountAsync(table.TableName, cancellationToken));
        var text = counts.Count == 0
            ? T("The table has no rows.")
            : string.Join(Environment.NewLine, counts.Select(c => $"{(c.Company ?? T("(all companies)"))}: {c.Records.ToString("N0", CultureInfo.CurrentCulture)}"));
        context.Show(T("Records · {0}", table.TableName), text);
    }
}

/// <summary>Backs the metadata virtual tables and the "Count records" action.</summary>
public sealed class MetadataInformationService(IMetadataModelProvider models, IDbContextFactory<PlatformDbContext> factory, IServiceProvider services)
{
    public static string NameOf(TableMetadata table) => $"{table.Schema}.{table.Name}";

    public IReadOnlyList<TableInformation> Tables(IReadOnlyDictionary<string, (long? Records, long? SizeKb)> statistics) =>
    [
        .. models.Current.Tables.Select(t =>
        {
            var name = NameOf(t);
            var stats = statistics.GetValueOrDefault(name);
            return new TableInformation
            {
                TableName = name, TableCaption = t.Caption, ExtensionName = t.Extension.Name, ExtensionId = t.Extension.Id,
                Kind = t.IsExtension ? TableInformationKind.TableExtension : t.IsVirtual ? TableInformationKind.Virtual : t.IsQuery ? TableInformationKind.Query : t.IsSetup ? TableInformationKind.Setup : TableInformationKind.Normal,
                PerCompany = t.DataPerCompany, FieldCount = t.Fields.Count(f => !f.IsVariable), Records = stats.Records, SizeKb = stats.SizeKb,
                Obsolete = t.Obsolete?.ToString(),
            };
        }),
    ];

    public IReadOnlyList<FieldInformation> Fields() =>
    [
        .. models.Current.Tables.Where(t => !t.IsExtension).SelectMany(t => t.AllFields.Where(f => !f.IsVariable).Select(f => new FieldInformation
        {
            TableName = NameOf(t), FieldKey = f.Key, ColumnName = f.IsStored ? f.Name : string.Empty, FieldCaption = f.Caption,
            DataType = TypeName(f.ClrType), Length = f.MaxLength,
            FieldClass = f.Flow is not null ? FieldInformationClass.FlowField : f.IsComputed ? FieldInformationClass.Computed : f.IsFlowFilter ? FieldInformationClass.FlowFilter : FieldInformationClass.Normal,
            IsKey = f.IsKey, Required = f.IsRequired, IsSystem = f.IsSystem, Relation = f.Relation is { } relation ? NameOf(relation.Table) : null,
            Obsolete = f.Obsolete?.ToString(), ExtensionName = f.Owner.Extension.Name,
        })),
    ];

    public IReadOnlyList<PageInformation> Pages()
    {
        var model = models.Current;
        string Extender(Type type) => $"{model.Extensions.FirstOrDefault(e => e.Assembly == type.Assembly)?.Name ?? type.Assembly.GetName().Name} ({type.Name})";
        return
        [
            .. model.Pages.Select(p => new PageInformation
            {
                PageName = p.Name, PageCaption = p.Caption, Kind = p.Kind, TableName = NameOf(p.Table), ExtensionName = p.Extension.Name,
                Category = p.CustomCategory?.Caption ?? (p.Category == UsageCategory.None ? string.Empty : Of(typeof(UsageCategory).Assembly, ExtensibleEnums.Words(p.Category.ToString()))), ActionCount = p.Actions.Count, ExtendedBy = string.Join(", ", p.ExtendedBy.Select(Extender)),
            }),
        ];
    }

    /// <summary>Estimated rows and size of each PostgreSQL table in the environment, keyed by <c>schema.table</c>.</summary>
    public async Task<IReadOnlyDictionary<string, (long? Records, long? SizeKb)>> StatisticsAsync(CancellationToken cancellationToken)
    {
        var schemas = models.Current.Tables.Select(t => t.Schema).Distinct().ToArray();
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.nspname, c.relname, c.reltuples::bigint, pg_total_relation_size(c.oid) / 1024
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND n.nspname = ANY(@schemas)
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "schemas";
        parameter.Value = schemas;
        command.Parameters.Add(parameter);
        var result = new Dictionary<string, (long?, long?)>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var tuples = reader.GetInt64(2);
            result[$"{reader.GetString(0)}.{reader.GetString(1)}"] = (tuples < 0 ? null : tuples, reader.GetInt64(3));
        }
        return result;
    }

    /// <summary>Counts the actual rows, per company if the table is per company. Requires read permission on the table.</summary>
    public async Task<IReadOnlyList<(string? Company, long Records)>> CountAsync(string tableName, CancellationToken cancellationToken)
    {
        var table = models.Current.Tables.FirstOrDefault(t => NameOf(t) == tableName && t.IsStored)
            ?? throw new InvalidOperationException(T("{0} is not a table of the database: virtual tables have no rows to count.", tableName));
        services.GetService<IPermissions>()?.Require(table.ClrType, TablePermission.Read);
        static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
        var target = $"{Quote(table.Schema)}.{Quote(table.Name)}";
        var perCompany = table.DataPerCompany && !table.IsExtension;
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = perCompany
            ? $"SELECT {Quote(MetadataCompiler.CompanyFieldName)}, count(*) FROM {target} GROUP BY 1 ORDER BY 1"
            : $"SELECT NULL::text, count(*) FROM {target} HAVING count(*) > 0";
        var result = new List<(string?, long)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt64(1)));
        return result;
    }

    /// <summary>The field type under a neutral name (Text, Integer, Decimal…).</summary>
    public static string TypeName(Type type)
    {
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        if (plain.IsEnum) return $"Enum ({plain.Name})";
        if (ExtensibleEnums.IsExtensible(plain)) return $"Enum ({plain.Name}, extensible)";
        return plain switch
        {
            _ when plain == typeof(string) => "Text",
            _ when plain == typeof(int) || plain == typeof(short) => "Integer",
            _ when plain == typeof(long) => "BigInteger",
            _ when plain == typeof(decimal) || plain == typeof(double) || plain == typeof(float) => "Decimal",
            _ when plain == typeof(bool) => "Boolean",
            _ when plain == typeof(DateOnly) => "Date",
            _ when plain == typeof(TimeOnly) => "Time",
            _ when plain == typeof(DateTime) || plain == typeof(DateTimeOffset) => "DateTime",
            _ when plain == typeof(Guid) => "Guid",
            _ when plain == typeof(byte[]) => "Blob",
            _ when plain == typeof(System.Text.Json.JsonDocument) => "JSON",
            _ => plain.Name,
        };
    }
}

public sealed class TableInformationSource(MetadataInformationService metadata) : TableSource<TableInformation>
{
    public override async Task<IReadOnlyList<TableInformation>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => metadata.Tables(await metadata.StatisticsAsync(cancellationToken));
}

public sealed class FieldInformationSource(MetadataInformationService metadata) : TableSource<FieldInformation>
{
    public override Task<IReadOnlyList<FieldInformation>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult(metadata.Fields());
}

public sealed class PageInformationSource(MetadataInformationService metadata) : TableSource<PageInformation>
{
    public override Task<IReadOnlyList<PageInformation>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult(metadata.Pages());
}

/// <summary>
/// Page inspection (Ctrl+Alt+F1) and the metadata pages: read the metadata virtual tables and open their pages.
/// SUPER already includes it; consultants and support users get it separately.
/// </summary>
[PermissionSet("PAGE INSPECTION", "Page inspection and metadata")]
public sealed class PageInspectionPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<TableInformation>(TablePermission.Read)
        .Table<FieldInformation>(TablePermission.Read)
        .Table<PageInformation>(TablePermission.Read)
        .Page<TableInformationList>()
        .Page<TableInformationCard>()
        .Page<FieldInformationList>()
        .Page<FieldInformationPart>()
        .Page<PageInformationList>();
}
