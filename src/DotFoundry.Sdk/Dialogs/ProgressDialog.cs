using DotFoundry.Tables;

namespace DotFoundry.Dialogs;

/// <summary>
/// A progress window opened from code (<see cref="IUserDialogs.OpenProgress"/>): a title, a bar when the total is known,
/// a line of text and a Cancel button, shown over the page while a long process runs. Close it with <c>using</c>; the
/// runtime also closes it when the action, trigger or job that opened it ends.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>It asks nothing, so it can be opened and updated after writing to the database.</item>
/// <item>With no user present (the API, a job) it shows nothing and every call still works: the same code runs
/// everywhere.</item>
/// <item>When the user presses Cancel, the next <see cref="Update(string?)"/>, <see cref="Update(int, string?)"/>,
/// <see cref="Increment"/> or <see cref="ThrowIfCancelled"/> throws a <see cref="PlatformException"/> (<c>DF0644</c>), which
/// rolls back the work, as any error does. Code that wants to stop on its own terms checks
/// <see cref="IsCancelled"/> or passes <see cref="CancellationToken"/> on.</item>
/// <item>The window shows the latest values a few times per second: updating on every row costs nothing extra. The page
/// only repaints while the code awaits (a query, a save); a loop that never awaits shows its progress at the end.</item>
/// </list>
/// </remarks>
/// <example>
/// <code>
/// var orders = await data.Query&lt;SalesOrder&gt;().Where(o =&gt; o.Released).ToListAsync();
/// using var progress = context.OpenProgress("Posting orders", orders.Count);
/// foreach (var order in orders)
/// {
///     progress.Increment(order.No);
///     await PostAsync(order);
/// }
/// </code>
/// </example>
public interface IProgressDialog : IDisposable
{
    /// <summary>The title shown on the window.</summary>
    string Title { get; }

    /// <summary>How many steps there are; 0 when unknown (the window shows no percentage).</summary>
    int Total { get; }

    /// <summary>The current step.</summary>
    int Current { get; }

    /// <summary>The line of text under the bar.</summary>
    string? Text { get; }

    /// <summary>Whether the user pressed Cancel.</summary>
    bool IsCancelled { get; }

    /// <summary>Cancelled when the user presses Cancel, to pass on to code that accepts one.</summary>
    CancellationToken CancellationToken { get; }

    /// <summary>Changes the line of text, keeping the step. Throws <c>DF0644</c> if the user cancelled.</summary>
    void Update(string? text);

    /// <summary>Moves to step <paramref name="current"/> and, if given, changes the text. Throws <c>DF0644</c> if the user cancelled.</summary>
    void Update(int current, string? text = null);

    /// <summary>Moves one step forward and, if given, changes the text. Throws <c>DF0644</c> if the user cancelled.</summary>
    void Increment(string? text = null);

    /// <summary>Throws <c>DF0644</c> if the user cancelled; otherwise does nothing.</summary>
    void ThrowIfCancelled();
}

/// <summary>
/// The state behind an <see cref="IProgressDialog"/>: the values code writes and the window reads. The runtime shows it;
/// with no user present it is simply never shown.
/// </summary>
public sealed class ProgressDialog : IProgressDialog
{
    private readonly CancellationTokenSource _cancel = new();
    private int _current;
    private string? _text;
    private int _closed;

    /// <summary>A progress window with that title and total (0 when the number of steps is unknown).</summary>
    public ProgressDialog(string title, int total = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        Title = title;
        Total = total;
    }

    public string Title { get; }

    public int Total { get; }

    public int Current => Volatile.Read(ref _current);

    public string? Text => Volatile.Read(ref _text);

    public bool IsCancelled => _cancel.IsCancellationRequested;

    public CancellationToken CancellationToken => _cancel.Token;

    /// <summary>Whether it was closed (disposed).</summary>
    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    /// <summary>Raised after every change, from the thread of the code that made it.</summary>
    public event Action? Changed;

    /// <summary>Raised once when it closes.</summary>
    public event Action? Closed;

    public void Update(string? text)
    {
        ThrowIfCancelled();
        Volatile.Write(ref _text, text);
        Changed?.Invoke();
    }

    public void Update(int current, string? text = null)
    {
        ThrowIfCancelled();
        Volatile.Write(ref _current, Math.Max(0, current));
        if (text is not null) Volatile.Write(ref _text, text);
        Changed?.Invoke();
    }

    public void Increment(string? text = null) => Update(Current + 1, text);

    public void ThrowIfCancelled()
    {
        if (IsCancelled)
            throw new PlatformException(Globalization.Translations.T("{0} was cancelled by the user.", Title) + $" ({DialogErrors.ProgressCancelled})");
    }

    /// <summary>The user pressed Cancel: called by the window.</summary>
    public void Cancel()
    {
        if (IsClosed) return;
        try { _cancel.Cancel(); }
        catch (ObjectDisposedException) { }
        Changed?.Invoke();
    }

    /// <summary>Closes the window. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        Closed?.Invoke();
    }
}
