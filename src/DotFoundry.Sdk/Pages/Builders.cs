using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>Declares a column or a field; each method returns the same object for chaining.</summary>
public sealed class FieldBuilder
{
    internal FieldBuilder(PropertyInfo property) => Property = property;

    internal PropertyInfo Property { get; }
    internal string? CaptionKey { get; private set; }
    internal FieldControl ControlKind { get; private set; }
    internal string? FormatString { get; private set; }
    internal int? WidthPx { get; private set; }
    internal bool IsReadOnly { get; private set; }
    internal string? HelpText { get; private set; }
    internal string? ToolTipText { get; private set; }
    internal string? PlaceholderText { get; private set; }
    internal FieldRange? RangeValue { get; private set; }
    internal string? MaskPattern { get; private set; }
    internal Importance ImportanceValue { get; private set; } = Pages.Importance.Standard;
    internal bool IsFullWidth { get; private set; }
    internal FieldStyle? FixedStyle { get; private set; }
    internal Func<object, FieldStyle>? StyleSelector { get; private set; }
    internal Func<object, bool>? VisibleWhen { get; private set; }
    internal Func<object, bool>? EditableWhen { get; private set; }
    internal PageConditionRef? VisibleMethod { get; private set; }
    internal PageConditionRef? EditableMethod { get; private set; }
    internal PageConditionRef? AssistEditMethod { get; private set; }
    internal TotalKind? TotalValue { get; private set; }
    internal bool HiddenValue { get; private set; }
    internal bool LockedValue { get; private set; }
    internal string? NameValue { get; private set; }

    /// <summary>
    /// Another name for the field (by default, its property's): the anchor a page extension uses to place things next to
    /// it (<c>AddAfter</c>/<c>AddBefore</c>) or to change it (<c>Modify</c>).
    /// </summary>
    public FieldBuilder Name(string name) { NameValue = name; return this; }

    /// <summary>Caption different from the table field's (a translation key).</summary>
    public FieldBuilder Caption(string key) { CaptionKey = key; return this; }

    /// <summary>Blazor Blueprint control used to render it, instead of the one implied by the .NET type.</summary>
    public FieldBuilder Control(FieldControl control) { ControlKind = control; return this; }

    /// <summary>.NET format for displaying the value, for example <c>N2</c>.</summary>
    public FieldBuilder Format(string format) { FormatString = format; return this; }

    /// <summary>Column width in pixels (lists only).</summary>
    public FieldBuilder Width(int pixels) { WidthPx = pixels; return this; }

    public FieldBuilder ReadOnly(bool readOnly = true) { IsReadOnly = readOnly; return this; }

    /// <summary>Help text shown under the control on the card.</summary>
    public FieldBuilder Help(string text) { HelpText = text; return this; }

    /// <summary>
    /// The tooltip of the field's caption (card) or column header (list) on this page, instead of the table field's
    /// <c>[ToolTip]</c>. A translation key, like any text.
    /// </summary>
    public FieldBuilder ToolTip(string text) { ToolTipText = text; return this; }

    /// <summary>Text shown in the control while the field is empty.</summary>
    public FieldBuilder Placeholder(string text) { PlaceholderText = text; return this; }

    /// <summary>
    /// Bounds of a numeric field. Used by <see cref="FieldControl.Stepper"/>, <see cref="FieldControl.Slider"/>,
    /// <see cref="FieldControl.Rating"/> (maximum stars) and <see cref="FieldControl.Progress"/> (bar maximum).
    /// </summary>
    public FieldBuilder Range(double min, double max, double step = 1) { RangeValue = new FieldRange(min, max, step); return this; }

    /// <summary>Mask for <see cref="FieldControl.Masked"/>: <c>9</c> digit, <c>A</c> letter, <c>*</c> any; everything else is literal.</summary>
    public FieldBuilder Mask(string mask) { MaskPattern = mask; return this; }

    /// <summary>Importance of the field on the card.</summary>
    public FieldBuilder Importance(Pages.Importance importance) { ImportanceValue = importance; return this; }

    /// <summary>The field takes the full width of the group (long text editors do this on their own).</summary>
    public FieldBuilder FullWidth(bool fullWidth = true) { IsFullWidth = fullWidth; return this; }

    /// <summary>Fixed style used to render the value as a <see cref="FieldControl.Badge"/>.</summary>
    public FieldBuilder Style(FieldStyle style) { FixedStyle = style; StyleSelector = null; return this; }

    /// <summary>Style computed from the record; the value is rendered as a <see cref="FieldControl.Badge"/>.</summary>
    public FieldBuilder Style<TEntity>(Func<TEntity, FieldStyle> selector) where TEntity : TableEntity
    {
        FixedStyle = null;
        StyleSelector = entity => selector((TEntity)entity);
        return this;
    }

    /// <summary>
    /// The field is shown only on rows that meet the condition:
    /// <c>.Visible((Opportunity o) =&gt; o.Stage == OpportunityStage.Lost)</c>. On the card it is re-evaluated after each field is saved.
    /// </summary>
    public FieldBuilder Visible<TEntity>(Func<TEntity, bool> condition) where TEntity : TableEntity
    {
        VisibleWhen = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// The field is editable only on rows that meet the condition: <c>.Editable((Invoice i) =&gt;
    /// i.Status == InvoiceStatus.Draft)</c>. Evaluated on the stored row, and also on the server when saving.
    /// </summary>
    public FieldBuilder Editable<TEntity>(Func<TEntity, bool> condition) where TEntity : TableEntity
    {
        EditableWhen = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// The field is shown depending on a page method: <c>.Visible(nameof(ShowDetails))</c> with <c>bool ShowDetails()</c>
    /// (looks at the page state, <see cref="PageStateAttribute"/>) or <c>bool ShowDetails(T row)</c>.
    /// </summary>
    public FieldBuilder Visible(string method)
    {
        VisibleWhen = PageConditions.For(method, nameof(Visible));
        VisibleMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    /// <summary>
    /// The field is editable depending on a page method: <c>.Editable(nameof(CanEditPrices))</c> with <c>bool M()</c> or
    /// <c>bool M(T row)</c>. Like the lambda condition, it is evaluated on the stored row and also on the server.
    /// </summary>
    public FieldBuilder Editable(string method)
    {
        EditableWhen = PageConditions.For(method, nameof(Editable));
        EditableMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    /// <summary>
    /// A "…" button next to the field that calls a page method: <c>.AssistEdit(nameof(PickContact))</c> with
    /// <c>void PickContact(T row, PageContext context)</c> or <c>Task PickContact(...)</c>. The method fills in the row
    /// (for example, after asking with <see cref="PageContext.StrMenuAsync(IReadOnlyList{string}, int, string?)"/>); what
    /// it leaves on the row stays pending as if the user had typed it, and what it writes to the database is committed.
    /// Not allowed on a read-only field, a variable or a computed field (<c>DF0201</c>).
    /// </summary>
    public FieldBuilder AssistEdit(string method)
    {
        AssistEditMethod = new PageConditionRef(PageConditions.Building ?? throw new InvalidOperationException("AssistEdit can only be used inside the Build of a page or a page extension."), method);
        return this;
    }

    /// <summary>
    /// Column total in the bar under the list (like the line totals of a document): the sum, unless another
    /// <see cref="TotalKind"/> is requested. Computed in SQL over all rows matching the filters, not only the loaded ones;
    /// with marked rows, the selection's total is added. Only on numeric list columns (<c>DF0320</c>).
    /// </summary>
    public FieldBuilder Total(TotalKind kind = TotalKind.Sum) { TotalValue = kind; return this; }

    /// <summary>
    /// Available but hidden initially: the user shows it when personalizing the page.
    /// Not allowed on the key or a required field (DF0321).
    /// </summary>
    public FieldBuilder Hidden() { HiddenValue = true; return this; }

    /// <summary>The user cannot hide it when personalizing the page (the key and required fields already cannot be hidden).</summary>
    public FieldBuilder Locked() { LockedValue = true; return this; }

    internal PageFieldLayout ToLayout() => new(Property, CaptionKey, ControlKind, FormatString, WidthPx, IsReadOnly || IsVariable,
        HelpText, PlaceholderText, RangeValue, MaskPattern, ImportanceValue, IsFullWidth, FixedStyle, StyleSelector)
        { VisibleWhen = VisibleWhen, EditableWhen = EditableWhen, VisibleMethod = VisibleMethod, EditableMethod = EditableMethod, AssistEdit = AssistEditMethod, Total = TotalValue, Hidden = HiddenValue, Locked = LockedValue, Name = NameValue, ToolTip = ToolTipText };

    private bool IsVariable => Property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true;
}

internal static class PageFieldLayoutExtensions
{
    public static PageFieldLayout ToReadOnly(this PageFieldLayout layout) => layout with { ReadOnly = true };
}

/// <summary>
/// The builder of a list: a <see cref="PageBuilder{TEntity}"/> with the main table (its columns, paging, views and
/// filters) already set up. The table comes first in the content unless placed with <c>Content(c =&gt; c.Repeater())</c>;
/// what is added to the content (groups, subpages, rows, tabs) follows the selected row.
/// </summary>
public class ListBuilder<TEntity> : PageBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _columns = [];
    private readonly List<FieldBuilder> _filterFields = [];
    private readonly List<ListViewLayout> _views = [];
    private Type? _cardPage;
    private PropertyInfo? _orderBy;
    private bool _descending;
    private PagingMode _paging = PagingMode.Pages;
    private int _pageSize = ListBuilderDefaults.PageSize;
    private Func<object, bool>? _editable;
    private bool _attachments;
    private bool _changeLog;
    private bool _showCount;
    private Func<object, bool>? _refresh;
    private readonly List<WidgetFilter> _tableView = [];

    internal ListBuilder() { }

    /// <summary>
    /// The list re-reads itself every two seconds while any shown row meets the condition, to follow a background process:
    /// <c>list.RefreshWhile(p =&gt; p.Status is PackageStatus.Validating)</c>.
    /// </summary>
    public ListBuilder<TEntity> RefreshWhile(Func<TEntity, bool> condition)
    {
        _refresh = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// The rows the list always shows: filters in filter syntax that the user neither sees nor removes,
    /// <c>list.SourceTableView(v =&gt; v.Where(s =&gt; s.Online, "Yes"))</c>. They are added to the user's own filters and
    /// the views' filters.
    /// </summary>
    public ListBuilder<TEntity> SourceTableView(Action<ViewBuilder<TEntity>> filters)
    {
        var view = new ViewBuilder<TEntity>();
        filters(view);
        _tableView.AddRange(view.ToLayout(string.Empty).Filters);
        return this;
    }

    /// <summary>
    /// Column with a page variable (<see cref="PageVariableAttribute"/>) computed per row in
    /// <see cref="IAfterGetRecord{TEntity}"/>: <c>list.Variable(() =&gt; DaysToClose)</c>. Read-only; not sortable or filterable.
    /// </summary>
    public FieldBuilder Variable<TValue>(Expression<Func<TValue>> variable)
    {
        var column = new FieldBuilder(ExpressionHelper.Variable(variable));
        _columns.Add(column);
        return column;
    }

    /// <summary>Which rows can be changed in "Edit list" (the page's <c>Editable</c>); the server checks it when saving.</summary>
    public ListBuilder<TEntity> Editable(Func<TEntity, bool> condition)
    {
        _editable = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// List paging. There is always paging: with <see cref="PagingMode.Pages"/> the initial size is 10, 20, 50 or 100 and
    /// the user can change it; with <see cref="PagingMode.InfiniteScroll"/> the batch is always 50 and the grid is
    /// virtualized.
    /// </summary>
    public ListBuilder<TEntity> Paging(PagingMode mode, int pageSize = ListBuilderDefaults.PageSize)
    {
        if (mode == PagingMode.Pages && !ListBuilderDefaults.PageSizes.Contains(pageSize))
            throw new ArgumentOutOfRangeException(nameof(pageSize), $"The page size must be one of {string.Join(", ", ListBuilderDefaults.PageSizes)}.");
        _paging = mode;
        _pageSize = mode == PagingMode.Pages ? pageSize : ListBuilderDefaults.InfiniteScrollBatch;
        return this;
    }

    public FieldBuilder Column<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var column = new FieldBuilder(ExpressionHelper.Property(selector));
        _columns.Add(column);
        return column;
    }

    /// <summary>
    /// Card opened from a row's link (the value in its key column, or in the first visible column when the key is not
    /// shown) and when creating a record. Clicking elsewhere in the row only selects it.
    /// </summary>
    public ListBuilder<TEntity> CardPage<TPage>() where TPage : CardPage<TEntity>
    {
        _cardPage = typeof(TPage);
        return this;
    }

    /// <summary>
    /// Card of another table opened from a row's link (in the <paramref name="key"/> column, or in the first visible
    /// column when that one is not shown): the step inbox opens the document. <paramref name="key"/> is the
    /// field of this table holding the card's key (its single-field primary key or its <c>SystemId</c>). The list does not
    /// offer "New": the new record would belong to the other table. Cannot be combined with <see cref="CardPage{TPage}"/> (<c>DF0111</c>).
    /// </summary>
    public ListBuilder<TEntity> OpensCard<TPage>(Expression<Func<TEntity, object?>> key) where TPage : PageDefinition
    {
        _opensCard = typeof(TPage);
        _opensCardKey = ExpressionHelper.Property(key);
        return this;
    }

    private Type? _opensCard;

    /// <summary>
    /// Drill-down: the link in a row's first visible column opens the <typeparamref name="TPage"/> list filtered by the
    /// row's values, with the pairs
    /// from <see cref="DrillDownBuilder{TTarget, TEntity}.Link{TValue}"/>. Meant for query lists
    /// (<c>ListPage&lt;MyQueryRow&gt;</c>): from a customer's sales to their invoices. Cannot be combined with a card (<c>DF0278</c>).
    /// </summary>
    public DrillDownBuilder<TTarget, TEntity> DrillDown<TPage, TTarget>() where TPage : ListPage<TTarget> where TTarget : TableEntity
    {
        var builder = new DrillDownBuilder<TTarget, TEntity>(typeof(TPage));
        _drillDown = builder;
        return builder;
    }

    private IDrillDownBuilder? _drillDown;
    private System.Reflection.PropertyInfo? _opensCardKey;

    public ListBuilder<TEntity> OrderBy<TValue>(Expression<Func<TEntity, TValue>> selector, bool descending = false)
    {
        _orderBy = ExpressionHelper.Property(selector);
        _descending = descending;
        return this;
    }

    /// <summary>
    /// A field shown in the list's filter pane without being a column. Every column can be filtered from the pane without
    /// being declared here.
    /// </summary>
    public FieldBuilder FilterField<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _filterFields.Add(field);
        return field;
    }

    /// <summary>
    /// Adds a subpage (<see cref="FactBoxPage{TEntity}"/> or <see cref="ListPartPage{TEntity}"/>) to the right side panel.
    /// On a list it follows the selected row; link it with <see cref="PartBuilder{THost}.Link{TPart}"/>.
    /// </summary>
    public PartBuilder<TEntity> FactBox<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        End(e => part = e.Part<TPart>());
        return part!;
    }

    /// <summary>
    /// Subpage in the content, below the table: a <see cref="ListPartPage{TEntity}"/> or a <see cref="FactBoxPage{TEntity}"/>
    /// linked to the selected row; without a row, it asks the user to select one.
    /// </summary>
    public PartBuilder<TEntity> Part<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        Content(c => part = c.Part<TPart>());
        return part!;
    }

    /// <summary>
    /// A list view: a name and filters in filter syntax, which the user picks in the filter pane:
    /// <c>list.View("Overdue", v =&gt; v.Where(t =&gt; t.DueDate, "&lt;t").Where(t =&gt; t.State, "&lt;&gt;Closed"))</c>.
    /// </summary>
    public ListBuilder<TEntity> View(string caption, Action<ViewBuilder<TEntity>> filters)
    {
        var view = new ViewBuilder<TEntity>();
        filters(view);
        _views.Add(view.ToLayout(caption));
        return this;
    }

    /// <summary>
    /// "Attachments" FactBox with the record's attachments: upload, download and delete files. Reading them requires read
    /// access to the table; attaching or deleting, modify access. Deleting the record deletes them.
    /// </summary>
    public ListBuilder<TEntity> Attachments() { _attachments = true; return this; }

    /// <summary>
    /// "Change log" FactBox with the record's latest changes: who changed which field, when, and from which value to which,
    /// with a link to <i>Change Log Entries</i> filtered by the record. Only rendered for users who can read the change log
    /// (<c>CHANGELOG-VIEW</c> permission set). On a virtual table or a table extension it is error <c>DF0280</c>.
    /// </summary>
    public ListBuilder<TEntity> ChangeLog() { _changeLog = true; return this; }

    /// <summary>
    /// The totals bar under the list also shows how many rows match the filters (in a subpage, which has no header with
    /// the count). Column totals are requested with <see cref="FieldBuilder.Total"/>.
    /// </summary>
    public ListBuilder<TEntity> ShowCount() { _showCount = true; return this; }

    /// <summary>
    /// The fields the toolbar search looks in, instead of the visible columns. They need not be columns. Only stored text,
    /// number, date, boolean or enum fields (<c>DF0140</c> otherwise).
    /// </summary>
    public ListBuilder<TEntity> SearchIn(params Expression<Func<TEntity, object?>>[] fields)
    {
        _searchIn = [.. fields.Select(f => ExpressionHelper.Property(f))];
        return this;
    }

    /// <summary>Removes the search box from the toolbar (a small setup list, for example). It is shown by default.</summary>
    public ListBuilder<TEntity> Searchable(bool searchable = true) { _searchable = searchable; return this; }

    private System.Reflection.PropertyInfo[]? _searchIn;
    private bool _searchable = true;

    /// <summary>
    /// "Preview" FactBox that follows the selected row: the viewer of a <c>[Media]</c> field's file (a PDF or an image;
    /// anything else offers a download). The field must be <c>[Media]</c> (DF0322).
    /// </summary>
    public ListBuilder<TEntity> Preview<TValue>(Expression<Func<TEntity, TValue>> mediaField)
    {
        _preview = new PreviewLayout(ExpressionHelper.Property(mediaField));
        return this;
    }

    /// <summary>"Preview" FactBox with the first attachment of the selected row (<see cref="Attachments"/>).</summary>
    public ListBuilder<TEntity> Preview()
    {
        _preview = new PreviewLayout(null);
        return this;
    }

    private PreviewLayout? _preview;

    internal virtual PageLayout ToLayout()
    {
        // The main table goes first unless it was placed elsewhere.
        var content = ContentElements.ToElements();
        if (!PageLayoutTree.Flatten(content).OfType<RepeaterElement>().Any())
            content = [new RepeaterElement(PageZones.Repeater), .. content];
        return WithElements(Layout(), content);
    }

    private PageLayout Layout() => new(_columns.Select(c => c.ToLayout()).ToList(), [], _cardPage, _orderBy, _descending, _paging, _pageSize,
        [], _filterFields.Select(f => f.ToLayout()).ToList()) { Views = [.. _views], EditableWhen = _editable, Attachments = _attachments, ChangeLog = _changeLog, ShowCount = _showCount, SearchIn = _searchIn, Searchable = _searchable, Preview = _preview, TableView = [.. _tableView], RefreshWhen = _refresh, OpensCard = _opensCard, OpensCardKey = _opensCardKey, DrillDown = _drillDown?.ToLayout() };
}

/// <summary>
/// The builder of a card: a <see cref="PageBuilder{TEntity}"/> with the groups and card layout already set up. Groups,
/// subpages, rows and tabs render in the order they are declared; consecutive groups use the <see cref="Layout"/>.
/// </summary>
public sealed class CardBuilder<TEntity> : PageBuilder<TEntity> where TEntity : TableEntity
{
    private CardLayout _layout = CardLayout.Cards;
    private Func<object, bool>? _editable;
    private string? _readOnlyMessage;
    private bool _attachments;
    private bool _changeLog;
    private Func<object, bool>? _refresh;
    private IReadOnlyList<PropertyInfo>? _newDialog;

    internal CardBuilder() { }

    /// <summary>
    /// "New" asks for the first values in a dialog instead of opening an empty card: the record is created when the user
    /// presses <i>Create</i>, and then its card opens. Nothing is created if the dialog is cancelled. The dialog shows
    /// <paramref name="fields"/> (with their caption, help, editor and <c>Visible</c> condition on the card), or every field
    /// of the card the user can fill in if none is given, always adding the card's key and <c>[NotBlank]</c> fields. A field
    /// that is not on the card is error <c>DF0650</c>.
    /// <code>card.NewDialog(c =&gt; c.Code, c =&gt; c.Name);</code>
    /// </summary>
    public CardBuilder<TEntity> NewDialog(params Expression<Func<TEntity, object?>>[] fields)
    {
        _newDialog = [.. fields.Select(f => ExpressionHelper.Property(f))];
        return this;
    }

    /// <summary>
    /// The card re-reads itself every two seconds while its row meets the condition and there are no unsaved changes:
    /// <c>card.RefreshWhile(e =&gt; e.State is EnvironmentState.Creating)</c>.
    /// </summary>
    public CardBuilder<TEntity> RefreshWhile(Func<TEntity, bool> condition)
    {
        _refresh = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// The card is editable only if the row meets the condition; otherwise every field is read-only and
    /// <paramref name="message"/> is shown at the top. The server rejects the change on save.
    /// </summary>
    public CardBuilder<TEntity> Editable(Func<TEntity, bool> condition, string? message = null)
    {
        _editable = entity => condition((TEntity)entity);
        _readOnlyMessage = message;
        return this;
    }

    /// <summary>How groups are laid out: stacked cards (the default), collapsible FastTabs or tabs.</summary>
    public CardBuilder<TEntity> Layout(CardLayout layout) { _layout = layout; return this; }

    /// <summary>
    /// Subpage in the content, in declaration order (a document's lines): a <see cref="ListPartPage{TEntity}"/> or a
    /// <see cref="FactBoxPage{TEntity}"/> linked to the card's record.
    /// </summary>
    public PartBuilder<TEntity> Part<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        Content(c => part = c.Part<TPart>());
        return part!;
    }

    /// <summary>Subpage (<see cref="FactBoxPage{TEntity}"/> or <see cref="ListPartPage{TEntity}"/>) in the collapsible right side panel.</summary>
    public PartBuilder<TEntity> FactBox<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        End(e => part = e.Part<TPart>());
        return part!;
    }

    /// <summary>Field group (a form section), after what is already declared in the content.</summary>
    public CardBuilder<TEntity> Group(string caption, Action<GroupBuilder<TEntity>> fields)
    {
        Content(c => c.Group(caption, fields));
        return this;
    }

    /// <summary>
    /// "Attachments" FactBox with the record's attachments: upload, download and delete files. Reading them requires read
    /// access to the table; attaching or deleting, modify access. Deleting the record deletes them.
    /// </summary>
    public CardBuilder<TEntity> Attachments() { _attachments = true; return this; }

    /// <summary>
    /// "Change log" FactBox with the record's latest changes: who changed which field, when, and from which value to which,
    /// with a link to <i>Change Log Entries</i> filtered by the record. Only rendered for users who can read the change log
    /// (<c>CHANGELOG-VIEW</c> permission set). On a virtual table or a table extension it is error <c>DF0280</c>.
    /// </summary>
    public CardBuilder<TEntity> ChangeLog() { _changeLog = true; return this; }

    internal PageLayout ToLayout() => WithElements(new PageLayout([], [], null, null, false, Layout: _layout)
        { EditableWhen = _editable, ReadOnlyMessage = _readOnlyMessage, Attachments = _attachments, ChangeLog = _changeLog, RefreshWhen = _refresh, NewDialog = _newDialog },
        ContentElements.ToElements());
}

public sealed class GroupBuilder<TEntity> : IElementSource where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _fields = [];
    private readonly string _caption;
    private string? _description;
    private int _columns = 2;
    private bool _collapsed;
    private Func<object, bool>? _visible;
    private string? _name;
    private int _span = 12;

    internal GroupBuilder(string caption) => _caption = caption;

    /// <summary>Another name for the group (by default, its caption): the anchor for extensions and the personalization key.</summary>
    public GroupBuilder<TEntity> Name(string name) { _name = name; return this; }

    /// <summary>Columns it spans within a row (<c>c.Row(...)</c>), from 1 to 12.</summary>
    public GroupBuilder<TEntity> Span(int columns) { _span = columns; return this; }

    /// <summary>A field from a table extension (<c>g.Field&lt;CustomerFleet&gt;(f =&gt; f.FleetManager)</c>).</summary>
    public FieldBuilder Field<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    PageElement IElementSource.ToElement() => new GroupElement(_name ?? _caption, ToLayout(_caption)) { Span = _span, ExplicitName = _name is not null };

    /// <summary>Read-only field with a page variable (<see cref="PageVariableAttribute"/>): <c>g.Variable(() =&gt; DaysToClose)</c>.</summary>
    public FieldBuilder Variable<TValue>(Expression<Func<TValue>> variable)
    {
        var field = new FieldBuilder(ExpressionHelper.Variable(variable));
        _fields.Add(field);
        return field;
    }

    /// <summary>The group is shown only if the row meets the condition.</summary>
    public GroupBuilder<TEntity> Visible(Func<TEntity, bool> condition)
    {
        _visible = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>The group is shown depending on a page method (<c>bool M()</c> or <c>bool M(T row)</c>).</summary>
    public GroupBuilder<TEntity> Visible(string method)
    {
        _visible = PageConditions.For(method, nameof(Visible));
        _visibleMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    private PageConditionRef? _visibleMethod;

    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>Text shown under the group title.</summary>
    public GroupBuilder<TEntity> Description(string text) { _description = text; return this; }

    /// <summary>Group columns on wide screens: 1 or 2 (2 by default).</summary>
    public GroupBuilder<TEntity> Columns(int columns)
    {
        if (columns is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(columns), "A group has 1 or 2 columns.");
        _columns = columns;
        return this;
    }

    /// <summary>The group opens collapsed when the card uses <see cref="CardLayout.FastTabs"/>.</summary>
    public GroupBuilder<TEntity> Collapsed(bool collapsed = true) { _collapsed = collapsed; return this; }

    internal PageGroupLayout ToLayout(string caption) => new(caption, _fields.Select(f => f.ToLayout()).ToList(), _description, _columns, _collapsed) { VisibleWhen = _visible, VisibleMethod = _visibleMethod };
}

/// <summary>FactBox fields: a flat read-only list, without groups.</summary>
public sealed class FactBoxBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _fields = [];

    internal FactBoxBuilder() { }

    /// <summary>A page variable (<see cref="PageVariableAttribute"/>) computed for the FactBox record.</summary>
    public FieldBuilder Variable<TValue>(Expression<Func<TValue>> variable)
    {
        var field = new FieldBuilder(ExpressionHelper.Variable(variable));
        _fields.Add(field);
        return field;
    }

    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    internal PageLayout ToLayout() => new([], [new PageGroupLayout(string.Empty, _fields.Select(f => f.ToLayout().ToReadOnly()).ToList())], null, null, false);
}

/// <summary>A subpage placed on a host page with entity <typeparamref name="THost"/>: its title and the fields that link it.</summary>
public sealed class PartBuilder<THost> : IElementSource where THost : TableEntity
{
    private readonly Type _partPage;
    private readonly PartArea _area;
    private readonly List<PartLink> _links = [];
    private string? _caption;
    private Func<object, bool>? _visible;
    private string? _name;
    private string? _fromPart;
    private int _span = 12;

    internal PartBuilder(Type partPage, PartArea area)
    {
        _partPage = partPage;
        _area = area;
    }

    /// <summary>Title the subpage is shown with; by default, the page caption.</summary>
    public PartBuilder<THost> Caption(string caption) { _caption = caption; return this; }

    /// <summary>The subpage is shown only if the host record meets the condition.</summary>
    public PartBuilder<THost> Visible(Func<THost, bool> condition)
    {
        _visible = entity => condition((THost)entity);
        return this;
    }

    /// <summary>The subpage is shown depending on a host page method (<c>bool M()</c> or <c>bool M(THost row)</c>).</summary>
    public PartBuilder<THost> Visible(string method)
    {
        _visible = PageConditions.For(method, nameof(Visible));
        _visibleMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    private PageConditionRef? _visibleMethod;

    /// <summary>
    /// A field of the subpage's entity that must match a field of the host record: the subpage is filtered by it and new
    /// records created from it inherit it. Can be called several times.
    /// </summary>
    public PartBuilder<THost> Link<TPart>(Expression<Func<TPart, object?>> partField, Expression<Func<THost, object?>> hostField) where TPart : TableEntity
    {
        _links.Add(new PartLink(ExpressionHelper.Property(partField), ExpressionHelper.Property(hostField)));
        return this;
    }

    /// <summary>Another name (by default, the subpage class name): the anchor for extensions.</summary>
    public PartBuilder<THost> Name(string name) { _name = name; return this; }

    /// <summary>Columns it spans within a row (<c>c.Row(...)</c>), from 1 to 12.</summary>
    public PartBuilder<THost> Span(int columns) { _span = columns; return this; }

    /// <summary>
    /// The subpage follows the selected row of another subpage on the same page (a ListPart, by name) instead of the
    /// page's record: the item FactBox for the chosen line. Links are then written against that subpage's table, with
    /// <see cref="Link{TPart, TSource}"/>.
    /// </summary>
    public PartBuilder<THost> FromPart(string part) { _fromPart = part; return this; }

    /// <summary>The subpage follows the selected row of the <typeparamref name="TSourcePart"/> subpage (by class name).</summary>
    public PartBuilder<THost> FromPart<TSourcePart>() where TSourcePart : PageDefinition => FromPart(typeof(TSourcePart).Name);

    /// <summary>
    /// A link against another subpage's row (<see cref="FromPart"/>): the field of this subpage and that of the other's
    /// table, <c>.FromPart&lt;SalesLinesPart&gt;().Link&lt;Item, SalesLine&gt;(i =&gt; i.No, l =&gt; l.ItemNo)</c>.
    /// </summary>
    public PartBuilder<THost> Link<TPart, TSource>(Expression<Func<TPart, object?>> partField, Expression<Func<TSource, object?>> sourceField)
        where TPart : TableEntity where TSource : TableEntity
    {
        _links.Add(new PartLink(ExpressionHelper.Property(partField), ExpressionHelper.Property(sourceField)));
        return this;
    }

    PageElement IElementSource.ToElement()
    {
        var layout = ToLayout();
        return new PartElement(layout.ElementName, layout) { Span = _span, ExplicitName = _name is not null };
    }

    internal PagePartLayout ToLayout() => new(_partPage, _area, _links, _caption) { VisibleWhen = _visible, VisibleMethod = _visibleMethod, Name = _name, FromPart = _fromPart };
}

internal interface IDrillDownBuilder
{
    DrillDownLayout ToLayout();
}

/// <summary>The field pairs of a drill-down: the target list's field and the clicked row's field.</summary>
public sealed class DrillDownBuilder<TTarget, TEntity> : IDrillDownBuilder where TTarget : TableEntity where TEntity : TableEntity
{
    private readonly Type _page;
    private readonly List<DrillDownLink> _links = [];

    internal DrillDownBuilder(Type page) => _page = page;

    /// <summary>The target list is filtered by <paramref name="target"/> equal to the value of <paramref name="row"/> in the clicked row.</summary>
    public DrillDownBuilder<TTarget, TEntity> Link<TValue>(Expression<Func<TTarget, TValue>> target, Expression<Func<TEntity, TValue>> row)
    {
        _links.Add(new DrillDownLink(ExpressionHelper.Property(target), ExpressionHelper.Property(row)));
        return this;
    }

    DrillDownLayout IDrillDownBuilder.ToLayout() => new(_page, [.. _links]);
}
