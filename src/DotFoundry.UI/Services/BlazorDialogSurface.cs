using BlazorBlueprint.Components;
using DotFoundry.Runtime.Dialogs;
using DotFoundry.UI.Shared;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// Code-initiated questions in the circuit: shown with <see cref="QuestionDialog"/> through
/// <see cref="DialogService"/>, on the renderer thread. The layout hooks it up when mounted; when the circuit closes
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

    private async Task<DialogResult?> ShowAsync(string title, Dictionary<string, object?> parameters, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        var answered = new TaskCompletionSource<DialogResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await invoke(() =>
        {
            _ = OpenAsync();
            return Task.CompletedTask;

            async Task OpenAsync()
            {
                try { answered.TrySetResult(await dialogs.OpenAsync<QuestionDialog>(parameters, new DialogOpenOptions { Title = title })); }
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
