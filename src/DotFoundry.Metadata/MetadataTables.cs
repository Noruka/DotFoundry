using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// The rows of the metadata virtual tables (<see cref="TableInformation"/>, <see cref="EnumInformation"/>…), projected
/// from a compiled model. Both the metadata pages and <c>IDataContext.Query&lt;T&gt;()</c> read them from here.
/// </summary>
public static class MetadataTables
{
    private static readonly Dictionary<Type, Func<MetadataModel, IEnumerable<TableEntity>>> Builders = new()
    {
        [typeof(TableInformation)] = m => Tables(m),
        [typeof(FieldInformation)] = m => Fields(m),
        [typeof(PageInformation)] = m => Pages(m),
        [typeof(PageActionInformation)] = m => PageActions(m),
        [typeof(EnumInformation)] = m => Enums(m),
        [typeof(EnumValueInformation)] = m => EnumValues(m),
        [typeof(ReportInformation)] = m => Reports(m),
        [typeof(QueryInformation)] = m => Queries(m),
        [typeof(PermissionSetInformation)] = m => PermissionSets(m),
        [typeof(PermissionInformation)] = m => Permissions(m),
        [typeof(ExtensionInformation)] = m => Extensions(m),
    };

    /// <summary>Whether the type is a metadata table computed here.</summary>
    public static bool Provides(Type type) => Builders.ContainsKey(type);

    /// <summary>The rows of a metadata table, or null if the type is not one.</summary>
    public static IReadOnlyList<TableEntity>? Rows(MetadataModel model, Type type)
        => Builders.TryGetValue(type, out var build) ? [.. build(model)] : null;

    public static string NameOf(TableMetadata table) => $"{table.Schema}.{table.Name}";

    /// <summary>The name of the extension that declares something in that assembly, or the assembly's name.</summary>
    public static string ExtensionOf(MetadataModel model, Assembly? assembly)
        => model.Extensions.FirstOrDefault(e => e.Assembly == assembly)?.Name ?? assembly?.GetName().Name ?? string.Empty;

    /// <summary>Tables without their row and size estimates (only the page reads them from PostgreSQL).</summary>
    public static IReadOnlyList<TableInformation> Tables(MetadataModel model) =>
    [
        .. model.Tables.Select(t => new TableInformation
        {
            TableName = NameOf(t), TableCaption = t.Caption, ExtensionName = t.Extension.Name, ExtensionId = t.Extension.Id,
            Kind = t.IsExtension ? TableInformationKind.TableExtension : t.IsVirtual ? TableInformationKind.Virtual : t.IsQuery ? TableInformationKind.Query : t.IsSetup ? TableInformationKind.Setup : TableInformationKind.Normal,
            PerCompany = t.DataPerCompany, FieldCount = t.Fields.Count(f => !f.IsVariable), Obsolete = t.Obsolete?.ToString(),
        }),
    ];

    public static IReadOnlyList<FieldInformation> Fields(MetadataModel model) =>
    [
        .. model.Tables.Where(t => !t.IsExtension).SelectMany(t => t.AllFields.Where(f => !f.IsVariable).Select(f => new FieldInformation
        {
            TableName = NameOf(t), FieldKey = f.Key, ColumnName = f.IsStored ? f.Name : string.Empty, FieldCaption = f.Caption,
            DataType = TypeName(f.ClrType), Length = f.MaxLength,
            FieldClass = f.Flow is not null ? FieldInformationClass.FlowField : f.IsComputed ? FieldInformationClass.Computed : f.IsFlowFilter ? FieldInformationClass.FlowFilter : FieldInformationClass.Normal,
            IsKey = f.IsKey, Required = f.IsRequired, IsSystem = f.IsSystem, Relation = f.Relation is { } relation ? NameOf(relation.Table) : null,
            Obsolete = f.Obsolete?.ToString(), ExtensionName = f.Owner.Extension.Name,
        })),
    ];

    public static IReadOnlyList<PageInformation> Pages(MetadataModel model) =>
    [
        .. model.Pages.Select(p => new PageInformation
        {
            PageName = p.Name, PageCaption = p.Caption, Kind = p.Kind, TableName = NameOf(p.Table), ExtensionName = p.Extension.Name,
            Category = CategoryCaption(p.Category, p.CustomCategory), ActionCount = p.Actions.Count,
            ExtendedBy = string.Join(", ", p.ExtendedBy.Select(type => $"{ExtensionOf(model, type.Assembly)} ({type.Name})")),
        }),
    ];

    public static IReadOnlyList<PageActionInformation> PageActions(MetadataModel model) =>
    [
        .. model.Pages.SelectMany(p => p.Actions.Select(a => new PageActionInformation
        {
            PageName = p.Name, ActionName = a.Name, ActionCaption = a.Caption, Area = a.Area, Scope = a.Scope, Promoted = a.Promoted,
            Group = a.GroupText, Permission = a.EffectivePermission, Confirm = a.Confirm is not null, FromPageExtension = a.IsExtension,
            ExtensionName = ExtensionOf(model, a.Method.DeclaringType?.Assembly),
        })),
    ];

    public static IReadOnlyList<EnumInformation> Enums(MetadataModel model) =>
    [
        .. model.Enums.Select(e => new EnumInformation
        {
            EnumName = e.ClrType.FullName ?? e.ClrType.Name, ShortName = e.ClrType.Name,
            Kind = e.IsExtensible ? EnumInformationKind.Extensible : e.IsFlags ? EnumInformationKind.Flags : EnumInformationKind.Enum,
            ExtensionName = ExtensionOf(model, e.ClrType.Assembly), ValueCount = e.Values.Count,
            Interfaces = string.Join(", ", e.Interfaces.Select(i => i.Interface.Name)),
        }),
    ];

    public static IReadOnlyList<EnumValueInformation> EnumValues(MetadataModel model) =>
    [
        .. model.Enums.SelectMany(e => e.Values.Select(v => new EnumValueInformation
        {
            EnumName = e.ClrType.FullName ?? e.ClrType.Name, Ordinal = v.Ordinal, ValueName = v.Name, ValueCaption = v.Caption, Style = v.Style,
            Obsolete = v.Obsolete?.ToString(), ExtensionName = v.Extension?.Name ?? ExtensionOf(model, v.Assembly),
        })),
    ];

    public static IReadOnlyList<ReportInformation> Reports(MetadataModel model) =>
    [
        .. model.Reports.Select(r => new ReportInformation
        {
            ReportName = r.Name, ReportCaption = r.Caption, ClassName = r.ClrType.FullName ?? r.ClrType.Name, ExtensionName = r.Extension.Name,
            Category = CategoryCaption(r.Category, r.CustomCategory), DataItemCount = r.AllItems.Count(), Tables = string.Join(", ", r.AllItems.Select(i => NameOf(i.Table)).Distinct()),
            HasRequest = r.HasRequest, Background = r.Background,
        }),
    ];

    public static IReadOnlyList<QueryInformation> Queries(MetadataModel model) =>
    [
        .. model.Tables.Where(t => t.Query is not null).Select(t => new QueryInformation
        {
            QueryName = NameOf(t), QueryCaption = t.Caption, ExtensionName = t.Extension.Name, DataItemCount = t.Query!.DataItems.Count,
            ColumnCount = t.Query.Columns.Count, Grouped = t.Query.IsGrouped, Top = t.Query.Top,
            Sources = string.Join(", ", t.Query.Sources.Select(NameOf)),
        }),
    ];

    public static IReadOnlyList<PermissionSetInformation> PermissionSets(MetadataModel model) =>
    [
        .. model.PermissionSets.Select(s => new PermissionSetInformation
        {
            Code = s.Code, SetName = s.Name, ExtensionName = s.Extension.Name, TableCount = s.Tables.Count, PageCount = s.Pages.Count,
            ReportCount = s.Reports.Count, IndirectCount = s.Indirect.Count,
        }),
    ];

    public static IReadOnlyList<PermissionInformation> Permissions(MetadataModel model)
    {
        static PermissionInformation Table(string set, TableMetadata table, TablePermission permission, bool indirect) => new()
        {
            SetCode = set, ObjectKind = PermissionObjectKind.Table, ObjectName = NameOf(table), ObjectCaption = table.Caption, Indirect = indirect,
            Read = permission.HasFlag(TablePermission.Read), Insert = permission.HasFlag(TablePermission.Insert),
            Modify = permission.HasFlag(TablePermission.Modify), Delete = permission.HasFlag(TablePermission.Delete),
        };
        var rows = new List<PermissionInformation>();
        foreach (var set in model.PermissionSets)
        {
            // A set may name the same object twice (two Table<T>() calls): its rights add up.
            rows.AddRange(set.Tables.GroupBy(t => t.Table).Select(g => Table(set.Code, g.Key, g.Aggregate(TablePermission.None, (all, t) => all | t.Permission), false)));
            rows.AddRange(set.Indirect.GroupBy(t => t.Table).Select(g => Table(set.Code, g.Key, g.Aggregate(TablePermission.None, (all, t) => all | t.Permission), true)));
            rows.AddRange(set.Pages.Distinct().Select(p => new PermissionInformation { SetCode = set.Code, ObjectKind = PermissionObjectKind.Page, ObjectName = p.Name, ObjectCaption = p.Caption }));
            rows.AddRange(set.Reports.Distinct().Select(r => new PermissionInformation
                { SetCode = set.Code, ObjectKind = PermissionObjectKind.Report, ObjectName = r.ClrType.FullName ?? r.ClrType.Name, ObjectCaption = r.Caption }));
        }
        return rows;
    }

    public static IReadOnlyList<ExtensionInformation> Extensions(MetadataModel model) =>
    [
        .. model.Extensions.Select(e => new ExtensionInformation
        {
            ExtensionId = e.Id, ExtensionName = e.Name, Version = ExtensionVersion.Format(e.Version), SchemaName = e.Schema,
            Dependencies = string.Join(", ", e.Dependencies.Select(d => d.ToString())),
            TableCount = model.Tables.Count(t => t.Extension == e && !t.IsQuery), QueryCount = model.Tables.Count(t => t.Extension == e && t.IsQuery),
            PageCount = model.Pages.Count(p => p.Extension == e), ReportCount = model.Reports.Count(r => r.Extension == e),
        }),
    ];

    /// <summary>The caption of a built-in usage category or of an extension's own one; empty for none.</summary>
    public static string CategoryCaption(DotFoundry.Pages.UsageCategory category, UsageCategoryMetadata? custom)
        => custom?.Caption ?? (category == DotFoundry.Pages.UsageCategory.None ? string.Empty
            : DotFoundry.Globalization.Translations.Of(typeof(DotFoundry.Pages.UsageCategory).Assembly, ExtensibleEnums.Words(category.ToString())));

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
