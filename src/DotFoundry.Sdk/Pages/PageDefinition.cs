using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Page kind. List and card are full pages; <see cref="FactBox"/> and <see cref="ListPart"/> are parts: they do not open
/// on their own but are placed inside another page with <c>Part</c> (in the content) or <c>FactBox</c> (in the right side
/// pane). <see cref="Diagram"/> is a full page that draws a table's rows as the nodes of a diagram
/// (<see cref="DiagramPage{TNode}"/>).
/// </summary>
public enum PageKind { List, Card, FactBox, ListPart, Diagram, Api, Calendar, Kanban, Gantt,
    /// <summary>Step-by-step wizard (<see cref="WizardPage{TState}"/>).</summary>
    Wizard,
    /// <summary>Worksheet: lines entered directly, per batch (<see cref="WorksheetPage{TLine}"/>).</summary>
    Worksheet }

/// <summary>Where a part is placed inside its host page.</summary>
public enum PartArea
{
    /// <summary>In the content, below the card's groups (a document's lines).</summary>
    Content,
    /// <summary>In the collapsible right side pane.</summary>
    FactBox,
    /// <summary>In the collapsible left side pane (<c>page.Start(...)</c>).</summary>
    Start,
}

/// <summary>Base of all pages: a C# class that declares which fields of a table are shown and how.</summary>
public abstract class PageDefinition
{
    public abstract PageKind Kind { get; }
    public abstract Type EntityType { get; }

    /// <summary>Runs <c>Build</c> and returns the declaration; called by the metadata compiler, not by business code.</summary>
    public abstract PageLayout BuildLayout();
}

/// <summary>List page: columns on a Data Grid, with the card each row opens.</summary>
public abstract class ListPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.List;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(ListBuilder<TEntity> list);

    public override PageLayout BuildLayout()
    {
        var builder = new ListBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// List part: the same columns and card as a list, but shown inside another page, filtered by the fields that link it
/// to the host record (<c>Part&lt;T&gt;().Link(...)</c>). A new record created from it inherits the link values.
/// No usage category: it is not searchable with Ctrl+K.
/// </summary>
public abstract class ListPartPage<TEntity> : ListPage<TEntity> where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.ListPart;
}

/// <summary>
/// FactBox: read-only fields of a record, meant for the right side pane of a list or a card. On the same table as the
/// host page it shows the current record; on another table, the first record that matches the link.
/// </summary>
public abstract class FactBoxPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.FactBox;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(FactBoxBuilder<TEntity> factBox);

    public override PageLayout BuildLayout()
    {
        var builder = new FactBoxBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>Card page: groups of fields on a form, with CRUD.</summary>
public abstract class CardPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.Card;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(CardBuilder<TEntity> card);

    public override PageLayout BuildLayout()
    {
        var builder = new CardBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Page of a setup table (<see cref="SetupTable"/>): a card that always opens the single row (creating it if missing),
/// without "New" or "Delete", at its own address (<c>/crm-setup</c>). With <c>[Page(UsageCategory.Administration)]</c>
/// it appears in the search.
/// </summary>
public abstract class SetupPage<TEntity> : CardPage<TEntity> where TEntity : SetupTable
{
}

/// <summary>Immutable result of <c>Build</c>: what the UI engine renders.</summary>
public sealed record PageLayout(
    IReadOnlyList<PageFieldLayout> Columns,
    IReadOnlyList<PageGroupLayout> Groups,
    Type? CardPageType,
    PropertyInfo? OrderBy,
    bool OrderDescending,
    PagingMode Paging = PagingMode.Pages,
    int PageSize = ListBuilderDefaults.PageSize,
    IReadOnlyList<PagePartLayout>? Parts = null,
    IReadOnlyList<PageFieldLayout>? FilterFields = null,
    CardLayout Layout = CardLayout.Cards,
    DiagramLayout? Diagram = null)
{
    /// <summary>
    /// Parts placed on this page (content and panes), in tree order. Derived from <see cref="Content"/>,
    /// <see cref="Start"/> and <see cref="End"/> (<see cref="PageLayoutTree.Normalize"/>).
    /// </summary>
    public IReadOnlyList<PagePartLayout> Parts { get; init; } = Parts ?? [];

    /// <summary>The page content as a tree of named elements, in rendering order.</summary>
    public IReadOnlyList<PageElement> Content { get; init; } = [];

    /// <summary>The left side pane: parts.</summary>
    public IReadOnlyList<PageElement> Start { get; init; } = [];

    /// <summary>The right side pane (the FactBoxes): parts.</summary>
    public IReadOnlyList<PageElement> End { get; init; } = [];

    /// <summary>Fields of a list's filter pane that are not columns (columns can always be filtered).</summary>
    public IReadOnlyList<PageFieldLayout> FilterFields { get; init; } = FilterFields ?? [];

    /// <summary>Views of a list: named filters the user picks in the filter pane.</summary>
    public IReadOnlyList<ListViewLayout> Views { get; init; } = [];

    /// <summary>The card of another table that a row opens (<c>OpensCard</c>), or null.</summary>
    public Type? OpensCard { get; init; }

    /// <summary>The row field holding the key of <see cref="OpensCard"/>.</summary>
    public PropertyInfo? OpensCardKey { get; init; }

    /// <summary>The list a row opens filtered by its values (<c>DrillDown</c>), or null.</summary>
    public DrillDownLayout? DrillDown { get; init; }

    /// <summary>Fixed filters of a list (<c>SourceTableView</c>): always applied and hidden from the user.</summary>
    public IReadOnlyList<WidgetFilter> TableView { get; init; } = [];

    /// <summary>Declaration of a calendar page (<see cref="CalendarPage{TEntity}"/>).</summary>
    public CalendarLayout? Calendar { get; init; }

    /// <summary>Declaration of a kanban page (<see cref="KanbanPage{TEntity}"/>).</summary>
    public KanbanLayout? Kanban { get; init; }

    /// <summary>Declaration of a Gantt page (<see cref="GanttPage{TEntity}"/>).</summary>
    public GanttLayout? Gantt { get; init; }

    /// <summary>The common part of a calendar, kanban or Gantt, or null on any other page.</summary>
    public PlanningCommon? Planning => Calendar?.Common ?? Kanban?.Common ?? Gantt?.Common;

    /// <summary>
    /// Whether the row can be changed from this page; null means always. Evaluated on the saved row: on the card it makes
    /// it read-only with <see cref="ReadOnlyMessage"/>, in "Edit list" it locks its cells, and the server rejects the
    /// change on save.
    /// </summary>
    public Func<object, bool>? EditableWhen { get; init; }

    /// <summary>The notice shown at the top of the card when <see cref="EditableWhen"/> makes it read-only.</summary>
    public string? ReadOnlyMessage { get; init; }

    /// <summary>
    /// While any displayed row matches it, the page reloads itself every <see cref="RefreshInterval"/>
    /// (<c>RefreshWhile</c>): a package being validated, an environment being created. Null means never.
    /// </summary>
    public Func<object, bool>? RefreshWhen { get; init; }

    /// <summary>
    /// The fields the dialog of "New" asks for (<c>NewDialog</c>): empty means every field the user can fill in; null, that
    /// "New" opens the empty card.
    /// </summary>
    public IReadOnlyList<PropertyInfo>? NewDialog { get; init; }

    /// <summary>How often the page reloads while <see cref="RefreshWhen"/> holds.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    /// <summary>Whether the page shows the record's attachments FactBox (<c>Attachments()</c>).</summary>
    public bool Attachments { get; init; }

    /// <summary>Whether the page shows the record's change log FactBox (<c>ChangeLog()</c>).</summary>
    public bool ChangeLog { get; init; }

    /// <summary>Whether the list's totals bar shows how many rows match the filters (<c>ShowCount()</c>).</summary>
    public bool ShowCount { get; init; }

    /// <summary>The fields the search box searches (<c>SearchIn</c>); null means the visible columns.</summary>
    public IReadOnlyList<PropertyInfo>? SearchIn { get; init; }

    /// <summary>Whether the list has the search box in its action bar (<c>Searchable(false)</c> removes it).</summary>
    public bool Searchable { get; init; } = true;

    /// <summary>The "Preview" FactBox of a list (<c>Preview()</c>); null if it has none.</summary>
    public PreviewLayout? Preview { get; init; }

    /// <summary>On an API page (<see cref="ApiPage{TEntity}"/>), its fields and parts; null otherwise.</summary>
    public ApiLayout? Api { get; init; }

    /// <summary>On a wizard (<see cref="WizardPage{TState}"/>), its steps; null otherwise.</summary>
    public WizardLayout? Wizard { get; init; }

    /// <summary>On a worksheet (<see cref="WorksheetPage{TLine}"/>), the batch and worksheet settings; null otherwise.</summary>
    public WorksheetLayout? Worksheet { get; init; }
}

/// <summary>A list's file viewer: the file of a <c>[Media]</c> field of the row or, without a field, its first attachment.</summary>
public sealed record PreviewLayout(System.Reflection.PropertyInfo? Field);

/// <summary>
/// A view of a list: a name and its filters in filter syntax. Picking it opens the list with those filters in the
/// address (<c>/tickets?State=Open|Pending</c>), so it can be shared and the back button works.
/// </summary>
public sealed record ListViewLayout(string Caption, IReadOnlyList<WidgetFilter> Filters);

/// <summary>The filters of a list view.</summary>
public sealed class ViewBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<WidgetFilter> _filters = [];

    internal ViewBuilder() { }

    /// <summary>Filter in filter syntax on a field of the table or of its extensions.</summary>
    public ViewBuilder<TEntity> Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter)
    {
        _filters.Add(new WidgetFilter(ExpressionHelper.Property(field), FilterOperator.Matches, filter));
        return this;
    }

    /// <summary>Filter on a field of a table extension, from a page extension.</summary>
    public ViewBuilder<TEntity> Where<TSource>(Expression<Func<TSource, object?>> field, string filter) where TSource : TableEntity
    {
        _filters.Add(new WidgetFilter(ExpressionHelper.Property(field), FilterOperator.Matches, filter));
        return this;
    }

    internal ListViewLayout ToLayout(string caption) => new(caption, [.. _filters]);
}

/// <summary>A part inside its host: which page, in which area and through which fields it links to the host record.</summary>
public sealed record PagePartLayout(Type PartPageType, PartArea Area, IReadOnlyList<PartLink> Links, string? Caption)
{
    /// <summary>Whether the part is shown for the host record; null means always.</summary>
    public Func<object, bool>? VisibleWhen { get; init; }

    /// <summary>
    /// The condition by method name (<c>.Visible("Method")</c>): the class that declares it (the page or the page
    /// extension) and the method. The compiler checks that it exists (<c>DF0203</c>).
    /// </summary>
    public PageConditionRef? VisibleMethod { get; init; }

    /// <summary>The name given by the developer (<c>.Name("…")</c>); null means the part's class name.</summary>
    public string? Name { get; init; }

    /// <summary>Its name in the page tree: <see cref="Name"/> or the class name.</summary>
    public string ElementName => Name ?? PartPageType.Name;

    /// <summary>
    /// The part of the same page whose selected row this one follows (<c>.FromPart(...)</c>); null means the page's
    /// record. With it, the host side of each <see cref="Links"/> entry is a field of that part's table.
    /// </summary>
    public string? FromPart { get; init; }
}

/// <summary>
/// A field of the part that must equal a field of the host record: it filters the part and fills the new records
/// created from it.
/// </summary>
public sealed record PartLink(PropertyInfo PartProperty, PropertyInfo HostProperty);

public static class ListBuilderDefaults
{
    /// <summary>Initial page size with <see cref="PagingMode.Pages"/>.</summary>
    public const int PageSize = 50;

    /// <summary>Page sizes the user can pick with <see cref="PagingMode.Pages"/>.</summary>
    public static readonly int[] PageSizes = [10, 20, 50, 100];

    /// <summary>Rows per batch with <see cref="PagingMode.InfiniteScroll"/>.</summary>
    public const int InfiniteScrollBatch = 50;
}

/// <summary>
/// A group of fields on a card. <paramref name="Columns"/> is the group's number of columns on wide screens (1 or 2);
/// <paramref name="Collapsed"/> collapses it when the card opens if the layout is <see cref="CardLayout.FastTabs"/>.
/// </summary>
public sealed record PageGroupLayout(string Caption, IReadOnlyList<PageFieldLayout> Fields, string? Description = null, int Columns = 2, bool Collapsed = false)
{
    /// <summary>Whether the group is shown for the row; null means always.</summary>
    public Func<object, bool>? VisibleWhen { get; init; }

    /// <summary>
    /// The condition by method name (<c>.Visible("Method")</c>): the class that declares it (the page or the page
    /// extension) and the method. The compiler checks that it exists (<c>DF0203</c>).
    /// </summary>
    public PageConditionRef? VisibleMethod { get; init; }
}

/// <summary>A method of a page or page extension class named in the layout (a condition or an AssistEdit).</summary>
public sealed record PageConditionRef(Type Owner, string Method);

/// <summary>Range of a numeric field for bounded controls (Stepper, Slider, Rating, Progress).</summary>
public sealed record FieldRange(double Min, double Max, double Step = 1);

/// <summary>A field or column on screen: the entity property and how it is shown.</summary>
public sealed record PageFieldLayout(
    PropertyInfo Property,
    string? Caption,
    FieldControl Control,
    string? Format,
    int? Width,
    bool ReadOnly,
    string? Help = null,
    string? Placeholder = null,
    FieldRange? Range = null,
    string? Mask = null,
    Importance Importance = Importance.Standard,
    bool FullWidth = false,
    FieldStyle? Style = null,
    Func<object, FieldStyle>? StyleSelector = null)
{
    /// <summary>The field's tooltip on this page (a translation key), instead of the table's <c>[ToolTip]</c>; null keeps that one.</summary>
    public string? ToolTip { get; init; }

    /// <summary>Whether the field is shown for the row; null means always.</summary>
    public Func<object, bool>? VisibleWhen { get; init; }

    /// <summary>Whether the field can be edited on the row; null means as the field allows. The server checks it too.</summary>
    public Func<object, bool>? EditableWhen { get; init; }

    /// <summary>
    /// The condition by method name (<c>.Visible("Method")</c>): the class that declares it (the page or the page
    /// extension) and the method. The compiler checks that it exists (<c>DF0203</c>).
    /// </summary>
    public PageConditionRef? VisibleMethod { get; init; }

    /// <summary>The <c>.Editable("Method")</c> condition, so the compiler can check it.</summary>
    public PageConditionRef? EditableMethod { get; init; }

    /// <summary>The method that fills the field from the "…" button next to it (<c>.AssistEdit("Method")</c>), or null.</summary>
    public PageConditionRef? AssistEdit { get; init; }

    /// <summary>Whether it is a page variable (<see cref="PageVariableAttribute"/>) rather than a table field.</summary>
    public bool IsVariable => Property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true;

    /// <summary>
    /// Column total in the list's totals bar (<c>Total()</c>), computed in SQL over the rows that match the filters; null
    /// means no total.
    /// </summary>
    public TotalKind? Total { get; init; }

    /// <summary>Hidden initially (<c>Hidden()</c>): the user can show it when personalizing the page.</summary>
    public bool Hidden { get; init; }

    /// <summary>Cannot be hidden when personalizing (<c>Locked()</c>); the key and mandatory fields always are.</summary>
    public bool Locked { get; init; }

    /// <summary>
    /// A list column hidden by a page extension (<c>Modify(name, m =&gt; m.Visible(false))</c>): it stays an anchor while
    /// extensions are merged and is then removed from the page.
    /// </summary>
    public bool HiddenByExtension { get; init; }

    /// <summary>The name given by the developer (<c>.Name("…")</c>); null means the property name.</summary>
    public string? Name { get; init; }

    /// <summary>Its name as an anchor for extensions: <see cref="Name"/> or the property name.</summary>
    public string ElementName => Name ?? Property.Name;
}

/// <summary>How a column is summarized in a list's totals bar (<see cref="FieldBuilder.Total"/>).</summary>
public enum TotalKind
{
    /// <summary>The sum of the values (the usual one: amounts, quantities).</summary>
    Sum,
    /// <summary>The average of the values.</summary>
    Average,
    /// <summary>The smallest value.</summary>
    Min,
    /// <summary>The largest value.</summary>
    Max,
}

internal static class ExpressionHelper
{
    public static PropertyInfo Property<TEntity, TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is MemberExpression { Member: PropertyInfo property } && property.DeclaringType is not null
            && property.DeclaringType.IsAssignableFrom(typeof(TEntity)))
            return property;
        throw new ArgumentException($"'{selector}' must select a property of {typeof(TEntity).Name}.", nameof(selector));
    }

    /// <summary>The page property in <c>() =&gt; Variable</c> (a page variable, <see cref="PageVariableAttribute"/>).</summary>
    public static PropertyInfo Variable<TValue>(Expression<Func<TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is MemberExpression { Member: PropertyInfo property } && property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true)
            return property;
        throw new ArgumentException($"'{selector}' must select a property of the page (a [PageVariable]).", nameof(selector));
    }
}

/// <summary>A drill-down: the target list and the (target, row) field pairs that filter it.</summary>
public sealed record DrillDownLayout(Type Page, IReadOnlyList<DrillDownLink> Links);

/// <summary>A drill-down pair: the field of the target list and the field of the clicked row.</summary>
public sealed record DrillDownLink(PropertyInfo Target, PropertyInfo Row);
