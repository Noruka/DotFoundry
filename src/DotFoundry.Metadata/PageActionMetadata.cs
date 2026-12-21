using System.Reflection;
using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

/// <summary>
/// A validated page action: the method that runs it, the declaring class (the page or a class with
/// <see cref="ExtendsPageAttribute"/>) and how it is shown. The scope is resolved (never <see cref="ActionScope.Auto"/>).
/// </summary>
public sealed record PageActionMetadata(
    string Name,
    string Caption,
    string? Icon,
    ActionArea Area,
    bool Promoted,
    string? Group,
    string? Confirm,
    bool Destructive,
    ActionScope Scope,
    string? Permission,
    MethodInfo Method,
    Type TargetType,
    IReadOnlyList<ActionParameter> Parameters,
    string? Tooltip = null)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(Method.DeclaringType?.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;

    /// <summary>The confirmation and tooltip in the user's language.</summary>
    public string? ConfirmText => Confirm is null ? null : Translations.Of(Method.DeclaringType?.Assembly, Confirm);
    public string? TooltipText => Tooltip is null ? null : Translations.Of(Method.DeclaringType?.Assembly, Tooltip);
    public string? GroupText => Group is null ? null : Translations.Of(Method.DeclaringType?.Assembly, Group);

    /// <summary>
    /// The permission that is checked: the declared one or, if none, the area's default. A
    /// <see cref="ActionArea.Process"/> action changes data and requires <c>Modify</c> on the page's table; the others open
    /// pages or reports and require <c>Read</c>. A read-only action in Process declares it: <c>Permission = "Read"</c>.
    /// </summary>
    public string EffectivePermission => string.IsNullOrWhiteSpace(Permission) ? DefaultPermission(Area) : Permission;

    /// <summary>The permission of an action without <c>Permission</c> in that area.</summary>
    public static string DefaultPermission(ActionArea area) => area == ActionArea.Process ? "Modify" : "Read";

    /// <summary>Whether the action is declared by a class other than the page (<see cref="ExtendsPageAttribute"/>).</summary>
    public bool IsExtension => !Method.DeclaringType!.IsAssignableTo(typeof(PageDefinition));

    /// <summary>Each parameter's type, in the same order as <see cref="Parameters"/>; for <see cref="ActionParameter.Service"/> it is the service to resolve.</summary>
    public IReadOnlyList<Type> ParameterTypes { get; init; } = [];

    /// <summary>The <c>bool M()</c> or <c>bool M(TEntity)</c> method of <see cref="PageActionAttribute.Enabled"/>, or null (always enabled).</summary>
    public MethodInfo? EnabledWhen { get; init; }

    /// <summary>The <c>bool M()</c> or <c>bool M(TEntity)</c> method of <see cref="PageActionAttribute.Visible"/>, or null (always visible).</summary>
    public MethodInfo? VisibleWhen { get; init; }

    /// <summary>Whether the action receives an <see cref="ActionFile"/>: the UI asks for the file before running it.</summary>
    public bool NeedsFile => Parameters.Contains(ActionParameter.File);

    /// <summary>
    /// The virtual table of options the user fills in before running (a parameter that is one of its rows), or null. The UI
    /// asks for them in a dialog with an editor per field, with their lookups and rules.
    /// </summary>
    public TableMetadata? Options { get; init; }

    /// <summary>The accepted file types (<see cref="PageActionAttribute.Accept"/>), or null.</summary>
    public string? Accept { get; init; }

    /// <summary>Maximum file size in bytes (<see cref="PageActionAttribute.MaxFileSize"/>).</summary>
    public long MaxFileSize { get; init; } = PageActionAttribute.DefaultMaxFileSize;

    /// <summary>Whether the action refuses commits midway (<see cref="PageActionAttribute.NoCommit"/>).</summary>
    public bool NoCommit { get; init; }

    /// <summary>Whether the action collects errors (<see cref="PageActionAttribute.CollectErrors"/>); see <see cref="Collects"/>.</summary>
    public CollectMode CollectErrors { get; init; }

    /// <summary>
    /// The keyboard shortcut in canonical form (<c>Ctrl+Shift+Alt+Key</c>, <see cref="ShortcutKeys"/>), or null.
    /// </summary>
    public string? ShortcutKey { get; init; }

    /// <summary>Whether the action collects errors on <paramref name="page"/>: declared, or by default on a worksheet.</summary>
    public bool Collects(PageMetadata page) => CollectErrors == CollectMode.On || (CollectErrors == CollectMode.Default && page.Kind == PageKind.Worksheet);
}

/// <summary>What each parameter of the action method receives.</summary>
public enum ActionParameter
{
    Context,
    Record,
    Selected,
    Data,
    User,
    CancellationToken,
    /// <summary>An extension or platform service, resolved through dependency injection when running.</summary>
    Service,
    /// <summary>The file the user picks before running (<see cref="ActionFile"/>).</summary>
    File,
    /// <summary>The options the user fills in before running: a row of the virtual table <see cref="PageActionMetadata.Options"/>.</summary>
    Options,
}
