using Microsoft.AspNetCore.Components;

namespace DotFoundry.UI.Shared;

/// <summary>
/// A container whose content unmounts only after its closing transition has run: opening mounts the content at once,
/// closing keeps it for <see cref="DurationMs"/>, because Blazor does not expose <c>transitionend</c>. A closed
/// container therefore holds no content, so it stops querying data.
/// </summary>
public abstract class ExitTransitionBase : ComponentBase, IDisposable
{
    /// <summary>Length of the transition, which the CSS classes of the derived component must match.</summary>
    protected const int DurationMs = 300;

    private CancellationTokenSource? _unmount;

    [Parameter] public bool Open { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>Whether the content is on the page: open, or still closing.</summary>
    protected bool Mounted { get; private set; }

    protected override void OnParametersSet()
    {
        if (Open)
        {
            _unmount?.Cancel();
            _unmount = null;
            Mounted = true;
        }
        else if (Mounted && _unmount is null)
        {
            _unmount = new CancellationTokenSource();
            _ = UnmountLaterAsync(_unmount.Token);
        }
    }

    private async Task UnmountLaterAsync(CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(DurationMs + 50, cancellation);
            await InvokeAsync(Unmount);
        }
        catch (OperationCanceledException) { }
    }

    private void Unmount()
    {
        if (Open || !Mounted) return;
        _unmount = null;
        Mounted = false;
        StateHasChanged();
    }

    public void Dispose()
    {
        _unmount?.Cancel();
        GC.SuppressFinalize(this);
    }
}
