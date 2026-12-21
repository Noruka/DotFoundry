namespace DotFoundry.Pages;

/// <summary>
/// Declares a method of a page (or of a class with <see cref="ExtendsPageAttribute"/>) as an action.
/// The method is public, instance, returns <c>void</c>, <c>Task</c> or
/// <c>ValueTask</c> and takes, in any order, any of: <see cref="ActionContext{TEntity}"/>, the current entity
/// (<c>TEntity</c>), <c>IQueryable&lt;TEntity&gt;</c> with the selected rows, <see cref="Tables.IDataContext"/>,
/// <see cref="Extensions.ICurrentUser"/>, <see cref="CancellationToken"/>, an <see cref="ActionFile"/> that the UI asks
/// the user for before running, and any registered service. Each run has its own unit-of-work scope: if the method
/// returns, changes are saved and committed; if it throws, they are rolled back and the error reaches the UI.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class PageActionAttribute(string caption) : Attribute
{
    /// <summary>Text of the button or menu entry (a resource key, like <see cref="Tables.CaptionAttribute"/>).</summary>
    public string Caption { get; } = caption;

    /// <summary>
    /// The icon: a constant of <see cref="Pages.Icon"/> (<c>Icon.Ban</c>) or of an extension's <c>ExtensionIcons</c>; without
    /// one, only the text is shown.
    /// </summary>
    [IconName]
    public string? Icon { get; init; }

    /// <summary>Area of the action menu.</summary>
    public ActionArea Area { get; init; } = ActionArea.Process;

    /// <summary>Promoted: a button of its own in the action bar. Otherwise it goes in its area's dropdown menu.</summary>
    public bool Promoted { get; init; }

    /// <summary>Submenu inside the area (actions with the same group share a submenu).</summary>
    public string? Group { get; init; }

    /// <summary>When set, the UI asks for confirmation with this text before running.</summary>
    public string? Confirm { get; init; }

    /// <summary>The confirmation is rendered as destructive (red button).</summary>
    public bool Destructive { get; init; }

    /// <summary>
    /// What the action needs to be enabled. With <see cref="ActionScope.Auto"/> it is inferred from the parameters: the
    /// entity → <see cref="ActionScope.Record"/>, <c>IQueryable&lt;TEntity&gt;</c> → <see cref="ActionScope.Selection"/>,
    /// neither → <see cref="ActionScope.Page"/>.
    /// </summary>
    public ActionScope Scope { get; init; } = ActionScope.Auto;

    /// <summary>
    /// Permission the user needs to see and run the action. Checked by the runtime's action authorizer (the permission
    /// system's hook); without a declared permission, anyone who can open the page can run the action.
    /// </summary>
    public string? Permission { get; init; }

    /// <summary>
    /// A keyboard shortcut that runs the action from anywhere on the page, also while typing in a field (a card saves
    /// the field first, as with a click): <c>"Ctrl+Shift+P"</c>, <c>"Alt+N"</c>, <c>"F9"</c>, <c>"Ctrl+F9"</c>. It is
    /// shown next to the action's caption. Written as modifiers (<c>Ctrl</c>, <c>Shift</c>, <c>Alt</c>) and a key joined
    /// with <c>+</c>; the key is a letter, a digit, <c>F1</c>–<c>F12</c>, <c>Enter</c>, <c>Delete</c>, <c>Insert</c>,
    /// <c>Home</c>, <c>End</c>, <c>PageUp</c> or <c>PageDown</c>. A letter, digit or editing key needs <c>Ctrl</c> or
    /// <c>Alt</c> so that typing is not taken over. Shortcuts the browser or the platform already use (<c>Ctrl+C</c>,
    /// <c>Ctrl+K</c>, <c>F5</c>…) are refused, and so is the same shortcut on two actions of a page, page extensions
    /// included (<c>DF0640</c>, <c>DF0641</c>). On macOS, <c>Ctrl</c> is also <c>Cmd</c>.
    /// </summary>
    public string? ShortcutKey { get; init; }

    /// <summary>Help text shown when hovering over the action's button (a <c>BbTooltip</c>).</summary>
    public string? Tooltip { get; init; }

    /// <summary>
    /// Method of the same class that says whether the action is enabled: public, instance, returning <c>bool</c>.
    /// It may take no row, like a page-level boolean (<c>Enabled = nameof(Locked)</c> with <c>bool Locked()</c>), or take
    /// the row (<c>Enabled = nameof(CanPost)</c> with <c>bool CanPost(Invoice i)</c>), which does not restrict when there
    /// is no row. When disabled, the button is greyed out and the runtime refuses to run the action.
    /// </summary>
    public string? Enabled { get; init; }

    /// <summary>Like <see cref="Enabled"/> (with or without a row), but the action is not shown at all.</summary>
    public string? Visible { get; init; }

    /// <summary>
    /// On an action that takes an <see cref="ActionFile"/>: the file types offered when picking it (<c>.nupkg</c>,
    /// <c>.csv,.xlsx</c>, <c>image/*</c>). Without it, any type.
    /// </summary>
    public string? Accept { get; init; }

    /// <summary>On an action that takes an <see cref="ActionFile"/>: maximum size in bytes (10 MB by default).</summary>
    public long MaxFileSize { get; init; } = DefaultMaxFileSize;

    /// <summary>
    /// The action does not allow committing midway: <see cref="Tables.IDataContext.CommitAsync"/> inside it, its subscribers
    /// or what they call is refused (<c>DF0602</c>), so it is all or nothing.
    /// </summary>
    public bool NoCommit { get; init; }

    /// <summary>
    /// The action collects errors instead of stopping at the first one (<see cref="Tables.IDataContext.CollectErrorsAsync"/>):
    /// <c>TestField</c>, the field rules and <see cref="Tables.ErrorCollector.Report(Tables.UserError)"/> note their error
    /// and go on, and when it ends with errors it is rolled back and the UI lists all of them with their actions. The
    /// actions of a <see cref="WorksheetPage{TEntity}"/> collect by default; set it to <see cref="CollectMode.Off"/> there
    /// to stop at the first error.
    /// </summary>
    public CollectMode CollectErrors { get; init; }

    /// <summary>Default maximum size of an action file.</summary>
    public const long DefaultMaxFileSize = 10 * 1024 * 1024;
}

/// <summary>Whether an action collects errors (<see cref="PageActionAttribute.CollectErrors"/>).</summary>
public enum CollectMode
{
    /// <summary>Worksheet actions collect, the rest stop at the first error.</summary>
    Default,
    /// <summary>The action collects errors.</summary>
    On,
    /// <summary>The action stops at the first error.</summary>
    Off,
}

/// <summary>Areas of the action menu.</summary>
public enum ActionArea
{
    /// <summary>Operations on the page's data (Process).</summary>
    Process,
    /// <summary>Opening other pages (Navigate).</summary>
    Navigation,
    /// <summary>Reports.</summary>
    Reports,
    /// <summary>Pages related to the record.</summary>
    Related,
}

/// <summary>What an action works on, and therefore when it is enabled.</summary>
public enum ActionScope
{
    /// <summary>Inferred from the method's parameters.</summary>
    Auto,
    /// <summary>Always enabled; does not depend on any row.</summary>
    Page,
    /// <summary>One row: the card's, or the only one selected in the list.</summary>
    Record,
    /// <summary>One or more rows: the list selection (including "all matching") or the card's row.</summary>
    Selection,
}

/// <summary>
/// Adds actions to a page of another extension (or the same one): the methods of this class with
/// <see cref="PageActionAttribute"/> are shown on the given page. The class needs a parameterless constructor; it is
/// instantiated on every run.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public abstract class ExtendsPageAttribute : Attribute
{
    private protected ExtendsPageAttribute(Type pageType) => PageType = pageType;

    public Type PageType { get; }
}

/// <summary>Adds the actions of this class to the page <typeparamref name="TPage"/>.</summary>
public sealed class ExtendsPageAttribute<TPage> : ExtendsPageAttribute
{
    public ExtendsPageAttribute() : base(typeof(TPage)) { }
}
