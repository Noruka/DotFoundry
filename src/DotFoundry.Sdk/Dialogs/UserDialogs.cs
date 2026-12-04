using DotFoundry.Tables;

namespace DotFoundry.Dialogs;

/// <summary>
/// Questions to the user in the middle of code: yes or no, or pick an option. The code waits for the answer and
/// continues. Get it through injection (in an action, a page trigger, a subscriber) or with the static
/// <see cref="Dialog"/> class where there is no injection (a table's <c>OnValidateAsync</c>).
/// </summary>
/// <remarks>
/// Rules:
/// <list type="bullet">
/// <item>With no user present (the API, a job, a webhook) <see cref="GuiAllowed"/> is false and asking throws a
/// <see cref="PlatformException"/> that states the question (<c>DF0204</c>): check <see cref="GuiAllowed"/> first if
/// there is a reasonable default answer.</item>
/// <item>Do not ask after writing to the database inside the transaction (<c>DF0205</c>): the transaction would stay
/// open, with its locks, while the user decides. Ask before saving; in-memory changes to tracked rows do not count until
/// they are saved.</item>
/// <item>With no answer within ten minutes (<c>DotFoundry:Dialogs:Timeout</c>) or with the tab closed, the question
/// counts as cancelled: the action rolls back (<c>DF0206</c>).</item>
/// </list>
/// </remarks>
public interface IUserDialogs
{
    /// <summary>Whether a user is present who can answer.</summary>
    bool GuiAllowed { get; }

    /// <summary>
    /// Asks yes or no. <paramref name="defaultAnswer"/> is the focused button. Escape or closing the dialog means "No".
    /// </summary>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer = true);

    /// <summary>
    /// Picks one of several options. Returns the chosen position (from 0), or null if the user cancels.
    /// <paramref name="defaultOption"/> is the one selected initially.
    /// </summary>
    Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null);

    /// <summary>Picks an enum value (with its translated captions), or null if the user cancels.</summary>
    Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum;
}

/// <summary>
/// The <see cref="IUserDialogs"/> questions without injection, for code that has none (a table's <c>OnValidateAsync</c>,
/// a static method). They use the user of the current execution; outside one, <see cref="GuiAllowed"/> is false.
/// </summary>
public static class Dialog
{
    /// <summary>Provides the dialogs of the current execution; set by the runtime at startup.</summary>
    internal static Func<IUserDialogs?>? Resolver { get; set; }

    private static IUserDialogs Current => Resolver?.Invoke() ?? NoUserDialogs.Instance;

    /// <summary>Whether a user is present who can answer.</summary>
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

/// <summary>Error codes of user dialogs.</summary>
public static class DialogErrors
{
    /// <summary>A question was asked with no user present (the API, a job).</summary>
    public const string NoUser = "DF0204";

    /// <summary>A question was asked after writing to the database inside the transaction.</summary>
    public const string AfterWrite = "DF0205";

    /// <summary>The question got no answer (timeout or closed tab).</summary>
    public const string NoAnswer = "DF0206";
}

/// <summary>No user present: every question throws, stating what was asked.</summary>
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
