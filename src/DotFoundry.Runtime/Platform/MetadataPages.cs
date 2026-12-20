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

// The pages of the metadata virtual tables declared in the SDK (DotFoundry.Metadata): the environment model's tables,
// fields, pages, actions, enums, reports, queries, permission sets and extensions. They use regular table permissions
// (not admin-only) and never show row data.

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

    [PageAction("Actions", Icon = Icon.Zap, Promoted = true, Area = ActionArea.Navigation, Tooltip = "The actions of this page.")]
    public void Actions(PageInformation page, ActionContext<PageInformation> context)
        => context.OpenFiltered<PageActionInformationList>(new() { [nameof(PageActionInformation.PageName)] = page.PageName });
}

[Page(UsageCategory.Administration), Caption("Page Actions")]
public class PageActionInformationList : ListPage<PageActionInformation>
{
    protected override void Build(ListBuilder<PageActionInformation> list)
    {
        list.Column(a => a.PageName).Width(320);
        list.Column(a => a.ActionName).Width(180);
        list.Column(a => a.ActionCaption).Width(200);
        list.Column(a => a.Area).Width(120);
        list.Column(a => a.Scope).Width(110);
        list.Column(a => a.Promoted).Width(100);
        list.Column(a => a.Group).Width(150);
        list.Column(a => a.Permission).Width(110);
        list.Column(a => a.Confirm).Width(120);
        list.Column(a => a.FromPageExtension).Width(150);
        list.Column(a => a.ExtensionName).Width(200);
        list.OrderBy(a => a.PageName);
    }
}

[Page(UsageCategory.Administration), Caption("Enum Information")]
public class EnumInformationList : ListPage<EnumInformation>
{
    protected override void Build(ListBuilder<EnumInformation> list)
    {
        list.Column(e => e.ShortName).Width(200);
        list.Column(e => e.EnumName).Width(340);
        list.Column(e => e.Kind).Width(120);
        list.Column(e => e.ValueCount).Width(90);
        list.Column(e => e.ExtensionName).Width(200);
        list.Column(e => e.Interfaces);
        list.CardPage<EnumInformationCard>();
        list.OrderBy(e => e.ShortName);
    }

    [PageAction("Values", Icon = Icon.List, Promoted = true, Area = ActionArea.Navigation, Tooltip = "The values of this enum.")]
    public void Values(EnumInformation value, ActionContext<EnumInformation> context)
        => context.OpenFiltered<EnumValueInformationList>(new() { [nameof(EnumValueInformation.EnumName)] = value.EnumName });
}

[Page, Caption("Enum Information")]
public class EnumInformationCard : CardPage<EnumInformation>
{
    protected override void Build(CardBuilder<EnumInformation> card)
    {
        card.Group("General", g =>
        {
            g.Field(e => e.ShortName);
            g.Field(e => e.EnumName);
            g.Field(e => e.Kind);
            g.Field(e => e.ExtensionName);
            g.Field(e => e.ValueCount);
            g.Field(e => e.Interfaces);
        });
        card.Part<EnumValueInformationPart>().Link<EnumValueInformation>(v => v.EnumName, e => e.EnumName);
    }
}

[Page(UsageCategory.Administration), Caption("Enum Values")]
public class EnumValueInformationList : ListPage<EnumValueInformation>
{
    protected override void Build(ListBuilder<EnumValueInformation> list)
    {
        list.Column(v => v.EnumName).Width(340);
        list.Column(v => v.Ordinal).Width(90);
        list.Column(v => v.ValueName).Width(180);
        list.Column(v => v.ValueCaption);
        list.Column(v => v.Style).Width(120);
        list.Column(v => v.Obsolete).Width(110);
        list.Column(v => v.ExtensionName).Width(200);
        list.OrderBy(v => v.EnumName);
    }
}

[Page, Caption("Enum Values")]
public class EnumValueInformationPart : ListPartPage<EnumValueInformation>
{
    protected override void Build(ListBuilder<EnumValueInformation> list)
    {
        list.Column(v => v.Ordinal).Width(90);
        list.Column(v => v.ValueName).Width(180);
        list.Column(v => v.ValueCaption);
        list.Column(v => v.Style).Width(120);
        list.Column(v => v.Obsolete).Width(110);
        list.Column(v => v.ExtensionName).Width(200);
        list.OrderBy(v => v.Ordinal);
    }
}

[Page(UsageCategory.Administration), Caption("Report Information")]
public class ReportInformationList : ListPage<ReportInformation>
{
    protected override void Build(ListBuilder<ReportInformation> list)
    {
        list.Column(r => r.ReportCaption).Width(220);
        list.Column(r => r.ReportName).Width(200);
        list.Column(r => r.ClassName).Width(320);
        list.Column(r => r.ExtensionName).Width(200);
        list.Column(r => r.Category).Width(150);
        list.Column(r => r.DataItemCount).Width(110);
        list.Column(r => r.HasRequest).Width(130);
        list.Column(r => r.Background).Width(120);
        list.Column(r => r.Tables);
        list.OrderBy(r => r.ReportCaption);
    }
}

[Page(UsageCategory.Administration), Caption("Query Information")]
public class QueryInformationList : ListPage<QueryInformation>
{
    protected override void Build(ListBuilder<QueryInformation> list)
    {
        list.Column(q => q.QueryCaption).Width(220);
        list.Column(q => q.QueryName).Width(260);
        list.Column(q => q.ExtensionName).Width(200);
        list.Column(q => q.DataItemCount).Width(110);
        list.Column(q => q.ColumnCount).Width(100);
        list.Column(q => q.Grouped).Width(100);
        list.Column(q => q.Top).Width(80);
        list.Column(q => q.Sources);
        list.OrderBy(q => q.QueryCaption);
    }

    [PageAction("Fields", Icon = Icon.List, Promoted = true, Area = ActionArea.Navigation, Tooltip = "The columns and filter fields of this query.")]
    public void Fields(QueryInformation query, ActionContext<QueryInformation> context)
        => context.OpenFiltered<FieldInformationList>(new() { [nameof(FieldInformation.TableName)] = query.QueryName });
}

[Page(UsageCategory.Administration), Caption("Permission Set Information")]
public class PermissionSetInformationList : ListPage<PermissionSetInformation>
{
    protected override void Build(ListBuilder<PermissionSetInformation> list)
    {
        list.Column(s => s.Code).Width(200);
        list.Column(s => s.SetName);
        list.Column(s => s.ExtensionName).Width(200);
        list.Column(s => s.TableCount).Width(90);
        list.Column(s => s.PageCount).Width(90);
        list.Column(s => s.ReportCount).Width(90);
        list.Column(s => s.IndirectCount).Width(90);
        list.CardPage<PermissionSetInformationCard>();
        list.OrderBy(s => s.Code);
    }

    [PageAction("Permissions", Icon = Icon.ShieldCheck, Promoted = true, Area = ActionArea.Navigation, Tooltip = "What this permission set grants.")]
    public void Permissions(PermissionSetInformation set, ActionContext<PermissionSetInformation> context)
        => context.OpenFiltered<PermissionInformationList>(new() { [nameof(PermissionInformation.SetCode)] = set.Code });
}

[Page, Caption("Permission Set Information")]
public class PermissionSetInformationCard : CardPage<PermissionSetInformation>
{
    protected override void Build(CardBuilder<PermissionSetInformation> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.Code);
            g.Field(s => s.SetName);
            g.Field(s => s.ExtensionName);
        });
        card.Group("Objects", g =>
        {
            g.Field(s => s.TableCount);
            g.Field(s => s.PageCount);
            g.Field(s => s.ReportCount);
            g.Field(s => s.IndirectCount);
        });
        card.Part<PermissionInformationPart>().Link<PermissionInformation>(p => p.SetCode, s => s.Code);
    }
}

[Page(UsageCategory.Administration), Caption("Permission Information")]
public class PermissionInformationList : ListPage<PermissionInformation>
{
    protected override void Build(ListBuilder<PermissionInformation> list)
    {
        list.Column(p => p.SetCode).Width(200);
        list.Column(p => p.ObjectKind).Width(120);
        list.Column(p => p.ObjectCaption);
        list.Column(p => p.ObjectName);
        list.Column(p => p.Indirect).Width(90);
        list.Column(p => p.Read).Width(80);
        list.Column(p => p.Insert).Width(80);
        list.Column(p => p.Modify).Width(80);
        list.Column(p => p.Delete).Width(80);
        list.OrderBy(p => p.SetCode);
    }
}

[Page, Caption("Permissions")]
public class PermissionInformationPart : ListPartPage<PermissionInformation>
{
    protected override void Build(ListBuilder<PermissionInformation> list)
    {
        list.Column(p => p.ObjectKind).Width(120);
        list.Column(p => p.ObjectCaption);
        list.Column(p => p.ObjectName);
        list.Column(p => p.Indirect).Width(90);
        list.Column(p => p.Read).Width(80);
        list.Column(p => p.Insert).Width(80);
        list.Column(p => p.Modify).Width(80);
        list.Column(p => p.Delete).Width(80);
    }
}

[Page(UsageCategory.Administration), Caption("Extension Information")]
public class ExtensionInformationList : ListPage<ExtensionInformation>
{
    protected override void Build(ListBuilder<ExtensionInformation> list)
    {
        list.Column(e => e.ExtensionName).Width(220);
        list.Column(e => e.ExtensionId).Width(220);
        list.Column(e => e.Version).Width(100);
        list.Column(e => e.SchemaName).Width(180);
        list.Column(e => e.TableCount).Width(90);
        list.Column(e => e.PageCount).Width(90);
        list.Column(e => e.ReportCount).Width(90);
        list.Column(e => e.QueryCount).Width(90);
        list.Column(e => e.Dependencies);
        list.OrderBy(e => e.ExtensionName);
    }

    [PageAction("Tables", Icon = Icon.List, Promoted = true, Area = ActionArea.Navigation, Tooltip = "The tables of this extension.")]
    public void Tables(ExtensionInformation extension, ActionContext<ExtensionInformation> context)
        => context.OpenFiltered<TableInformationList>(new() { [nameof(TableInformation.ExtensionId)] = extension.ExtensionId });

    [PageAction("Pages", Icon = Icon.ExternalLink, Area = ActionArea.Navigation, Tooltip = "The pages of this extension.")]
    public void Pages(ExtensionInformation extension, ActionContext<ExtensionInformation> context)
        => context.OpenFiltered<PageInformationList>(new() { [nameof(PageInformation.ExtensionName)] = extension.ExtensionName });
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

/// <summary>The rows of the metadata tables for the pages, plus what only the page shows: estimated rows and size, exact counts.</summary>
public sealed class MetadataInformationService(IMetadataModelProvider models, IDbContextFactory<PlatformDbContext> factory, IServiceProvider services)
{
    /// <summary>The model's tables with their estimated rows and size.</summary>
    public IReadOnlyList<TableInformation> Tables(IReadOnlyDictionary<string, (long? Records, long? SizeKb)> statistics)
    {
        var tables = MetadataTables.Tables(models.Current);
        foreach (var table in tables)
            (table.Records, table.SizeKb) = statistics.GetValueOrDefault(table.TableName);
        return tables;
    }

    /// <summary>The rows of any other metadata table.</summary>
    public IReadOnlyList<T> Rows<T>() where T : TableEntity => [.. MetadataTables.Rows(models.Current, typeof(T))!.Cast<T>()];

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
        var table = models.Current.Tables.FirstOrDefault(t => MetadataTables.NameOf(t) == tableName && t.IsStored)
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
}

public sealed class TableInformationSource(MetadataInformationService metadata) : TableSource<TableInformation>
{
    public override async Task<IReadOnlyList<TableInformation>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => metadata.Tables(await metadata.StatisticsAsync(cancellationToken));
}

/// <summary>The source of a metadata table that needs nothing beyond the model.</summary>
public sealed class MetadataTableSource<T>(MetadataInformationService metadata) : TableSource<T> where T : TableEntity
{
    public override Task<IReadOnlyList<T>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult(metadata.Rows<T>());
}

/// <summary>
/// Page inspection (Ctrl+Alt+F1) and the metadata pages: read the metadata virtual tables and open their pages.
/// SUPER already includes it; consultants and support users get it separately. Extension code that reads the metadata
/// tables on behalf of any user grants itself read on them as an indirect permission.
/// </summary>
[PermissionSet("PAGE INSPECTION", "Page inspection and metadata")]
public sealed class PageInspectionPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<TableInformation>(TablePermission.Read)
        .Table<FieldInformation>(TablePermission.Read)
        .Table<PageInformation>(TablePermission.Read)
        .Table<PageActionInformation>(TablePermission.Read)
        .Table<EnumInformation>(TablePermission.Read)
        .Table<EnumValueInformation>(TablePermission.Read)
        .Table<ReportInformation>(TablePermission.Read)
        .Table<QueryInformation>(TablePermission.Read)
        .Table<PermissionSetInformation>(TablePermission.Read)
        .Table<PermissionInformation>(TablePermission.Read)
        .Table<ExtensionInformation>(TablePermission.Read)
        .Page<TableInformationList>()
        .Page<TableInformationCard>()
        .Page<FieldInformationList>()
        .Page<FieldInformationPart>()
        .Page<PageInformationList>()
        .Page<PageActionInformationList>()
        .Page<EnumInformationList>()
        .Page<EnumInformationCard>()
        .Page<EnumValueInformationList>()
        .Page<EnumValueInformationPart>()
        .Page<ReportInformationList>()
        .Page<QueryInformationList>()
        .Page<PermissionSetInformationList>()
        .Page<PermissionSetInformationCard>()
        .Page<PermissionInformationList>()
        .Page<PermissionInformationPart>()
        .Page<ExtensionInformationList>();
}
