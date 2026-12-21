using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Dialogs;
using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// What a page's triggers receive: the data, who is using it, the time, cancellation and questions to the user
/// (<see cref="IUserDialogs"/>, also through <see cref="Dialogs"/>).
/// </summary>
public class PageContext(IDataContext data, ICurrentUser user, DateTimeOffset now, IUserDialogs dialogs, CancellationToken cancellationToken) : IUserDialogs
{
    /// <summary>Queries and changes. Whether they are saved or rolled back depends on the trigger (see each interface).</summary>
    public IDataContext Data { get; } = data;

    public ICurrentUser User { get; } = user;

    /// <summary>Now, from the platform clock, in UTC.</summary>
    public DateTimeOffset Now { get; } = now;

    /// <summary>Today's date.</summary>
    public DateOnly Today { get; } = DateOnly.FromDateTime(now.UtcDateTime);

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Questions to the user.</summary>
    public IUserDialogs Dialogs { get; } = dialogs;

    public bool GuiAllowed => Dialogs.GuiAllowed;

    public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => Dialogs.ConfirmAsync(question, defaultAnswer);

    public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null) => Dialogs.StrMenuAsync(options, defaultOption, instruction);

    public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum => Dialogs.StrMenuAsync(instruction, defaultValue);

    public Task<TEntity?> LookupAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => Dialogs.LookupAsync<TPage, TEntity>(filters);

    public Task<TEntity?> LookupAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity => Dialogs.LookupAsync<TEntity>(filters);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => Dialogs.LookupManyAsync<TPage, TEntity>(filters);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity => Dialogs.LookupManyAsync<TEntity>(filters);

    public Task<bool> RunModalAsync<TPage, TEntity>(TEntity record) where TPage : CardPage<TEntity> where TEntity : TableEntity => Dialogs.RunModalAsync<TPage, TEntity>(record);

    public Task<TEntity?> LookupAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => Dialogs.LookupAsync<TPage, TEntity>(rows);

    public Task<TEntity?> LookupAsync<TEntity>(TemporaryTable<TEntity> rows) where TEntity : TableEntity => Dialogs.LookupAsync(rows);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => Dialogs.LookupManyAsync<TPage, TEntity>(rows);

    /// <summary>Opens a progress window (<see cref="IUserDialogs.OpenProgress"/>).</summary>
    public IProgressDialog OpenProgress(string title, int total = 0) => Dialogs.OpenProgress(title, total);

    /// <summary>Shows a notice at the top of the user's page (<see cref="IUserDialogs.Notify"/>).</summary>
    public void Notify(DotFoundry.Notifications.PageNotification notification) => Dialogs.Notify(notification);

    /// <summary>Removes the notice with that id (<see cref="IUserDialogs.Recall"/>).</summary>
    public void Recall(string id) => Dialogs.Recall(id);
}

/// <summary>
/// The context of <see cref="IOnOpenPage"/>: besides <see cref="PageContext"/>, the filters a list opens with.
/// <see cref="SetFilter{TEntity}"/> restricts it without the user seeing or being able to remove it (only the
/// salesperson's opportunities); <see cref="SetDefaultFilter{TEntity}"/> opens it filtered, but the filter shows on the
/// column and can be removed. Filters are ignored on a card.
/// </summary>
public sealed class OpenPageContext(IDataContext data, ICurrentUser user, DateTimeOffset now, IUserDialogs dialogs, CancellationToken cancellationToken)
    : PageContext(data, user, now, dialogs, cancellationToken)
{
    private readonly List<PageFilter> _filters = [];

    /// <summary>A filter the user neither sees nor can remove, in filter syntax (<c>"&gt;100"</c>, <c>"A*|B*"</c>).</summary>
    public void SetFilter<TEntity>(Expression<Func<TEntity, object?>> field, string filter) where TEntity : TableEntity
        => _filters.Add(new PageFilter(ExpressionHelper.Property(field).Name, filter, Hidden: true));

    /// <summary>
    /// A filter the list opens with, which the user sees and can remove. Not applied if the address already has filters
    /// or the list is restored to how it was left.
    /// </summary>
    public void SetDefaultFilter<TEntity>(Expression<Func<TEntity, object?>> field, string filter) where TEntity : TableEntity
        => _filters.Add(new PageFilter(ExpressionHelper.Property(field).Name, filter, Hidden: false));

    /// <summary>The requested filters, in order.</summary>
    public IReadOnlyList<PageFilter> Filters => _filters;
}

/// <summary>A filter requested by <see cref="IOnOpenPage"/>: the field (property name), the filter text and whether it is hidden.</summary>
public sealed record PageFilter(string Field, string Filter, bool Hidden);

/// <summary>
/// On opening the page (list or card), once and before reading rows. Used to set filters (<see cref="OpenPageContext"/>),
/// prepare the page state (<see cref="PageStateAttribute"/>) or refuse to open by throwing an error, which the user sees
/// instead of the page. Whatever it writes is committed.
/// </summary>
public interface IOnOpenPage
{
    Task OnOpenPageAsync(OpenPageContext context);
}

/// <summary>
/// On creating a new row from the page, before the user types: fills defaults that depend on more than the table.
/// <c>previous</c> is the row above in an editable list or a lines part (to copy the date or the type from it), null on
/// a card. Whatever it writes to the database is rolled back: only what it leaves in <c>record</c> counts. An error is
/// shown on the card or the row.
/// </summary>
public interface IOnNewRecord<in TEntity> where TEntity : TableEntity
{
    Task OnNewRecordAsync(TEntity record, TEntity? previous, PageContext context);
}

/// <summary>
/// On leaving the page within the application (Back, a breadcrumb, Ctrl+K, home, the browser's back button), after
/// writing pending changes: false keeps the user on the page (for example, after asking with
/// <see cref="PageContext.ConfirmAsync"/>). Not called when opening a child page from this one or when closing the tab.
/// Whatever it writes is committed. <c>record</c> is the card's row or the one selected in the list, or null.
/// </summary>
public interface IOnQueryClosePage<in TEntity> where TEntity : TableEntity
{
    Task<bool> OnQueryClosePageAsync(TEntity? record, PageContext context);
}

/// <summary>
/// Page state: a public property of the page class that survives between calls. The runtime creates a new instance for
/// each trigger, action, <c>Visible</c>/<c>Editable</c> condition or <c>IAfterGetRecord</c>; the value of these
/// properties is copied from one to the next while the page is open. It is saved after each trigger and each page action
/// (not after <c>IAfterGetRecord</c>, which computes per row) and goes back to its initial value when the page is opened
/// again (<see cref="IOnOpenPage"/>). For a per-row value, use <see cref="PageVariableAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class PageStateAttribute : Attribute;

/// <summary>
/// The <c>Visible("Method")</c> and <c>Editable("Method")</c> conditions of fields, groups and parts, and the state
/// passed to them. Used by the builders while the page is built and by the runtime when evaluating.
/// </summary>
internal static class PageConditions
{
    [ThreadStatic] private static Type? _building;

    /// <summary>The page (or page extension) class whose <c>Build</c> runs on this thread.</summary>
    internal static Type? Building => _building;

    /// <summary>Marks the class whose <c>Build</c> is about to run; closed with <c>Dispose</c>.</summary>
    internal static IDisposable Enter(Type type)
    {
        var previous = _building;
        _building = type;
        return new Exit(previous);
    }

    private sealed class Exit(Type? previous) : IDisposable
    {
        public void Dispose() => _building = previous;
    }

    /// <summary>The key of <paramref name="type"/>'s state stored alongside a row.</summary>
    internal static string StateKey(Type type) => "$state:" + type.FullName;

    /// <summary>
    /// A condition by method name of the class being built: <c>bool M()</c> or <c>bool M(T)</c>. If the method does not
    /// exist or does not fit, the compiler reports it (<c>DF0203</c>) and here the condition allows viewing and editing.
    /// </summary>
    internal static Func<object, bool> For(string method, string where)
    {
        var owner = _building ?? throw new InvalidOperationException($"{where}(\"{method}\") can only be used inside the Build of a page or a page extension.");
        return entity => Evaluate(owner, method, entity);
    }

    /// <summary>Finds the condition method: public or not, instance, returning bool, with no parameters or with the row.</summary>
    internal static MethodInfo? Find(Type owner, string method, Type? entity)
        => owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name == method && m.ReturnType == typeof(bool) && !m.IsGenericMethodDefinition)
            .FirstOrDefault(m => m.GetParameters() is var p && (p.Length == 0 || (p.Length == 1 && entity is not null && p[0].ParameterType.IsAssignableFrom(entity))));

    internal static bool Evaluate(Type owner, string method, object entity)
    {
        var target = Find(owner, method, entity.GetType());
        if (target is null) return true;
        var instance = Activator.CreateInstance(owner)!;
        if (entity is TableEntity row) RestoreState(instance, row);
        try
        {
            return (bool)target.Invoke(instance, target.GetParameters().Length == 0 ? [] : [entity])!;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    /// <summary>The <see cref="PageStateAttribute"/> properties of a page class.</summary>
    internal static IEnumerable<PropertyInfo> StateProperties(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<PageStateAttribute>() is not null && p.CanRead && p.CanWrite);

    /// <summary>Sets on <paramref name="instance"/> the state stored alongside the row, if any.</summary>
    internal static void RestoreState(object instance, TableEntity row)
    {
        if (row.PageVariable(StateKey(instance.GetType())) is IReadOnlyDictionary<string, object?> state)
            Restore(instance, state);
    }

    /// <summary>Sets the state on the instance (anything missing keeps its initial value).</summary>
    internal static void Restore(object instance, IReadOnlyDictionary<string, object?> state)
    {
        foreach (var property in StateProperties(instance.GetType()))
            if (state.TryGetValue(property.Name, out var value))
                property.SetValue(instance, value);
    }

    /// <summary>The instance's current state.</summary>
    internal static Dictionary<string, object?> Capture(object instance)
        => StateProperties(instance.GetType()).ToDictionary(p => p.Name, p => p.GetValue(instance), StringComparer.Ordinal);
}
