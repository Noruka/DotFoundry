using DotFoundry.Tables;

namespace DotFoundry.Dialogs;

/// <summary>
/// Preguntas al usuario a mitad del código (03/12/2026, punto 4.4 del repaso): sí o no, o elegir una opción. El código espera
/// la respuesta y sigue. Se pide por inyección (en una acción, un trigger de página, un suscriptor) o con la clase estática
/// <see cref="Dialog"/> donde no hay inyección (<c>OnValidateAsync</c> de una tabla).
/// </summary>
/// <remarks>
/// Reglas:
/// <list type="bullet">
/// <item>Sin usuario delante (la API, un job, un webhook) <see cref="GuiAllowed"/> es false y preguntar lanza una
/// <see cref="PlatformException"/> que dice qué se preguntaba (<c>DF0204</c>): mira <see cref="GuiAllowed"/> antes si hay una
/// respuesta razonable por defecto.</item>
/// <item>No se pregunta después de escribir en la base de datos dentro de la transacción (<c>DF0205</c>): la transacción
/// quedaría abierta, con sus bloqueos, mientras el usuario decide. Pregunta antes de guardar; los cambios en memoria de
/// filas rastreadas no cuentan hasta que se guardan.</item>
/// <item>Sin respuesta en diez minutos (<c>DotFoundry:Dialogs:Timeout</c>) o con la pestaña cerrada, la pregunta se da por
/// cancelada: la acción se revierte (<c>DF0206</c>).</item>
/// </list>
/// </remarks>
public interface IUserDialogs
{
    /// <summary>Si hay un usuario delante que pueda contestar.</summary>
    bool GuiAllowed { get; }

    /// <summary>
    /// Pregunta sí o no. <paramref name="defaultAnswer"/> es el botón con el foco. Escape o cerrar el diálogo es «No».
    /// </summary>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer = true);

    /// <summary>
    /// Elegir una de varias opciones. Devuelve la posición elegida (desde 0), o null si el usuario cancela.
    /// <paramref name="defaultOption"/> es la que sale marcada.
    /// </summary>
    Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null);

    /// <summary>Elegir un valor de un enumerado (con sus captions traducidos), o null si el usuario cancela.</summary>
    Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum;
}

/// <summary>
/// Las preguntas de <see cref="IUserDialogs"/> sin inyección, para el código que no la tiene (<c>OnValidateAsync</c> de una
/// tabla, un método estático). Usan el usuario de la ejecución en curso; fuera de una, <see cref="GuiAllowed"/> es false.
/// </summary>
public static class Dialog
{
    /// <summary>Quien da las preguntas de la ejecución en curso; lo fija el runtime al arrancar.</summary>
    internal static Func<IUserDialogs?>? Resolver { get; set; }

    private static IUserDialogs Current => Resolver?.Invoke() ?? NoUserDialogs.Instance;

    /// <summary>Si hay un usuario delante que pueda contestar.</summary>
    public static bool GuiAllowed => Current.GuiAllowed;

    /// <inheritdoc cref="IUserDialogs.ConfirmAsync"/>
    public static Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => Current.ConfirmAsync(question, defaultAnswer);

    /// <inheritdoc cref="IUserDialogs.StrMenuAsync(IReadOnlyList{string}, int, string?)"/>
    public static Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null)
        => Current.StrMenuAsync(options, defaultOption, instruction);

    /// <inheritdoc cref="IUserDialogs.StrMenuAsync{TEnum}(string?, TEnum?)"/>
    public static Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum
        => Current.StrMenuAsync(instruction, defaultValue);
}

/// <summary>Los códigos de error de las preguntas al usuario.</summary>
public static class DialogErrors
{
    /// <summary>Se pregunta sin un usuario delante (la API, un job).</summary>
    public const string NoUser = "DF0204";

    /// <summary>Se pregunta después de escribir en la base de datos dentro de la transacción.</summary>
    public const string AfterWrite = "DF0205";

    /// <summary>La pregunta quedó sin respuesta (tiempo agotado o pestaña cerrada).</summary>
    public const string NoAnswer = "DF0206";
}

/// <summary>Sin usuario delante: toda pregunta lanza, diciendo qué se preguntaba.</summary>
internal sealed class NoUserDialogs : IUserDialogs
{
    public static readonly NoUserDialogs Instance = new();

    public bool GuiAllowed => false;

    public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => throw Fail(question);

    public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null)
        => throw Fail(instruction ?? string.Join(", ", options));

    public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum
        => throw Fail(instruction ?? typeof(TEnum).Name);

    internal static PlatformException Fail(string question)
        => new(Globalization.Translations.T("This needs an answer from a user and there is none: {0} ({1})", question, DialogErrors.NoUser));
}
