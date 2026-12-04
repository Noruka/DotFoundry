using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// Ejecuta un asistente (<see cref="WizardPage{TState}"/>, 03/12/2026): crea su estado (una fila de una tabla virtual que
/// no se guarda en ningún sitio), corre <c>OnOpenAsync</c> y <c>OnNextAsync</c> en transacciones que se revierten y
/// <c>FinishAsync</c> en la suya, que se confirma. La misma lógica la usan la UI (<c>WizardView</c>) y el kit de pruebas.
/// </summary>
public sealed class WizardRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, IServiceProvider? services = null,
    Environments.EnvironmentAccessor? session = null, IPermissions? permissions = null, ILogger<WizardRunner>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>
    /// Un estado nuevo: los valores de C# de la clase, los de <paramref name="defaults"/> (lo que pidió <c>OpenNew</c>) y lo
    /// que ponga <c>OnOpenAsync</c>. Sin permiso para ejecutar la página, error.
    /// </summary>
    public async Task<TableEntity> OpenAsync(PageMetadata page, IReadOnlyList<ListFilter>? defaults = null, CancellationToken cancellationToken = default)
    {
        Require(page);
        var state = (TableEntity)Activator.CreateInstance(page.Table.ClrType)!;
        PartLinks.ApplyDefaults(state, defaults);
        await RunAsync(page, commit: false, nameof(WizardPage<TableEntity>.OnOpenAsync), (wizard, context) => wizard.OpenAsync(state, context), cancellationToken);
        return state;
    }

    /// <summary>Los pasos que se muestran con el estado actual (los de <c>When</c> que no se cumplen, fuera).</summary>
    public static IReadOnlyList<WizardStepLayout> Steps(PageMetadata page, TableEntity state)
        => [.. Layout(page).Steps.Where(s => s.IsShown(state))];

    /// <summary>
    /// «Next» en <paramref name="step"/>: su <c>Validate</c> y luego <c>OnNextAsync</c> (que se revierte). Lo que impide avanzar
    /// sale como <see cref="PlatformException"/> con el mensaje.
    /// </summary>
    public async Task NextAsync(PageMetadata page, WizardStepLayout step, TableEntity state, CancellationToken cancellationToken = default)
    {
        Require(page);
        Check(page, step, state);
        await RunAsync(page, commit: false, nameof(WizardPage<TableEntity>.OnNextAsync), (wizard, context) => wizard.NextAsync(step.Caption, state, context), cancellationToken);
    }

    /// <summary>
    /// «Finish»: comprueba el último paso y corre <c>FinishAsync</c> en su transacción. Devuelve lo que pidió (mensajes y a
    /// dónde ir); si lanza, no queda nada escrito y el error sale como <see cref="PlatformException"/>.
    /// </summary>
    public async Task<ActionOutcome> FinishAsync(PageMetadata page, TableEntity state, CancellationToken cancellationToken = default)
    {
        Require(page);
        if (Steps(page, state) is [.., var last])
            Check(page, last, state);
        WizardContext? finished = null;
        await RunAsync(page, commit: true, nameof(WizardPage<TableEntity>.FinishAsync), (wizard, context) =>
        {
            finished = context;
            return wizard.FinishAsync(state, context);
        }, cancellationToken);
        return new ActionOutcome(finished!.Messages, finished.Opens) { Link = finished.Link, Dialogs = finished.Dialogs, Download = finished.DownloadFile };
    }

    private static WizardLayout Layout(PageMetadata page)
        => page.Layout.Wizard ?? throw new InvalidOperationException($"'{page.ClrType.Name}' is not a wizard.");

    private void Require(PageMetadata page)
    {
        _ = Layout(page);
        if (!_permissions.CanRun(page.ClrType))
            throw new PlatformException(Globalization.Translations.T("You are not allowed to open {0}.", page.Caption));
    }

    private static void Check(PageMetadata page, WizardStepLayout step, TableEntity state)
    {
        if (step.Validate?.Invoke(state) is { Length: > 0 } message)
            throw new PlatformException(Globalization.Translations.Of(page.ClrType.Assembly, message));
    }

    private async Task RunAsync(PageMetadata page, bool commit, string hook, Func<IWizardPage, WizardContext, Task> body, CancellationToken cancellationToken)
    {
        var method = page.ClrType.GetMethod(hook, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        try
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            await using var execution = Extensibility.ExtensionExecution.Begin(scope.Context, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
            var instance = (IWizardPage)execution.CreateInstance(page.ClrType)!;
            var context = new WizardContext(execution.Data, user, cancellationToken);
            var frame = execution.EnterCode(method, page.ClrType);
            try
            {
                await body(instance, context);
                frame?.Check();
            }
            finally
            {
                frame?.Dispose();
            }
            // Sin CompleteAsync (abrir y «Next»), el ámbito se revierte al cerrarse: solo «Finish» escribe.
            if (commit) await scope.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not PlatformException and not OperationCanceledException && UserErrors.Translate(ex, _logger, $"{page.Caption} · {hook}") is { } translated)
        {
            throw translated;
        }
    }
}
