using System.Linq.Expressions;
using DotFoundry.Globalization;
using DotFoundry.Pages;
using DotFoundry.Reports;

namespace DotFoundry.Metadata;

/// <summary>
/// An installed report, validated against the model's tables: its dataset as a tree of data items and its PDF and Excel
/// layouts as declared.
/// </summary>
public sealed class ReportMetadata
{
    internal ReportMetadata(Type clrType, string name, string caption, UsageCategory category, ExtensionMetadata extension, TableMetadata? options,
        IReadOnlyList<ReportItemMetadata> items, PdfDocumentLayout pdf, ExcelWorkbookLayout excel, bool background)
    {
        ClrType = clrType;
        Name = name;
        SourceCaption = caption;
        Category = category;
        Extension = extension;
        Options = options;
        Items = items;
        Pdf = pdf;
        Excel = excel;
        Background = background;
    }

    public Type ClrType { get; }

    /// <summary>The report's identity (<see cref="ReportAttribute.Name"/>), also its address.</summary>
    public string Name { get; }

    /// <summary>The caption in code, in English.</summary>
    public string SourceCaption { get; }

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);

    public UsageCategory Category { get; }

    /// <summary>The extension's own search group (<see cref="ReportAttribute.CategoryType"/>), or null.</summary>
    public UsageCategoryMetadata? CustomCategory { get; init; }

    public bool Searchable => Category != UsageCategory.None || CustomCategory is not null;

    public ExtensionMetadata Extension { get; }

    /// <summary>The virtual options table, or null if the report has no options.</summary>
    public TableMetadata? Options { get; }

    /// <summary>The top-level data items of the dataset.</summary>
    public IReadOnlyList<ReportItemMetadata> Items { get; }

    /// <summary>All data items, top-down in declaration order.</summary>
    public IEnumerable<ReportItemMetadata> AllItems => Items.SelectMany(i => i.SelfAndDescendants);

    public PdfDocumentLayout Pdf { get; }

    public ExcelWorkbookLayout Excel { get; }

    /// <summary>Always runs in the background (<see cref="ReportAttribute.Background"/>).</summary>
    public bool Background { get; }

    /// <summary>The data item for the table, or null if it is not in the dataset.</summary>
    public ReportItemMetadata? FindItem(Type entityType) => AllItems.FirstOrDefault(i => i.Table.ClrType == entityType);

    /// <summary>Whether the request has anything for the user to fill in or filter.</summary>
    public bool HasRequest => Options is not null || AllItems.Any(i => i.RequestFilters.Count > 0);

    public override string ToString() => Name;
}

/// <summary>A dataset item: its table, how it links to its parent, its filters, its sort order and its columns.</summary>
public sealed class ReportItemMetadata
{
    internal ReportItemMetadata(TableMetadata table, string? captionKey, Type reportType, int depth) { Table = table; CaptionKey = captionKey; ReportType = reportType; Depth = depth; }

    public TableMetadata Table { get; }

    /// <summary>The caption declared with <c>Caption(...)</c> (the translation key), or null.</summary>
    public string? CaptionKey { get; }

    /// <summary>The report class (owner of the translations).</summary>
    public Type ReportType { get; }

    /// <summary>The item's caption: the declared one (translated) or its table's.</summary>
    public string Caption => CaptionKey is null ? Table.Caption : Translations.Of(ReportType.Assembly, CaptionKey);

    /// <summary>0 for top-level items.</summary>
    public int Depth { get; }

    public ReportItemMetadata? Parent { get; internal set; }

    /// <summary>The equalities linking to the parent: (item field, parent field).</summary>
    public IReadOnlyList<(FieldMetadata Field, FieldMetadata ParentField)> Link { get; internal set; } = [];

    /// <summary>The fixed LINQ filters: on the row, or on the options and the row.</summary>
    public IReadOnlyList<LambdaExpression> Where { get; internal set; } = [];

    /// <summary>The fields the user can filter in the request.</summary>
    public IReadOnlyList<FieldMetadata> RequestFilters { get; internal set; } = [];

    /// <summary>The row order (always ends with the primary key so it is stable).</summary>
    public IReadOnlyList<(FieldMetadata Field, bool Descending)> OrderBy { get; internal set; } = [];

    public int? Take { get; internal set; }

    /// <summary>The item's columns: those declared with <c>Columns</c> (or the table's), then the computed ones.</summary>
    public IReadOnlyList<ReportColumnMetadata> Columns { get; internal set; } = [];

    /// <summary>The columns computed in C#.</summary>
    public IReadOnlyList<ReportComputeLayout> Computed { get; internal set; } = [];

    public IReadOnlyList<ReportItemMetadata> Children { get; internal set; } = [];

    /// <summary>A parent row is output only if it has rows in this item.</summary>
    public bool RequiredByParent { get; internal set; }

    public IEnumerable<ReportItemMetadata> SelfAndDescendants => Children.SelectMany(c => c.SelfAndDescendants).Prepend(this);

    /// <summary>This item and its parents, from the nearest up to the top level.</summary>
    public IEnumerable<ReportItemMetadata> SelfAndAncestors
    {
        get
        {
            for (var item = this; item is not null; item = item.Parent)
                yield return item;
        }
    }

    /// <summary>The column of a table field or of a computed column (by name), or null.</summary>
    public ReportColumnMetadata? FindColumn(ReportColumnRef column)
    {
        if (column.Computed is { } name)
            return Computed.FirstOrDefault(c => c.Name == name) is { } computed ? new ReportColumnMetadata(this, null, computed) : null;
        return column.Property is not null && Table.FindField(column.Property) is { } field ? new ReportColumnMetadata(this, field, null) : null;
    }

    public override string ToString() => Table.ClrType.Name;
}

/// <summary>An item column: a field of its table or a computed column.</summary>
public sealed class ReportColumnMetadata(ReportItemMetadata item, FieldMetadata? field, ReportComputeLayout? computed)
{
    public ReportItemMetadata Item { get; } = item;

    public FieldMetadata? Field { get; } = field;

    public ReportComputeLayout? Computed { get; } = computed;

    /// <summary>The name that identifies it in the item: the field's (<see cref="FieldMetadata.Key"/>) or the computed column's.</summary>
    public string Key => Field?.Key ?? Computed!.Name;

    /// <summary>The .NET type of its values.</summary>
    public Type ValueType => Field?.ClrType ?? Computed!.ValueType;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Field?.Caption ?? Translations.Of(Item.ReportType.Assembly, Computed!.Name);

    public override string ToString() => Key;
}

/// <summary>A report placed on a page with <see cref="PageReportAttribute"/>.</summary>
public sealed record PageReportMetadata(ReportMetadata Report, ActionArea Area, bool Promoted, string Icon, string? CaptionKey, Type PageType)
{
    /// <summary>The button text: the declared one (translated) or the report's caption.</summary>
    public string Caption => CaptionKey is null ? Report.Caption : Translations.Of(PageType.Assembly, CaptionKey);
}
