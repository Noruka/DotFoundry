using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// An error for the user with what it is about and how to fix it: the record and field, a longer explanation and the
/// actions the UI offers next to it (open the record, open a page, run a fix). Thrown with
/// <c>throw new PlatformException(error)</c> or reported with <see cref="ErrorCollector.Report(UserError)"/>.
/// </summary>
/// <example>
/// <code>
/// ErrorCollector.Report(UserError.For(line, l => l.Hours, noHours)
///     .WithAction(ErrorAction.ShowRecord())
///     .WithAction(ErrorAction.Fix&lt;DeleteJournalLine&gt;(deleteLine)));
/// </code>
/// </example>
public sealed class UserError
{
    public UserError(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Message = message;
    }

    /// <summary>The text the user sees, already translated.</summary>
    public string Message { get; }

    /// <summary>A longer explanation shown under the message, or null.</summary>
    public string? Detail { get; init; }

    /// <summary>The record the error is about, or null. <see cref="ErrorAction.ShowRecord"/> opens it.</summary>
    public TableEntity? Record { get; init; }

    /// <summary>
    /// The field the error is about, or null: its property name (<c>Class.Property</c> for a field added by a table
    /// extension). The card shows the error next to it.
    /// </summary>
    public string? Field { get; init; }

    /// <summary>Values a fix needs (<see cref="ErrorFixContext.Error"/>): plain text, never shown to the user.</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = new Dictionary<string, string>();

    /// <summary>The actions offered next to the error, in order.</summary>
    public IReadOnlyList<ErrorAction> Actions { get; init; } = [];

    /// <summary>An error about <paramref name="record"/>.</summary>
    public static UserError For(TableEntity record, string message) => new(message) { Record = record ?? throw new ArgumentNullException(nameof(record)) };

    /// <summary>An error about a field of <paramref name="record"/> (<c>l =&gt; l.Hours</c>).</summary>
    public static UserError For<TEntity, TValue>(TEntity record, Expression<Func<TEntity, TValue>> field, string message) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(field);
        var body = field.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : field.Body;
        if (body is not MemberExpression { Member: PropertyInfo property })
            throw new ArgumentException($"'{field}' is not a field: use x => x.Field.", nameof(field));
        return new(message) { Record = record ?? throw new ArgumentNullException(nameof(record)), Field = property.Name };
    }

    /// <summary>A copy with <paramref name="action"/> added after the current actions.</summary>
    public UserError WithAction(ErrorAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new(Message) { Detail = Detail, Record = Record, Field = Field, Data = Data, Actions = [.. Actions, action] };
    }

    /// <summary>A copy with <paramref name="detail"/> as its explanation.</summary>
    public UserError WithDetail(string detail) => new(Message) { Detail = detail, Record = Record, Field = Field, Data = Data, Actions = Actions };

    /// <summary>A copy with <paramref name="key"/> set to <paramref name="value"/> in <see cref="Data"/>.</summary>
    public UserError WithData(string key, string value)
        => new(Message) { Detail = Detail, Record = Record, Field = Field, Data = new Dictionary<string, string>(Data) { [key] = value }, Actions = Actions };

    public override string ToString() => Message;
}

/// <summary>An action the UI offers next to an error (<see cref="UserError.Actions"/>): a button with its caption.</summary>
public abstract class ErrorAction
{
    private protected ErrorAction(string caption)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caption);
        Caption = caption;
    }

    /// <summary>The button text, already translated.</summary>
    public string Caption { get; }

    /// <summary>Opens the error's <see cref="UserError.Record"/> on its card.</summary>
    public static ErrorAction ShowRecord(string? caption = null) => new ShowRecordErrorAction(caption ?? Globalization.Translations.T("Show record"));

    /// <summary>Opens <typeparamref name="TPage"/>, a list with <paramref name="filters"/> (field → filter) or a card.</summary>
    public static ErrorAction OpenPage<TPage>(string caption, IReadOnlyDictionary<string, string>? filters = null) where TPage : PageDefinition
        => new OpenPageErrorAction(caption, typeof(TPage), filters);

    /// <summary>
    /// Runs <typeparamref name="TFix"/> when the user asks for it: in its own transaction, with the user's permissions,
    /// after the failed work was rolled back.
    /// </summary>
    public static ErrorAction Fix<TFix>(string caption) where TFix : IErrorFix => new FixErrorAction(caption, typeof(TFix));
}

/// <summary>Opens the error's record (<see cref="ErrorAction.ShowRecord"/>).</summary>
public sealed class ShowRecordErrorAction : ErrorAction
{
    internal ShowRecordErrorAction(string caption) : base(caption) { }
}

/// <summary>Opens a page (<see cref="ErrorAction.OpenPage{TPage}"/>).</summary>
public sealed class OpenPageErrorAction : ErrorAction
{
    internal OpenPageErrorAction(string caption, Type pageType, IReadOnlyDictionary<string, string>? filters) : base(caption)
    {
        PageType = pageType;
        Filters = filters;
    }

    public Type PageType { get; }
    public IReadOnlyDictionary<string, string>? Filters { get; }
}

/// <summary>Runs a fix (<see cref="ErrorAction.Fix{TFix}"/>).</summary>
public sealed class FixErrorAction : ErrorAction
{
    internal FixErrorAction(string caption, Type fixType) : base(caption) => FixType = fixType;

    /// <summary>The <see cref="IErrorFix"/> class.</summary>
    public Type FixType { get; }
}

/// <summary>
/// A fix for an error (<see cref="ErrorAction.Fix{TFix}"/>): created through dependency injection like a service and run
/// when the user presses its button, in its own unit of work and with the user's permissions plus the indirect ones the
/// class declares. If it throws, nothing it did is saved and the user sees the error.
/// </summary>
public interface IErrorFix
{
    Task FixAsync(ErrorFixContext context);
}

/// <summary>What a fix receives: the error, the data of its unit of work and the error's record read again there.</summary>
public abstract class ErrorFixContext
{
    /// <summary>The error being fixed, with its <see cref="UserError.Data"/>.</summary>
    public abstract UserError Error { get; }

    /// <summary>Queries and changes inside the fix's transaction.</summary>
    public abstract IDataContext Data { get; }

    public abstract CancellationToken CancellationToken { get; }

    /// <summary>The error's record read again and tracked in the fix's unit of work; null if it has none or it no longer exists.</summary>
    public abstract Task<TableEntity?> RecordAsync();

    /// <summary><see cref="RecordAsync()"/> as <typeparamref name="TEntity"/>.</summary>
    public async Task<TEntity?> RecordAsync<TEntity>() where TEntity : TableEntity => (TEntity?)await RecordAsync();
}

/// <summary>
/// Reports errors without stopping while a run collects them (<see cref="IDataContext.CollectErrorsAsync"/>,
/// <c>[PageAction(CollectErrors = true)]</c>, posting a worksheet): <see cref="Report(UserError)"/> and
/// <see cref="TableEntity.TestField{T}(T, string)"/> note the error and return, and when the run ends it is rolled back with
/// all of them. Outside a collecting run they throw as usual, so the same code works both ways.
/// </summary>
public static class ErrorCollector
{
    private static readonly AsyncLocal<List<UserError>?> Collected = new();

    /// <summary>Whether the current run collects errors.</summary>
    public static bool IsCollecting => Collected.Value is not null;

    /// <summary>How many errors the current run has collected so far (0 when not collecting).</summary>
    public static int Count => Collected.Value?.Count ?? 0;

    /// <summary>
    /// While collecting, notes <paramref name="error"/> and returns; otherwise throws it as a
    /// <see cref="PlatformException"/> (a <see cref="FieldValidationException"/> if it names a field).
    /// </summary>
    public static void Report(UserError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (Collected.Value is { } errors) errors.Add(error);
        else throw error.Field is null ? new PlatformException(error) : new FieldValidationException(error);
    }

    /// <summary><see cref="Report(UserError)"/> with only a text.</summary>
    public static void Report(string message) => Report(new UserError(message));

    /// <summary>
    /// Runs <paramref name="work"/> collecting errors. A <see cref="PlatformException"/> that escapes it ends the run and is
    /// collected too. When it ends with errors, throws <see cref="CollectedErrorsException"/> with all of them (or the
    /// escaped exception as is if nothing else was collected). Inside another collecting run it only runs
    /// <paramref name="work"/>: the errors go to the outer run. Other exceptions (a database failure, a cancellation)
    /// propagate at once. To go on after a line that throws, run the line with <see cref="IDataContext.TryRunAsync"/> and
    /// report its error.
    /// </summary>
    public static async Task CollectAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Collected.Value is not null)
        {
            await work();
            return;
        }
        var errors = new List<UserError>();
        Collected.Value = errors;
        PlatformException? escaped = null;
        try
        {
            await work();
        }
        catch (PlatformException ex)
        {
            escaped = ex;
        }
        finally
        {
            Collected.Value = null;
        }
        if (escaped is not null)
        {
            if (errors.Count == 0) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(escaped);
            errors.AddRange(escaped.Errors);
        }
        if (errors.Count > 0) throw new CollectedErrorsException(errors);
    }
}
