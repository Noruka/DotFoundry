using DotFoundry.Pages;
using DotFoundry.Runtime.Actions;

namespace DotFoundry.Testing;

/// <summary>
/// Lo que dejó una acción, tal como lo recoge <c>ActionContext</c>: avisos (<c>Message</c>), diálogos (<c>Show</c>),
/// páginas que pidió abrir (<c>Open</c>, <c>OpenFiltered</c>, <c>OpenNew</c>), una descarga y un enlace.
/// </summary>
public sealed class TestActionResult
{
    private readonly TestSession _session;

    internal TestActionResult(TestSession session, ActionOutcome outcome)
    {
        _session = session;
        Messages = outcome.Messages;
        Dialogs = outcome.Dialogs;
        Opens = outcome.Opens;
        Download = outcome.Download;
        Link = outcome.Link;
    }

    public IReadOnlyList<string> Messages { get; }
    public IReadOnlyList<ActionDialog> Dialogs { get; }
    public IReadOnlyList<PageOpenRequest> Opens { get; }
    public ActionFile? Download { get; }
    public string? Link { get; }

    /// <summary>
    /// Abre la página <typeparamref name="TPage"/> que pidió la acción, como haría la interfaz: la ficha de una fila, una
    /// ficha nueva con sus valores o una lista con sus filtros. Falla con DF0303 si la acción no pidió esa página.
    /// </summary>
    public async Task<TestPage<TPage>> OpenAsync<TPage>(CancellationToken cancellationToken = default) where TPage : PageDefinition
    {
        var request = Opens.LastOrDefault(o => o.PageType == typeof(TPage))
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown,
                $"The action did not open '{typeof(TPage).Name}'. Opened: {(Opens.Count == 0 ? "nothing" : string.Join(", ", Opens.Select(o => o.PageType.Name)))}.");
        var page = _session.Model.FindPage(typeof(TPage).FullName!);
        if (page?.Kind == PageKind.Card)
            return request.SystemId is { } id
                ? await _session.OpenCardAsync<TPage>(id, cancellationToken)
                : await _session.OpenNewAsync<TPage>(request.Defaults, cancellationToken);
        return await _session.OpenListAsync<TPage>([.. (request.Filters ?? new Dictionary<string, string>()).Select(f => $"{f.Key}={f.Value}")]);
    }
}
