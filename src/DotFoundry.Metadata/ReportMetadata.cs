using System.Linq.Expressions;
using DotFoundry.Globalization;
using DotFoundry.Pages;
using DotFoundry.Reports;

namespace DotFoundry.Metadata;

/// <summary>
/// Un informe instalado (13/11/2026), ya validado contra las tablas del modelo: su dataset como árbol de niveles y sus
/// diseños PDF y Excel tal como los declaró.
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

    /// <summary>La identidad del informe (<see cref="ReportAttribute.Name"/>), también su dirección.</summary>
    public string Name { get; }

    /// <summary>El caption del código, en inglés.</summary>
    public string SourceCaption { get; }

    /// <summary>El caption en el idioma del usuario.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);

    public UsageCategory Category { get; }

    public bool Searchable => Category != UsageCategory.None;

    public ExtensionMetadata Extension { get; }

    /// <summary>La tabla virtual de las opciones, o null si el informe no pide opciones.</summary>
    public TableMetadata? Options { get; }

    /// <summary>Los niveles de primer orden del dataset.</summary>
    public IReadOnlyList<ReportItemMetadata> Items { get; }

    /// <summary>Todos los niveles, de arriba abajo y en orden de declaración.</summary>
    public IEnumerable<ReportItemMetadata> AllItems => Items.SelectMany(i => i.SelfAndDescendants);

    public PdfDocumentLayout Pdf { get; }

    public ExcelWorkbookLayout Excel { get; }

    /// <summary>Siempre en segundo plano (<see cref="ReportAttribute.Background"/>).</summary>
    public bool Background { get; }

    /// <summary>El nivel de la tabla, o null si no está en el dataset.</summary>
    public ReportItemMetadata? FindItem(Type entityType) => AllItems.FirstOrDefault(i => i.Table.ClrType == entityType);

    /// <summary>Si hay algo que el usuario rellene o filtre en la petición.</summary>
    public bool HasRequest => Options is not null || AllItems.Any(i => i.RequestFilters.Count > 0);

    public override string ToString() => Name;
}

/// <summary>Un nivel del dataset: su tabla, cómo se enlaza con el padre, sus filtros, su orden y sus columnas.</summary>
public sealed class ReportItemMetadata
{
    internal ReportItemMetadata(TableMetadata table, string? captionKey, Type reportType, int depth) { Table = table; CaptionKey = captionKey; ReportType = reportType; Depth = depth; }

    public TableMetadata Table { get; }

    /// <summary>El caption declarado con <c>Caption(...)</c> (la clave de traducción), o null.</summary>
    public string? CaptionKey { get; }

    /// <summary>La clase del informe (sus traducciones).</summary>
    public Type ReportType { get; }

    /// <summary>El caption del nivel: el declarado (traducido) o el de su tabla.</summary>
    public string Caption => CaptionKey is null ? Table.Caption : Translations.Of(ReportType.Assembly, CaptionKey);

    /// <summary>0 en los de primer orden.</summary>
    public int Depth { get; }

    public ReportItemMetadata? Parent { get; internal set; }

    /// <summary>Las igualdades del enlace con el padre: (campo del nivel, campo del padre).</summary>
    public IReadOnlyList<(FieldMetadata Field, FieldMetadata ParentField)> Link { get; internal set; } = [];

    /// <summary>Los filtros fijos en LINQ: sobre la fila, o sobre las opciones y la fila.</summary>
    public IReadOnlyList<LambdaExpression> Where { get; internal set; } = [];

    /// <summary>Los campos que el usuario puede filtrar en la petición.</summary>
    public IReadOnlyList<FieldMetadata> RequestFilters { get; internal set; } = [];

    /// <summary>El orden de las filas (siempre termina en la clave primaria, para que sea estable).</summary>
    public IReadOnlyList<(FieldMetadata Field, bool Descending)> OrderBy { get; internal set; } = [];

    public int? Take { get; internal set; }

    /// <summary>Las columnas del nivel: las declaradas con <c>Columns</c> (o las de la tabla) y después las calculadas.</summary>
    public IReadOnlyList<ReportColumnMetadata> Columns { get; internal set; } = [];

    /// <summary>Las columnas calculadas en C#.</summary>
    public IReadOnlyList<ReportComputeLayout> Computed { get; internal set; } = [];

    public IReadOnlyList<ReportItemMetadata> Children { get; internal set; } = [];

    /// <summary>Una fila del padre sale solo si tiene filas en este nivel.</summary>
    public bool RequiredByParent { get; internal set; }

    public IEnumerable<ReportItemMetadata> SelfAndDescendants => Children.SelectMany(c => c.SelfAndDescendants).Prepend(this);

    /// <summary>Este nivel y sus padres, del más cercano al de primer orden.</summary>
    public IEnumerable<ReportItemMetadata> SelfAndAncestors
    {
        get
        {
            for (var item = this; item is not null; item = item.Parent)
                yield return item;
        }
    }

    /// <summary>La columna de un campo de la tabla o de una calculada (por nombre), o null.</summary>
    public ReportColumnMetadata? FindColumn(ReportColumnRef column)
    {
        if (column.Computed is { } name)
            return Computed.FirstOrDefault(c => c.Name == name) is { } computed ? new ReportColumnMetadata(this, null, computed) : null;
        return column.Property is not null && Table.FindField(column.Property) is { } field ? new ReportColumnMetadata(this, field, null) : null;
    }

    public override string ToString() => Table.ClrType.Name;
}

/// <summary>Una columna de un nivel: un campo de su tabla o una columna calculada.</summary>
public sealed class ReportColumnMetadata(ReportItemMetadata item, FieldMetadata? field, ReportComputeLayout? computed)
{
    public ReportItemMetadata Item { get; } = item;

    public FieldMetadata? Field { get; } = field;

    public ReportComputeLayout? Computed { get; } = computed;

    /// <summary>El nombre que la identifica en el nivel: el del campo (<see cref="FieldMetadata.Key"/>) o el de la calculada.</summary>
    public string Key => Field?.Key ?? Computed!.Name;

    /// <summary>El tipo .NET de sus valores.</summary>
    public Type ValueType => Field?.ClrType ?? Computed!.ValueType;

    /// <summary>El caption en el idioma del usuario.</summary>
    public string Caption => Field?.Caption ?? Translations.Of(Item.ReportType.Assembly, Computed!.Name);

    public override string ToString() => Key;
}

/// <summary>Un informe colocado en una página con <see cref="PageReportAttribute"/>.</summary>
public sealed record PageReportMetadata(ReportMetadata Report, ActionArea Area, bool Promoted, string Icon, string? CaptionKey, Type PageType)
{
    /// <summary>El texto del botón: el declarado (traducido) o el caption del informe.</summary>
    public string Caption => CaptionKey is null ? Report.Caption : Translations.Of(PageType.Assembly, CaptionKey);
}
