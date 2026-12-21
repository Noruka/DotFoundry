using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// The table declares its field rules and what happens when a field changes, all in one place:
/// <c>v.RuleFor(x =&gt; x.Seats).GreaterThanOrEqualTo(1)</c>, <c>v.OnChange(x =&gt; x.PlanCode, async (x, data, ct) =&gt; …)</c>.
/// <typeparamref name="TEntity"/> is the table itself (or the table extension, which adds rules to the base table's fields
/// with <see cref="ValidationBuilder{TEntity}.Base{TBase}"/>).
/// <para>
/// When the user changes a field, the rules of that field (and those that declare it with <c>DependsOn</c>) run; if any
/// fails, the field gets its previous value back and every message is shown next to it. If they pass, the field's
/// <c>OnChange</c> reactions run. When a row is saved, from a page, the API or code, every rule of a new row runs, and those
/// of the changed fields of a modified row; all the errors are reported together.
/// </para>
/// </summary>
public interface IValidations<TEntity> where TEntity : TableEntity
{
    static abstract void Validations(ValidationBuilder<TEntity> validations);
}

/// <summary>How much a failed rule matters.</summary>
public enum Severity
{
    /// <summary>The value is rejected: the change is undone and the row is not saved.</summary>
    Error,

    /// <summary>The user is told (a notice at the top of the page) and the value is kept. Saving does not check warnings.</summary>
    Warning,
}

/// <summary>
/// The rules and change reactions of a table (<see cref="IValidations{TEntity}"/>) or of a page
/// (<see cref="IPageValidations{TEntity}"/>). The overloads that receive a <see cref="PageContext"/> are only for pages.
/// </summary>
public sealed class ValidationBuilder<TEntity> where TEntity : TableEntity
{
    private readonly bool _isBase;

    internal ValidationBuilder() : this([], isBase: false) { }

    private ValidationBuilder(List<ValidationDefinition> definitions, bool isBase)
    {
        Definitions = definitions;
        _isBase = isBase;
    }

    internal List<ValidationDefinition> Definitions { get; }

    /// <summary>
    /// The rule of a field: <c>v.RuleFor(x =&gt; x.Email).NotEmpty().EmailAddress()</c>. Its checks run in order and stop at
    /// the first that fails. A field can have several rules.
    /// </summary>
    public RuleBuilder<TEntity, TValue> RuleFor<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        var definition = new ValidationDefinition(ValidationExpressions.Property(field, nameof(field)), typeof(TEntity), _isBase, reaction: null);
        Definitions.Add(definition);
        return new RuleBuilder<TEntity, TValue>(definition);
    }

    /// <summary>
    /// What happens after the user changes the field and its rules pass: <c>v.OnChange(x =&gt; x.Status, x =&gt; { … })</c>.
    /// It can change other fields of the row; throwing <see cref="PlatformException"/> undoes the change.
    /// </summary>
    public ValidationBuilder<TEntity> OnChange<TValue>(Expression<Func<TEntity, TValue>> field, Action<TEntity> reaction)
    {
        ArgumentNullException.ThrowIfNull(reaction);
        return Add(field, (row, _) =>
        {
            reaction((TEntity)row);
            return Task.CompletedTask;
        }, ValidationNeeds.None);
    }

    /// <summary>
    /// <see cref="OnChange{TValue}(Expression{Func{TEntity, TValue}}, Action{TEntity})"/> with access to other tables:
    /// <c>v.OnChange(x =&gt; x.PlanCode, async (x, data, ct) =&gt; x.Price = (await data.GetAsync&lt;Plan&gt;(x.PlanCode)).Price)</c>.
    /// What it writes to other tables is saved with the change.
    /// </summary>
    public ValidationBuilder<TEntity> OnChange<TValue>(Expression<Func<TEntity, TValue>> field, Func<TEntity, IDataContext, CancellationToken, Task> reaction)
    {
        ArgumentNullException.ThrowIfNull(reaction);
        return Add(field, (row, scope) => reaction((TEntity)row, scope.Data, scope.CancellationToken), ValidationNeeds.Data);
    }

    /// <summary>Pages only: a reaction with the page context (messages, questions, data).</summary>
    public ValidationBuilder<TEntity> OnChange<TValue>(Expression<Func<TEntity, TValue>> field, Action<TEntity, PageContext> reaction)
    {
        ArgumentNullException.ThrowIfNull(reaction);
        return Add(field, (row, scope) =>
        {
            reaction((TEntity)row, scope.RequirePage());
            return Task.CompletedTask;
        }, ValidationNeeds.Page);
    }

    /// <summary>Pages only: an asynchronous reaction with the page context (it can ask with <see cref="PageContext.ConfirmAsync"/>).</summary>
    public ValidationBuilder<TEntity> OnChange<TValue>(Expression<Func<TEntity, TValue>> field, Func<TEntity, PageContext, Task> reaction)
    {
        ArgumentNullException.ThrowIfNull(reaction);
        return Add(field, (row, scope) => reaction((TEntity)row, scope.RequirePage()), ValidationNeeds.Page);
    }

    /// <summary>
    /// From a table extension: rules and reactions for fields of the extended table <typeparamref name="TBase"/>
    /// (<c>v.Base&lt;Customer&gt;().RuleFor(x =&gt; x.CreditLimit).LessThanOrEqualTo(50_000)</c>). They are added to the
    /// table's own; an extension cannot remove or replace them.
    /// </summary>
    public ValidationBuilder<TBase> Base<TBase>() where TBase : TableEntity => new(Definitions, isBase: true);

    private ValidationBuilder<TEntity> Add(LambdaExpression field, Func<object, ValidationScope, Task> reaction, ValidationNeeds needs)
    {
        Definitions.Add(new ValidationDefinition(ValidationExpressions.Property(field, nameof(field)), typeof(TEntity), _isBase, reaction) { ReactionNeeds = needs });
        return this;
    }
}

/// <summary>
/// The checks of one field's rule, in the style <c>.NotEmpty().MaximumLength(20).Must(…).WithMessage(…)</c>. Built-in checks
/// other than <c>NotEmpty</c>, <c>NotNull</c> and <c>Empty</c> accept a null value (a nullable field left blank passes);
/// combine them with <c>NotNull</c> to require it.
/// </summary>
public sealed class RuleBuilder<TEntity, TValue> where TEntity : TableEntity
{
    private readonly ValidationDefinition _definition;

    internal RuleBuilder(ValidationDefinition definition) => _definition = definition;

    /// <summary>The field holds a value: not null, not blank text, not <c>0</c>, <c>false</c>, the default date or <see cref="Guid.Empty"/>.</summary>
    public RuleBuilder<TEntity, TValue> NotEmpty()
        => Check(nameof(NotEmpty), v => !TableEntity.IsDefaultValue(v), c => Translations.T("{0} must have a value.", c));

    /// <summary>The field holds its type's default value (null, blank, <c>0</c>…).</summary>
    public RuleBuilder<TEntity, TValue> Empty()
        => Check(nameof(Empty), TableEntity.IsDefaultValue, c => Translations.T("{0} must be empty.", c));

    /// <summary>The field is not null.</summary>
    public RuleBuilder<TEntity, TValue> NotNull()
        => Check(nameof(NotNull), v => v is not null, c => Translations.T("{0} must have a value.", c));

    /// <summary>The field equals <paramref name="value"/>.</summary>
    public RuleBuilder<TEntity, TValue> Equal(TValue value)
        => Check(nameof(Equal), v => v is null || Equals(v, value), c => Translations.T("{0} must be {1}.", c, TableEntity.Display(value)));

    /// <summary>The field does not equal <paramref name="value"/>.</summary>
    public RuleBuilder<TEntity, TValue> NotEqual(TValue value)
        => Check(nameof(NotEqual), v => !Equals(v, value), c => Translations.T("{0} cannot be {1}.", c, TableEntity.Display(value)));

    /// <summary>The field is greater than <paramref name="value"/>.</summary>
    public RuleBuilder<TEntity, TValue> GreaterThan(TValue value)
        => Compare(nameof(GreaterThan), value, r => r > 0, c => Translations.T("{0} must be greater than {1}.", c, TableEntity.Display(value)));

    /// <summary>The field is <paramref name="value"/> or greater.</summary>
    public RuleBuilder<TEntity, TValue> GreaterThanOrEqualTo(TValue value)
        => Compare(nameof(GreaterThanOrEqualTo), value, r => r >= 0, c => Translations.T("{0} must be {1} or more.", c, TableEntity.Display(value)));

    /// <summary>The field is less than <paramref name="value"/>.</summary>
    public RuleBuilder<TEntity, TValue> LessThan(TValue value)
        => Compare(nameof(LessThan), value, r => r < 0, c => Translations.T("{0} must be less than {1}.", c, TableEntity.Display(value)));

    /// <summary>The field is <paramref name="value"/> or less.</summary>
    public RuleBuilder<TEntity, TValue> LessThanOrEqualTo(TValue value)
        => Compare(nameof(LessThanOrEqualTo), value, r => r <= 0, c => Translations.T("{0} must be {1} or less.", c, TableEntity.Display(value)));

    /// <summary>The field is between <paramref name="from"/> and <paramref name="to"/>, both included.</summary>
    public RuleBuilder<TEntity, TValue> InclusiveBetween(TValue from, TValue to)
    {
        var comparer = Comparer<TValue>.Default;
        return Check(nameof(InclusiveBetween), v => v is null || (comparer.Compare((TValue)v, from) >= 0 && comparer.Compare((TValue)v, to) <= 0),
            c => Translations.T("{0} must be between {1} and {2}.", c, TableEntity.Display(from), TableEntity.Display(to)));
    }

    /// <summary>The field is greater than <paramref name="from"/> and less than <paramref name="to"/>.</summary>
    public RuleBuilder<TEntity, TValue> ExclusiveBetween(TValue from, TValue to)
    {
        var comparer = Comparer<TValue>.Default;
        return Check(nameof(ExclusiveBetween), v => v is null || (comparer.Compare((TValue)v, from) > 0 && comparer.Compare((TValue)v, to) < 0),
            c => Translations.T("{0} must be greater than {1} and less than {2}.", c, TableEntity.Display(from), TableEntity.Display(to)));
    }

    /// <summary>Text only: at most <paramref name="length"/> characters.</summary>
    public RuleBuilder<TEntity, TValue> MaximumLength(int length)
        => Text(nameof(MaximumLength), s => s.Length <= length, c => Translations.T("{0} can have at most {1} characters.", c, length));

    /// <summary>Text only: at least <paramref name="length"/> characters (a blank text passes; add <c>NotEmpty</c> to require it).</summary>
    public RuleBuilder<TEntity, TValue> MinimumLength(int length)
        => Text(nameof(MinimumLength), s => s.Length == 0 || s.Length >= length, c => Translations.T("{0} must have at least {1} characters.", c, length));

    /// <summary>Text only: between <paramref name="min"/> and <paramref name="max"/> characters.</summary>
    public RuleBuilder<TEntity, TValue> Length(int min, int max)
        => Text(nameof(Length), s => s.Length == 0 || (s.Length >= min && s.Length <= max), c => Translations.T("{0} must have between {1} and {2} characters.", c, min, max));

    /// <summary>Text only: matches the regular expression (a blank text passes).</summary>
    public RuleBuilder<TEntity, TValue> Matches(string pattern)
    {
        var regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return Text(nameof(Matches), s => s.Length == 0 || regex.IsMatch(s), c => Translations.T("{0} does not have the expected format.", c));
    }

    /// <summary>Text only: an email address (<c>name@domain</c>; a blank text passes).</summary>
    public RuleBuilder<TEntity, TValue> EmailAddress()
        => Text(nameof(EmailAddress), s => s.Length == 0 || EmailPattern.IsMatch(s), c => Translations.T("{0} is not a valid email address.", c));

    /// <summary>The value meets the condition: <c>.Must(v =&gt; v % 5 == 0)</c>.</summary>
    public RuleBuilder<TEntity, TValue> Must(Func<TValue, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(nameof(Must), (_, v, _) => Task.FromResult(predicate((TValue)v!)), ValidationNeeds.None);
    }

    /// <summary>The row and the value meet the condition: <c>.Must((x, end) =&gt; end &gt;= x.StartDate)</c>.</summary>
    public RuleBuilder<TEntity, TValue> Must(Func<TEntity, TValue, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(nameof(Must), (row, v, _) => Task.FromResult(predicate((TEntity)row, (TValue)v!)), ValidationNeeds.None);
    }

    /// <summary>
    /// A condition that reads other tables: <c>.MustAsync(async (x, code, data, ct) =&gt; !(await data.GetAsync&lt;Plan&gt;(code)).Blocked)</c>.
    /// </summary>
    public RuleBuilder<TEntity, TValue> MustAsync(Func<TEntity, TValue, IDataContext, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(nameof(MustAsync), (row, v, scope) => predicate((TEntity)row, (TValue)v!, scope.Data, scope.CancellationToken), ValidationNeeds.Data);
    }

    /// <summary>Pages only: a condition with the page context, which can ask the user (<see cref="PageContext.ConfirmAsync"/>).</summary>
    public RuleBuilder<TEntity, TValue> MustAsync(Func<TEntity, TValue, PageContext, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(nameof(MustAsync), (row, v, scope) => predicate((TEntity)row, (TValue)v!, scope.RequirePage()), ValidationNeeds.Page);
    }

    /// <summary>The whole rule only applies when the row meets the condition: <c>.When(x =&gt; x.Status == Status.Trial)</c>.</summary>
    public RuleBuilder<TEntity, TValue> When(Func<TEntity, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        _definition.Conditions.Add(row => condition((TEntity)row));
        return this;
    }

    /// <summary>The whole rule applies unless the row meets the condition.</summary>
    public RuleBuilder<TEntity, TValue> Unless(Func<TEntity, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        _definition.Conditions.Add(row => !condition((TEntity)row));
        return this;
    }

    /// <summary>The text shown when the previous check fails, already translated with <c>T</c>.</summary>
    public RuleBuilder<TEntity, TValue> WithMessage(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        LastCheck(nameof(WithMessage)).Message = _ => message;
        return this;
    }

    /// <summary>The text shown when the previous check fails, built from the row (translated with <c>T</c>, with the row's values).</summary>
    public RuleBuilder<TEntity, TValue> WithMessage(Func<TEntity, string> message)
    {
        ArgumentNullException.ThrowIfNull(message);
        LastCheck(nameof(WithMessage)).Message = row => message((TEntity)row);
        return this;
    }

    /// <summary>How much the previous check matters; <see cref="Severity.Error"/> unless stated.</summary>
    public RuleBuilder<TEntity, TValue> WithSeverity(Severity severity)
    {
        LastCheck(nameof(WithSeverity)).Severity = severity;
        return this;
    }

    /// <summary>
    /// The rule also runs when these other fields change, because it reads them:
    /// <c>v.RuleFor(x =&gt; x.EndDate).Must((x, end) =&gt; end &gt;= x.StartDate).DependsOn(x =&gt; x.StartDate)</c>.
    /// </summary>
    public RuleBuilder<TEntity, TValue> DependsOn(params Expression<Func<TEntity, object?>>[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var field in fields)
            _definition.DependsOn.Add(ValidationExpressions.Property(field, nameof(fields)));
        return this;
    }

    private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private RuleBuilder<TEntity, TValue> Check(string name, Func<object?, bool> test, Func<string, string> message)
        => Add(name, (_, v, _) => Task.FromResult(test(v)), ValidationNeeds.None, message);

    private RuleBuilder<TEntity, TValue> Compare(string name, TValue limit, Func<int, bool> accept, Func<string, string> message)
    {
        var comparer = Comparer<TValue>.Default;
        return Check(name, v => v is null || accept(comparer.Compare((TValue)v, limit)), message);
    }

    private RuleBuilder<TEntity, TValue> Text(string name, Func<string, bool> test, Func<string, string> message)
    {
        if (typeof(TValue) != typeof(string))
            throw new InvalidOperationException($"{name} applies to text fields; '{_definition.Property.Name}' is {typeof(TValue).Name}.");
        return Check(name, v => test(v as string ?? string.Empty), message);
    }

    private RuleBuilder<TEntity, TValue> Add(string name, Func<object, object?, ValidationScope, Task<bool>> test, ValidationNeeds needs, Func<string, string>? message = null)
    {
        _definition.Checks.Add(new ValidationCheck(name, test, message ?? (c => Translations.T("{0} is not valid.", c)), needs));
        return this;
    }

    private ValidationCheck LastCheck(string method)
        => _definition.Checks.Count > 0 ? _definition.Checks[^1]
            : throw new InvalidOperationException($"{method} on '{_definition.Property.Name}' goes after a check (NotEmpty, Must…).");
}

/// <summary>What a rule or reaction needs to run.</summary>
[Flags]
internal enum ValidationNeeds
{
    None = 0,
    /// <summary>Data access (<see cref="IDataContext"/>).</summary>
    Data = 1,
    /// <summary>A page context: only allowed in page validations.</summary>
    Page = 2,
}

/// <summary>What a rule's check or a reaction receives at run time.</summary>
internal sealed class ValidationScope(IDataContext data, PageContext? page, CancellationToken cancellationToken)
{
    public IDataContext Data { get; } = data;

    public PageContext? Page { get; } = page;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public PageContext RequirePage() => Page ?? throw new InvalidOperationException("This rule uses the page context and runs outside a page.");
}

/// <summary>One check of a rule: its test, its default text (from the field caption) and its severity.</summary>
internal sealed class ValidationCheck(string name, Func<object, object?, ValidationScope, Task<bool>> test, Func<string, string> defaultMessage, ValidationNeeds needs)
{
    public string Name { get; } = name;

    /// <summary>Receives the row the rule was declared for, the field value and the scope; true if the value passes.</summary>
    public Func<object, object?, ValidationScope, Task<bool>> Test { get; } = test;

    public Func<string, string> DefaultMessage { get; } = defaultMessage;

    public Func<object, string>? Message { get; set; }

    public Severity Severity { get; set; } = Severity.Error;

    public ValidationNeeds Needs { get; } = needs;
}

/// <summary>A rule (<see cref="Checks"/>) or a change reaction (<see cref="Reaction"/>) declared for a field.</summary>
internal sealed class ValidationDefinition(PropertyInfo property, Type row, bool isBase, Func<object, ValidationScope, Task>? reaction)
{
    public PropertyInfo Property { get; } = property;

    /// <summary>The type the lambdas receive: the table, the table extension or, with <c>Base</c>, the extended table.</summary>
    public Type Row { get; } = row;

    public bool IsBase { get; } = isBase;

    public Func<object, ValidationScope, Task>? Reaction { get; } = reaction;

    public ValidationNeeds ReactionNeeds { get; init; }

    public List<ValidationCheck> Checks { get; } = [];

    public List<Func<object, bool>> Conditions { get; } = [];

    public List<PropertyInfo> DependsOn { get; } = [];

    public ValidationNeeds Needs => Reaction is not null ? ReactionNeeds : Checks.Aggregate(ValidationNeeds.None, (all, c) => all | c.Needs);

    public bool HasWarnings => Checks.Any(c => c.Severity == Severity.Warning);
}

internal static class ValidationExpressions
{
    /// <summary>The property of <c>x =&gt; x.Field</c> (a conversion to <c>object</c> or a nullable type is allowed).</summary>
    public static PropertyInfo Property(LambdaExpression field, string argument)
    {
        ArgumentNullException.ThrowIfNull(field, argument);
        var body = field.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : field.Body;
        if (body is not MemberExpression { Member: PropertyInfo property } member || member.Expression != field.Parameters[0])
            throw new ArgumentException($"Validations are declared with a property of the table: x => x.Field, not '{field}'.", argument);
        return property;
    }
}

/// <summary>What <see cref="IDataContext.CheckAsync{TEntity}"/> found: the failed rules, each with its row and field.</summary>
public sealed class ValidationResult(IReadOnlyList<UserError> errors, IReadOnlyList<UserError> warnings)
{
    /// <summary>The rules with <see cref="Severity.Error"/> that failed, in declaration order.</summary>
    public IReadOnlyList<UserError> Errors { get; } = errors;

    /// <summary>The rules with <see cref="Severity.Warning"/> that failed.</summary>
    public IReadOnlyList<UserError> Warnings { get; } = warnings;

    /// <summary>No rule with <see cref="Severity.Error"/> failed.</summary>
    public bool IsValid => Errors.Count == 0;
}
