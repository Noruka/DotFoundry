using DotFoundry.Pages;
using DotFoundry.Runtime.Actions;

namespace DotFoundry.Testing;

/// <summary>
/// What an action produced, as <c>ActionContext</c> collects it: notifications (<c>Message</c>), dialogs (<c>Show</c>),
/// pages it asked to open (<c>Open</c>, <c>OpenFiltered</c>, <c>OpenNew</c>), a download and a link.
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
    /// Opens the <typeparamref name="TPage"/> page the action requested, as the UI would: a row's card, a new card with
    /// its values or a list with its filters. Fails with DF0303 if the action did not request that page.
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
