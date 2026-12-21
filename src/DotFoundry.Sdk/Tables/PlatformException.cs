namespace DotFoundry.Tables;

/// <summary>
/// Business error that the UI shows to the user without logging an exception. It may carry a <see cref="UserError"/>:
/// the record and field it is about and the actions that help fix it (<c>throw new PlatformException(error)</c>).
/// </summary>
public class PlatformException : Exception
{
    /// <summary>An error with only its text.</summary>
    public PlatformException(string message) : base(message) => Error = new UserError(message);

    /// <summary>An error with its record, field and actions; the message is <see cref="UserError.Message"/>.</summary>
    public PlatformException(UserError error) : base((error ?? throw new ArgumentNullException(nameof(error))).Message) => Error = error;

    /// <summary>What the error is about and how to fix it; for an error built from a text, only that text.</summary>
    public UserError Error { get; }

    /// <summary>
    /// Every error this exception reports: the ones collected by <see cref="IDataContext.CollectErrorsAsync"/> for a
    /// <see cref="CollectedErrorsException"/>, otherwise only <see cref="Error"/>.
    /// </summary>
    public virtual IReadOnlyList<UserError> Errors => [Error];
}

/// <summary>A value rejected for a field (a rule of <see cref="IValidations{TEntity}"/>, a field property); the UI shows it next to the field.</summary>
public sealed class FieldValidationException : PlatformException
{
    public FieldValidationException(string fieldName, string message) : base(new UserError(message) { Field = fieldName }) => FieldName = fieldName;

    /// <summary>An error on a field with its record and actions; <see cref="UserError.Field"/> is required.</summary>
    public FieldValidationException(UserError error) : base(error)
        => FieldName = error.Field ?? throw new ArgumentException("A field validation error names its field.", nameof(error));

    /// <summary>The field's property name.</summary>
    public string FieldName { get; }
}

/// <summary>
/// The errors reported while collecting (<see cref="IDataContext.CollectErrorsAsync"/>,
/// <c>[PageAction(CollectErrors = true)]</c>, posting a worksheet), thrown when the collecting run ends: the work is rolled
/// back and the UI lists every error, each with its actions. The API returns them in the <c>details</c> of its error.
/// </summary>
public sealed class CollectedErrorsException : PlatformException
{
    private readonly IReadOnlyList<UserError> _errors;

    public CollectedErrorsException(IReadOnlyList<UserError> errors) : base(Summary(errors)) => _errors = errors;

    /// <summary>The errors, in the order they were reported.</summary>
    public override IReadOnlyList<UserError> Errors => _errors;

    private static string Summary(IReadOnlyList<UserError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0) throw new ArgumentException("There are no errors to report.", nameof(errors));
        return errors.Count == 1
            ? errors[0].Message
            : Globalization.Translations.T("{0} errors were found and nothing was saved. The first one: {1}", errors.Count, errors[0].Message) + $" ({UserErrorCodes.Collected})";
    }
}

/// <summary>The <c>DF</c> codes of errors for the user (<see cref="UserError"/>, collecting errors and their fixes).</summary>
public static class UserErrorCodes
{
    /// <summary>A collecting run ended with several errors; nothing was saved (<see cref="CollectedErrorsException"/>).</summary>
    public const string Collected = "DF0560";

    /// <summary>An error's action can no longer run: its page or fix is not installed, or its record no longer exists.</summary>
    public const string ActionUnavailable = "DF0561";
}
