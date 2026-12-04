using System.Linq.Expressions;
using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

// Asistentes (03/12/2026, punto 4.5 del repaso): una página de pasos sobre una fila de una tabla virtual sin origen, que
// vive en el circuito y no se guarda en ningún sitio hasta «Finish», que corre FinishAsync de la página en su transacción.

/// <summary>Cómo se pinta el indicador de pasos de un asistente.</summary>
public enum WizardOrientation
{
    /// <summary>Horizontal hasta cinco pasos, vertical a partir de seis.</summary>
    Auto,
    Horizontal,
    Vertical,
}

/// <summary>
/// Página asistente: pasos con campos y texto sobre <typeparamref name="TState"/>, una tabla virtual sin origen
/// (<c>[Table("…", Type = TableType.Virtual)]</c> sin <c>TableSource</c>; <c>DF0220</c>). El estado nace con los valores de
/// C# de la clase (y los de <c>OpenNew</c> si se abrió desde una acción), cada campo se valida al salir de él como en la
/// ficha y nada se escribe hasta «Finish», que llama a <see cref="FinishAsync"/> en una transacción.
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
    /// Al abrir el asistente, con el estado recién creado: leer lo que ya hay para empezar con los valores actuales.
    /// Corre en una transacción que se revierte siempre: lo que escriba en la base no queda.
    /// </summary>
    protected internal virtual Task OnOpenAsync(TState state, WizardContext context) => Task.CompletedTask;

    /// <summary>
    /// Al pulsar «Next» en el paso <paramref name="step"/> (su caption del código), después de su <c>Validate</c>: comprobar
    /// contra la base antes de dejar avanzar. Una <c>PlatformException</c> deja al usuario en el paso con el mensaje.
    /// Corre en una transacción que se revierte siempre.
    /// </summary>
    protected internal virtual Task OnNextAsync(string step, TState state, WizardContext context) => Task.CompletedTask;

    /// <summary>
    /// «Finish»: lo único que escribe, en su propia transacción. Si lanza, nada queda escrito y el usuario sigue en el último
    /// paso con el error y lo que escribió. Con <see cref="ActionContext.Message"/> se avisa y con <c>Open</c> se elige a dónde
    /// ir al terminar (sin <c>Open</c>, se vuelve atrás).
    /// </summary>
    protected internal abstract Task FinishAsync(TState state, WizardContext context);

    Task IWizardPage.OpenAsync(TableEntity state, WizardContext context) => OnOpenAsync((TState)state, context);
    Task IWizardPage.NextAsync(string step, TableEntity state, WizardContext context) => OnNextAsync(step, (TState)state, context);
    Task IWizardPage.FinishAsync(TableEntity state, WizardContext context) => FinishAsync((TState)state, context);
}

/// <summary>Los ganchos de un asistente sin el tipo de su estado: lo que llama el runtime.</summary>
internal interface IWizardPage
{
    Task OpenAsync(TableEntity state, WizardContext context);
    Task NextAsync(string step, TableEntity state, WizardContext context);
    Task FinishAsync(TableEntity state, WizardContext context);
}

/// <summary>Lo que reciben los ganchos de un asistente: los datos de su transacción, quién lo usa y cómo avisar o a dónde ir.</summary>
public sealed class WizardContext(IDataContext data, ICurrentUser user, CancellationToken cancellationToken)
    : ActionContext(data, user, 0, cancellationToken);

/// <summary>Los pasos de un asistente y sus opciones.</summary>
public sealed class WizardBuilder<TState> where TState : TableEntity
{
    private readonly List<WizardStepBuilder<TState>> _steps = [];
    private WizardOrientation _orientation = WizardOrientation.Auto;
    private string? _finishCaption;

    internal WizardBuilder() { }

    /// <summary>Un paso, en el orden en que se declaran. <paramref name="caption"/> es su título (y su nombre en <c>OnNextAsync</c>).</summary>
    public WizardBuilder<TState> Step(string caption, Action<WizardStepBuilder<TState>> step)
    {
        var builder = new WizardStepBuilder<TState>(caption);
        step(builder);
        _steps.Add(builder);
        return this;
    }

    /// <summary>Indicador de pasos horizontal o vertical; por defecto, horizontal hasta cinco pasos.</summary>
    public WizardBuilder<TState> Layout(WizardOrientation orientation) { _orientation = orientation; return this; }

    /// <summary>El texto del botón del último paso; por defecto «Finish».</summary>
    public WizardBuilder<TState> FinishCaption(string caption) { _finishCaption = caption; return this; }

    internal PageLayout ToLayout()
    {
        var steps = _steps.Select(s => s.ToLayout()).ToList();
        // Cada paso es también un grupo de la página: así sus campos pasan por las mismas comprobaciones que una ficha.
        var groups = steps.Select(s => new PageGroupLayout(s.Caption, s.Fields, s.Description, Columns: 1)).ToList();
        return new PageLayout([], groups, null, null, false)
        {
            Wizard = new WizardLayout(steps, _orientation, _finishCaption),
        };
    }
}

/// <summary>Un paso del asistente: texto, campos y cuándo se muestra.</summary>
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

    /// <summary>Una línea bajo el título del paso en el indicador.</summary>
    public WizardStepBuilder<TState> Description(string text) { _description = text; return this; }

    /// <summary>Icono de Lucide del paso en el indicador (<c>"settings"</c>).</summary>
    public WizardStepBuilder<TState> Icon(string name) { _icon = name; return this; }

    /// <summary>Un párrafo de texto (se traduce como el resto de textos de la página).</summary>
    public WizardStepBuilder<TState> Text(string text) { _texts.Add(text); return this; }

    /// <summary>Un campo del estado, con el mismo <see cref="FieldBuilder"/> que la ficha (Caption, Help, Control, Visible…).</summary>
    public FieldBuilder Field<TValue>(Expression<Func<TState, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>El paso solo se muestra si se cumple; si no, «Next» y «Back» lo saltan.</summary>
    public WizardStepBuilder<TState> When(Func<TState, bool> condition) { _when = state => condition((TState)state); return this; }

    /// <summary>El paso se puede saltar con «Skip» sin validarlo.</summary>
    public WizardStepBuilder<TState> Optional(bool optional = true) { _optional = optional; return this; }

    /// <summary>Comprobación al pulsar «Next»: devuelve el mensaje que impide avanzar, o null.</summary>
    public WizardStepBuilder<TState> Validate(Func<TState, string?> check) { _validate = state => check((TState)state); return this; }

    internal WizardStepLayout ToLayout() => new(Caption, _description, _icon, [.. _texts], [.. _fields.Select(f => f.ToLayout())], _when, _validate, _optional);
}

/// <summary>Declaración de un asistente: sus pasos, la orientación del indicador y el texto de «Finish».</summary>
public sealed record WizardLayout(IReadOnlyList<WizardStepLayout> Steps, WizardOrientation Orientation, string? FinishCaption)
{
    /// <summary>Si el indicador va en vertical (por <see cref="WizardOrientation.Auto"/>, con seis pasos o más).</summary>
    public bool Vertical => Orientation == WizardOrientation.Vertical || (Orientation == WizardOrientation.Auto && Steps.Count > 5);
}

/// <summary>Un paso de un asistente.</summary>
public sealed record WizardStepLayout(string Caption, string? Description, string? Icon, IReadOnlyList<string> Texts, IReadOnlyList<PageFieldLayout> Fields,
    Func<object, bool>? When, Func<object, string?>? Validate, bool Optional)
{
    /// <summary>Si el paso se muestra con el estado actual.</summary>
    public bool IsShown(object state) => When?.Invoke(state) ?? true;
}
