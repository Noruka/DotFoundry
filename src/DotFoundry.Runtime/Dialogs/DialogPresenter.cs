using DotFoundry.Dialogs;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Dialogs;

/// <summary>How a question is shown: implemented by the circuit's (Blazor) UI.</summary>
public interface IDialogSurface
{
    /// <summary>Yes or no; false if the user closes the dialog. Canceled with <paramref name="cancellationToken"/>.</summary>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken);

    /// <summary>The chosen position, or null if canceled.</summary>
    Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken);
}

/// <summary>
/// A scope's question presenter: in the Blazor circuit the UI attaches its surface (<see cref="Attach"/>) and then there
/// is a user who answers; in an API request, a job or a test without a surface there is none
/// (<see cref="IUserDialogs.GuiAllowed"/> is false).
/// </summary>
public sealed class DialogPresenter
{
    /// <summary>The attached surface, or null.</summary>
    public IDialogSurface? Surface { get; private set; }

    /// <summary>The UI attaches its surface; disposing the result detaches it.</summary>
    public IDisposable Attach(IDialogSurface surface)
    {
        Surface = surface;
        return new Detach(this, surface);
    }

    private sealed class Detach(DialogPresenter presenter, IDialogSurface surface) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(presenter.Surface, surface)) presenter.Surface = null;
        }
    }
}

/// <summary>
/// User questions during an execution (<see cref="IUserDialogs"/>): applies the rules (no user, after writing, timeout)
/// and passes the question to the presenter's surface.
/// </summary>
public sealed class RuntimeUserDialogs(Data.PlatformDbContext? db, DialogPresenter? presenter, TimeSpan timeout, CancellationToken cancellationToken = default) : IUserDialogs
{
    public bool GuiAllowed => presenter?.Surface is not null;

    public async Task<bool> ConfirmAsync(string question, bool defaultAnswer = true)
    {
        var surface = Check(question);
        return await AskAsync(question, token => surface.ConfirmAsync(question, defaultAnswer, token));
    }

    public async Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null)
    {
        if (options.Count == 0) throw new ArgumentException("A menu needs at least one option.", nameof(options));
        var question = instruction ?? string.Join(", ", options);
        var surface = Check(question);
        return await AskAsync(question, token => surface.MenuAsync(options, Math.Clamp(defaultOption, 0, options.Count - 1), instruction, token));
    }

    public async Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum
    {
        var values = Enum.GetValues<TEnum>();
        var captions = values.Select(v => Caption(v)).ToList();
        var chosen = await StrMenuAsync(captions, defaultValue is { } d ? Math.Max(0, Array.IndexOf(values, d)) : 0, instruction);
        return chosen is { } index ? values[index] : null;
    }

    /// <summary>An enum value's caption: its translated <c>[Caption]</c>, or its name.</summary>
    private static string Caption<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        var member = typeof(TEnum).GetField(value.ToString());
        var caption = member is null ? null : System.Reflection.CustomAttributeExtensions.GetCustomAttribute<CaptionAttribute>(member);
        return caption is null ? value.ToString() : Of(typeof(TEnum).Assembly, caption.Key);
    }

    private IDialogSurface Check(string question)
    {
        if (presenter?.Surface is not { } surface)
            throw NoUserDialogs.Fail(question);
        if (db?.WroteInTransaction == true)
            throw new PlatformException(T("Ask before saving: the question '{0}' comes after changes were written to the database, which would stay locked while the user decides. ({1})", question, DialogErrors.AfterWrite));
        return surface;
    }

    private async Task<TAnswer> AskAsync<TAnswer>(string question, Func<CancellationToken, Task<TAnswer>> ask)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            return await ask(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PlatformException(T("The question '{0}' was not answered, so nothing was done. ({1})", question, DialogErrors.NoAnswer));
        }
    }
}
