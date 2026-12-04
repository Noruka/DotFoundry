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
/// Runs a wizard (<see cref="WizardPage{TState}"/>): creates its state (a row of a virtual table that is never stored),
/// runs <c>OnOpenAsync</c> and <c>OnNextAsync</c> in transactions that roll back and <c>FinishAsync</c> in its own, which
/// commits. The UI (<c>WizardView</c>) and the test kit share this logic.
/// </summary>
public sealed class WizardRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, IServiceProvider? services = null,
    Environments.EnvironmentAccessor? session = null, IPermissions? permissions = null, ILogger<WizardRunner>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>
    /// A new state: the class's C# defaults, the values in <paramref name="defaults"/> (what <c>OpenNew</c> requested) and
    /// whatever <c>OnOpenAsync</c> sets. Throws without permission to run the page.
    /// </summary>
    public async Task<TableEntity> OpenAsync(PageMetadata page, IReadOnlyList<ListFilter>? defaults = null, CancellationToken cancellationToken = default)
    {
        Require(page);
        var state = (TableEntity)Activator.CreateInstance(page.Table.ClrType)!;
        PartLinks.ApplyDefaults(state, defaults);
        await RunAsync(page, commit: false, nameof(WizardPage<TableEntity>.OnOpenAsync), (wizard, context) => wizard.OpenAsync(state, context), cancellationToken);
        return state;
    }

    /// <summary>The steps shown for the current state (those whose <c>When</c> is not met are left out).</summary>
    public static IReadOnlyList<WizardStepLayout> Steps(PageMetadata page, TableEntity state)
        => [.. Layout(page).Steps.Where(s => s.IsShown(state))];

    /// <summary>
    /// "Next" on <paramref name="step"/>: its <c>Validate</c>, then <c>OnNextAsync</c> (rolled back). Whatever prevents moving
    /// on surfaces as a <see cref="PlatformException"/> with the message.
    /// </summary>
    public async Task NextAsync(PageMetadata page, WizardStepLayout step, TableEntity state, CancellationToken cancellationToken = default)
    {
        Require(page);
        Check(page, step, state);
        await RunAsync(page, commit: false, nameof(WizardPage<TableEntity>.OnNextAsync), (wizard, context) => wizard.NextAsync(step.Caption, state, context), cancellationToken);
    }

    /// <summary>
    /// "Finish": checks the last step and runs <c>FinishAsync</c> in its transaction. Returns what it requested (messages and
    /// where to go); if it throws, nothing is written and the error surfaces as a <see cref="PlatformException"/>.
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
            // Without CompleteAsync (open and "Next") the scope rolls back when disposed: only "Finish" writes.
            if (commit) await scope.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not PlatformException and not OperationCanceledException && UserErrors.Translate(ex, _logger, $"{page.Caption} · {hook}") is { } translated)
        {
            throw translated;
        }
    }
}
