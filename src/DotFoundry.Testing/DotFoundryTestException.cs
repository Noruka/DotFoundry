namespace DotFoundry.Testing;

/// <summary>
/// The test kit's error codes (<c>DF0300</c>–<c>DF0309</c>, and <c>DF0562</c>). They are not model errors: they say the test asks for
/// something the page or the environment does not allow, and what to fix. Catalog in <c>docs/errors.md</c>.
/// </summary>
public static class DotFoundryTestErrors
{
    /// <summary>
    /// No database: neither <c>DOTFOUNDRY_TEST_PG</c> nor <see cref="DotFoundryTestOptions.ConnectionString"/>.
    /// </summary>
    public const string DatabaseUnavailable = "DF0300";

    /// <summary>The extension does not compile as a model or its package does not validate.</summary>
    public const string ExtensionInvalid = "DF0301";

    /// <summary>The extension depends on another one that was not added to the test environment.</summary>
    public const string DependencyMissing = "DF0302";

    /// <summary>
    /// The class is not a page of the installed model, or not of the type being opened (a card opened as a list).
    /// </summary>
    public const string PageUnknown = "DF0303";

    /// <summary>The field is not on the page, or is hidden (Visible) for the row.</summary>
    public const string FieldNotOnPage = "DF0304";

    /// <summary>
    /// The user could not edit the field: FlowField, read-only, key of an already inserted row, or Editable.
    /// </summary>
    public const string FieldNotEditable = "DF0305";

    /// <summary>The action does not exist on the page, or is hidden or disabled for the current rows.</summary>
    public const string ActionUnavailable = "DF0306";

    /// <summary>The session has no permission for the action, the page or the table.</summary>
    public const string ActionDenied = "DF0307";

    /// <summary>The action asks for options (its dialog) and the test did not provide them.</summary>
    public const string ActionOptionsMissing = "DF0308";

    /// <summary>The row does not exist or the page's filters hide it.</summary>
    public const string RecordNotFound = "DF0309";

    /// <summary>An action run with <c>InvokeFailingAsync</c> succeeded (the range of collected errors, <c>DF0560</c>–<c>DF0569</c>).</summary>
    public const string ActionDidNotFail = "DF0562";
}

/// <summary>
/// A test error with its <c>DF</c> code (<see cref="DotFoundryTestErrors"/>); the message says what to fix.
/// </summary>
public sealed class DotFoundryTestException(string code, string message) : Exception($"{code}: {message}")
{
    public string Code { get; } = code;
}
