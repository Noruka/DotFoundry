using System.Linq.Expressions;
using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

// A wizard is a step page over a row of a virtual table without a source. The row lives in the circuit and is not
// stored anywhere until "Finish", which runs the page's FinishAsync in its own transaction.

/// <summary>How a wizard's step indicator is rendered.</summary>
public enum WizardOrientation
{
    /// <summary>Horizontal up to five steps, vertical from six.</summary>
    Auto,
    Horizontal,
    Vertical,
}

/// <summary>
/// Wizard page: steps with fields and text over <typeparamref name="TState"/>, a virtual table without a source
/// (<c>[Table("…", Type = TableType.Virtual)]</c> without <c>TableSource</c>; <c>DF0220</c>). The state starts with the
/// class's C# defaults (and those of <c>OpenNew</c> if opened from an action), each field is validated on leaving it as
/// on the card, and nothing is written until "Finish", which calls <see cref="FinishAsync"/> in a transaction.
/// <code>
/// [Page(UsageCategory.Tasks), Caption("Set up CRM")]
/// public sealed class CrmSetupWizard : WizardPage&lt;CrmSetupState&gt;
/// {
///     protected override void Build(WizardBuilder&lt;CrmSetupState&gt; wizard)
///     {
///         wizard.Step("Welcome", s =&gt; s.Text("This guide sets up the CRM."));
///         wizard.Step("Numbering", s =&gt; s.Field(x =&gt; x.AccountNos));
///     }
///     protected override async Task FinishAsync(CrmSetupState state, WizardContext context) { … }
/// }
/// </code>
/// </summary>
public abstract class WizardPage<TState> : PageDefinition, IWizardPage where TState : TableEntity
{
    public override PageKind Kind => PageKind.Wizard;
    public override Type EntityType => typeof(TState);

    protected abstract void Build(WizardBuilder<TState> wizard);

    public override PageLayout BuildLayout()
    {
        var builder = new WizardBuilder<TState>();
        Build(builder);
        return builder.ToLayout();
    }

    /// <summary>
    /// On opening the wizard, with the newly created state: read existing data to start from the current values.
    /// Runs in a transaction that is always rolled back: nothing it writes to the database persists.
    /// </summary>
    protected internal virtual Task OnOpenAsync(TState state, WizardContext context) => Task.CompletedTask;

    /// <summary>
    /// On clicking "Next" on step <paramref name="step"/> (its caption in code), after its <c>Validate</c>: check against
    /// the database before moving on. A <c>PlatformException</c> keeps the user on the step with the message.
    /// Runs in a transaction that is always rolled back.
    /// </summary>
    protected internal virtual Task OnNextAsync(string step, TState state, WizardContext context) => Task.CompletedTask;

    /// <summary>
    /// "Finish": the only hook that writes, in its own transaction. If it throws, nothing is written and the user stays on
    /// the last step with the error and what they entered. <see cref="ActionContext.Message"/> shows a notice and
    /// <c>Open</c> chooses where to go afterwards (without <c>Open</c>, it goes back).
    /// </summary>
    protected internal abstract Task FinishAsync(TState state, WizardContext context);

    Task IWizardPage.OpenAsync(TableEntity state, WizardContext context) => OnOpenAsync((TState)state, context);
    Task IWizardPage.NextAsync(string step, TableEntity state, WizardContext context) => OnNextAsync(step, (TState)state, context);
    Task IWizardPage.FinishAsync(TableEntity state, WizardContext context) => FinishAsync((TState)state, context);
}

/// <summary>A wizard's hooks without its state type: what the runtime calls.</summary>
internal interface IWizardPage
{
    Task OpenAsync(TableEntity state, WizardContext context);
    Task NextAsync(string step, TableEntity state, WizardContext context);
    Task FinishAsync(TableEntity state, WizardContext context);
}

/// <summary>What a wizard's hooks receive: the data of their transaction, who is using it, and how to notify or where to go.</summary>
public sealed class WizardContext(IDataContext data, ICurrentUser user, CancellationToken cancellationToken)
    : ActionContext(data, user, 0, cancellationToken);

/// <summary>A wizard's steps and options.</summary>
public sealed class WizardBuilder<TState> where TState : TableEntity
{
    private readonly List<WizardStepBuilder<TState>> _steps = [];
    private WizardOrientation _orientation = WizardOrientation.Auto;
    private string? _finishCaption;

    internal WizardBuilder() { }

    /// <summary>A step, in declaration order. <paramref name="caption"/> is its title (and its name in <c>OnNextAsync</c>).</summary>
    public WizardBuilder<TState> Step(string caption, Action<WizardStepBuilder<TState>> step)
    {
        var builder = new WizardStepBuilder<TState>(caption);
        step(builder);
        _steps.Add(builder);
        return this;
    }

    /// <summary>Horizontal or vertical step indicator; by default, horizontal up to five steps.</summary>
    public WizardBuilder<TState> Layout(WizardOrientation orientation) { _orientation = orientation; return this; }

    /// <summary>The text of the last step's button; "Finish" by default.</summary>
    public WizardBuilder<TState> FinishCaption(string caption) { _finishCaption = caption; return this; }

    internal PageLayout ToLayout()
    {
        var steps = _steps.Select(s => s.ToLayout()).ToList();
        // Each step is also a page group, so its fields go through the same checks as a card's.
        var groups = steps.Select(s => new PageGroupLayout(s.Caption, s.Fields, s.Description, Columns: 1)).ToList();
        return new PageLayout([], groups, null, null, false)
        {
            Wizard = new WizardLayout(steps, _orientation, _finishCaption),
        };
    }
}

/// <summary>A wizard step: text, fields and when it is shown.</summary>
public sealed class WizardStepBuilder<TState> where TState : TableEntity
{
    private readonly List<FieldBuilder> _fields = [];
    private readonly List<string> _texts = [];
    private string? _description;
    private string? _icon;
    private Func<object, bool>? _when;
    private Func<object, string?>? _validate;
    private bool _optional;

    internal WizardStepBuilder(string caption) => Caption = caption;

    internal string Caption { get; }

    /// <summary>A line under the step's title in the indicator.</summary>
    public WizardStepBuilder<TState> Description(string text) { _description = text; return this; }

    /// <summary>Icon of the step in the indicator (<c>Icon.Settings</c>, see <see cref="Pages.Icon"/>).</summary>
    public WizardStepBuilder<TState> Icon([IconName] string name) { _icon = name; return this; }

    /// <summary>A paragraph of text (translated like the page's other texts).</summary>
    public WizardStepBuilder<TState> Text(string text) { _texts.Add(text); return this; }

    /// <summary>A field of the state, with the same <see cref="FieldBuilder"/> as the card (Caption, Help, Control, Visible…).</summary>
    public FieldBuilder Field<TValue>(Expression<Func<TState, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>The step is shown only when this holds; otherwise "Next" and "Back" skip it.</summary>
    public WizardStepBuilder<TState> When(Func<TState, bool> condition) { _when = state => condition((TState)state); return this; }

    /// <summary>The step can be skipped with "Skip" without validating it.</summary>
    public WizardStepBuilder<TState> Optional(bool optional = true) { _optional = optional; return this; }

    /// <summary>Check on clicking "Next": returns the message that prevents moving on, or null.</summary>
    public WizardStepBuilder<TState> Validate(Func<TState, string?> check) { _validate = state => check((TState)state); return this; }

    internal WizardStepLayout ToLayout() => new(Caption, _description, _icon, [.. _texts], [.. _fields.Select(f => f.ToLayout())], _when, _validate, _optional);
}

/// <summary>Declaration of a wizard: its steps, the indicator's orientation and the "Finish" text.</summary>
public sealed record WizardLayout(IReadOnlyList<WizardStepLayout> Steps, WizardOrientation Orientation, string? FinishCaption)
{
    /// <summary>Whether the indicator is vertical (with <see cref="WizardOrientation.Auto"/>, six steps or more).</summary>
    public bool Vertical => Orientation == WizardOrientation.Vertical || (Orientation == WizardOrientation.Auto && Steps.Count > 5);
}

/// <summary>A wizard step.</summary>
public sealed record WizardStepLayout(string Caption, string? Description, string? Icon, IReadOnlyList<string> Texts, IReadOnlyList<PageFieldLayout> Fields,
    Func<object, bool>? When, Func<object, string?>? Validate, bool Optional)
{
    /// <summary>Whether the step is shown with the current state.</summary>
    public bool IsShown(object state) => When?.Invoke(state) ?? true;
}
