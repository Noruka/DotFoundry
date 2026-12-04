using DotFoundry.Dialogs;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Dialogs;

/// <summary>Cómo se enseña una pregunta: lo implementa la interfaz (Blazor) del circuito.</summary>
public interface IDialogSurface
{
    /// <summary>Sí o no; false si el usuario cierra el diálogo. Se cancela con <paramref name="cancellationToken"/>.</summary>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken);

    /// <summary>La posición elegida o null si cancela.</summary>
    Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken);
}

/// <summary>
/// El presentador de preguntas de un ámbito (03/12/2026): en el circuito de Blazor la interfaz le engancha su superficie
/// (<see cref="Attach"/>) y entonces hay un usuario que contesta; en una petición de la API, un job o una prueba sin
/// superficie no lo hay (<see cref="IUserDialogs.GuiAllowed"/> false).
/// </summary>
public sealed class DialogPresenter
{
    /// <summary>La superficie enganchada, o null.</summary>
    public IDialogSurface? Surface { get; private set; }

    /// <summary>La interfaz engancha su superficie; se suelta con <c>Dispose</c> del resultado.</summary>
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
/// Las preguntas al usuario de una ejecución (<see cref="IUserDialogs"/>): aplica las reglas (sin usuario, después de escribir,
/// tiempo máximo) y pasa la pregunta a la superficie del presentador.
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

    /// <summary>El caption de un valor de enumerado: su <c>[Caption]</c> traducido, o su nombre.</summary>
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
