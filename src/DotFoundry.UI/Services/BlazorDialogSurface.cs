using BlazorBlueprint.Components;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Dialogs;
using DotFoundry.Tables;
using DotFoundry.UI.Pages;
using DotFoundry.UI.Shared;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// Code-initiated questions in the circuit: shown with <see cref="QuestionDialog"/>, <see cref="LookupDialog"/> and
/// <see cref="ModalCardDialog"/> through <see cref="DialogService"/>, on the renderer thread. The layout hooks it up when mounted; when the circuit closes
/// (tab closed) pending questions are cancelled, and the code that asked is rolled back.
/// </summary>
public sealed class BlazorDialogSurface(DialogService dialogs, Func<Func<Task>, Task> invoke) : IDialogSurface, IDisposable
{
    private readonly CancellationTokenSource _closed = new();

    public async Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken)
    {
        var result = await ShowAsync(question, new Dictionary<string, object?> { [nameof(QuestionDialog.DefaultAnswer)] = defaultAnswer }, cancellationToken);
        return result is { Cancelled: false } && result.GetData<bool>();
    }

    public async Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken)
    {
        var result = await ShowAsync(instruction ?? T("Choose an option"), new Dictionary<string, object?>
        {
            [nameof(QuestionDialog.Options)] = options,
            [nameof(QuestionDialog.DefaultOption)] = defaultOption,
        }, cancellationToken);
        return result is { Cancelled: false } ? result.GetData<int>() : null;
    }

    public async Task<IReadOnlyList<Guid>?> PickAsync(PageMetadata page, IReadOnlyList<ListFilter> filters, bool many, CancellationToken cancellationToken)
    {
        var result = await ShowAsync<LookupDialog>(T("Select {0}", page.Table.Caption.ToLowerInvariant()), new Dictionary<string, object?>
        {
            [nameof(LookupDialog.Page)] = page,
            [nameof(LookupDialog.FixedFilters)] = filters,
            [nameof(LookupDialog.Many)] = many,
        }, DialogSize.ExtraLarge, cancellationToken);
        return result is not { Cancelled: false } ? null
            : many ? [.. result.GetData<IReadOnlyList<TableEntity>>()?.Select(row => row.SystemId) ?? []]
            : result.GetData<TableEntity>() is { } row ? [row.SystemId] : null;
    }

    public async Task<IReadOnlyList<Guid>?> PickTemporaryAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, bool many, CancellationToken cancellationToken)
    {
        var result = await ShowAsync<LookupDialog>(T("Select {0}", page.Table.Caption.ToLowerInvariant()), new Dictionary<string, object?>
        {
            [nameof(LookupDialog.Page)] = page,
            [nameof(LookupDialog.TemporaryRows)] = rows,
            [nameof(LookupDialog.Many)] = many,
        }, DialogSize.ExtraLarge, cancellationToken);
        return result is not { Cancelled: false } ? null
            : many ? [.. result.GetData<IReadOnlyList<TableEntity>>()?.Select(row => row.SystemId) ?? []]
            : result.GetData<TableEntity>() is { } row ? [row.SystemId] : null;
    }

    /// <summary>How long a progress window waits before showing: work that ends sooner never flashes it.</summary>
    public static TimeSpan ProgressDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    public void ShowProgress(DotFoundry.Dialogs.ProgressDialog progress)
    {
        _ = ShowProgressAsync();

        async Task ShowProgressAsync()
        {
            try
            {
                await Task.Delay(ProgressDelay, _closed.Token);
                if (progress.IsClosed) return;
                await invoke(() =>
                {
                    if (!progress.IsClosed)
                        _ = dialogs.OpenAsync<ProgressWindow>(new Dictionary<string, object?> { [nameof(ProgressWindow.Progress)] = progress },
                            new DialogOpenOptions { Title = progress.Title, ShowClose = false, PreventClose = true, Size = DialogSize.Default }.WithExit());
                    return Task.CompletedTask;
                });
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // The circuit closed: there is no page to show it on.
            }
        }
    }

    public async Task<bool> RunModalAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken)
    {
        var result = await ShowAsync<ModalCardDialog>(page.Caption, new Dictionary<string, object?>
        {
            [nameof(ModalCardDialog.Page)] = page,
            [nameof(ModalCardDialog.SystemId)] = systemId,
        }, DialogSize.Large, cancellationToken);
        return result is { Cancelled: false } && result.GetData<bool>();
    }

    private Task<DialogResult?> ShowAsync(string title, Dictionary<string, object?> parameters, CancellationToken cancellationToken)
        => ShowAsync<QuestionDialog>(title, parameters, null, cancellationToken);

    private async Task<DialogResult?> ShowAsync<TDialog>(string title, Dictionary<string, object?> parameters, DialogSize? size, CancellationToken cancellationToken)
        where TDialog : Microsoft.AspNetCore.Components.IComponent
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        var answered = new TaskCompletionSource<DialogResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await invoke(() =>
        {
            _ = OpenAsync();
            return Task.CompletedTask;

            async Task OpenAsync()
            {
                var options = (size is { } wide ? new DialogOpenOptions { Title = title, Size = wide } : new DialogOpenOptions { Title = title }).WithExit();
                try { answered.TrySetResult(await dialogs.OpenAsync<TDialog>(parameters, options)); }
                catch (Exception ex) { answered.TrySetException(ex); }
            }
        });
        await using (linked.Token.Register(() => answered.TrySetCanceled(linked.Token)))
            return await answered.Task;
    }

    public void Dispose()
    {
        _closed.Cancel();
        _closed.Dispose();
    }
}
