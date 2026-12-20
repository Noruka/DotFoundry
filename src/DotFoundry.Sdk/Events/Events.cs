using DotFoundry.Tables;

namespace DotFoundry.Events;

/// <summary>The table events the platform publishes, which an <see cref="EventSubscriberAttribute"/> subscribes to.</summary>
public enum TableEvent
{
    /// <summary>Before inserting, after the table's own <c>OnInsert</c>; the row can still be changed.</summary>
    OnBeforeInsert,
    /// <summary>After inserting, inside the same transaction.</summary>
    OnAfterInsert,
    OnBeforeModify,
    OnAfterModify,
    OnBeforeDelete,
    OnAfterDelete,
    /// <summary>After the user changes a field on the card and the table has validated it (<c>OnValidate</c>). The subscriber receives the field name.</summary>
    OnAfterValidate,
    /// <summary>
    /// With the new value already assigned, before the table's <c>OnValidate</c>. A subscriber that throws rejects the
    /// change: the field gets its value back and the error is shown next to it. Receives the field name like <c>OnAfterValidate</c>.
    /// </summary>
    OnBeforeValidate,
    /// <summary>
    /// Before renaming a row (changing its key), with the new key already set on the row; read the previous one with
    /// <see cref="IDataContext.OriginalAsync{TEntity}"/>. A subscriber that throws prevents the change.
    /// </summary>
    OnBeforeRename,
    /// <summary>After renaming, inside the same transaction: the rows that referenced it already carry the new key.</summary>
    OnAfterRename,
}

/// <summary>When a page action subscriber runs.</summary>
public enum ActionEvent
{
    /// <summary>Before the action method, after permission and availability checks. It can replace the action with <see cref="HandledEvent.Handled"/>.</summary>
    OnBefore,
    /// <summary>After the action method (also when a subscriber replaced it), before committing.</summary>
    OnAfter,
}

/// <summary>
/// An event a subscriber can mark as handled: it sets <see cref="Handled"/> to <c>true</c> and the dispatcher does not
/// call the remaining subscribers; the publisher checks it to skip its own logic. It is a class so the publisher sees
/// what subscribers change.
/// <code>
/// var e = new OnBeforeCalcDiscount { Line = line };
/// await events.PublishAsync(e);
/// if (!e.Handled) e.Discount = StandardDiscount(line);
/// </code>
/// </summary>
public abstract class HandledEvent : IIntegrationEvent
{
    public bool Handled { get; set; }
}

/// <summary>
/// What a page action subscriber (<see cref="ActionEvent"/>) receives: the page, the action and
/// <see cref="HandledEvent.Handled"/>. In <see cref="ActionEvent.OnBefore"/>, setting it replaces the action: its method
/// does not run, the <see cref="ActionEvent.OnAfter"/> subscribers do.
/// </summary>
public sealed class PageActionEvent(Type pageType, string actionName, ActionEvent when) : HandledEvent
{
    public Type PageType { get; } = pageType;
    public string ActionName { get; } = actionName;
    public ActionEvent When { get; } = when;
}

/// <summary>
/// Marks a method as an event subscriber. The method is public, either instance (the class is created through
/// dependency injection for each event) or static, returns <c>void</c>, <c>Task</c> or <c>ValueTask</c>, and takes, in
/// any order: the row (of the table type, or <see cref="TableEntity"/>), the event object
/// (<see cref="IIntegrationEvent"/>), <c>string fieldName</c> in <see cref="TableEvent.OnAfterValidate"/>,
/// <see cref="IDataContext"/>, <c>ICurrentUser</c>, <c>CancellationToken</c> or any service registered by an extension.
/// It runs inside the publisher's transaction: if it throws, everything rolls back and the error reaches the user.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = true)]
public class EventSubscriberAttribute : Attribute
{
    private protected EventSubscriberAttribute(Type tableType, TableEvent tableEvent)
    {
        TableType = tableType;
        Event = tableEvent;
    }

    /// <summary>Subscribes to an integration event: the event type is that of the method's <see cref="IIntegrationEvent"/> parameter.</summary>
    public EventSubscriberAttribute() { }

    private protected EventSubscriberAttribute(Type pageType, string actionName, ActionEvent actionEvent)
    {
        PageType = pageType;
        ActionName = actionName;
        ActionEvent = actionEvent;
    }

    public Type? TableType { get; }
    public TableEvent? Event { get; }

    /// <summary>The page of the subscribed action, or null.</summary>
    public Type? PageType { get; }

    /// <summary>The method name of the subscribed action (<c>nameof</c>), or null.</summary>
    public string? ActionName { get; }

    /// <summary>Before or after the subscribed action, or null.</summary>
    public ActionEvent? ActionEvent { get; }

    /// <summary>In <see cref="TableEvent.OnBeforeValidate"/> and <see cref="TableEvent.OnAfterValidate"/>, only when this field changes (property name); null means any field.</summary>
    public string? Field { get; init; }

    /// <summary>
    /// The subscriber runs protected (<see cref="Tables.IDataContext.TryRunAsync"/>): if it fails, what it did is undone,
    /// the failure is logged (<c>DF0603</c>) and whoever raised the event goes on. Allowed on <c>OnAfterInsert</c>,
    /// <c>OnAfterModify</c>, <c>OnAfterDelete</c>, <c>OnAfterRename</c>, <see cref="ActionEvent.OnAfter"/> and integration
    /// events; on the other events throwing is how a subscriber rejects (<c>DF0600</c>). On insert, modify and delete it
    /// runs after the other subscribers, once the save is written.
    /// </summary>
    public bool Isolated { get; init; }
}

/// <summary>
/// Subscribes to an event of the table <typeparamref name="T"/> (<c>[EventSubscriber&lt;Customer&gt;(TableEvent.OnAfterInsert)]</c>)
/// or to an action of the page <typeparamref name="T"/>:
/// <c>[EventSubscriber&lt;CustomerCard&gt;(nameof(CustomerCard.Block), ActionEvent.OnBefore)]</c>. An action subscriber works
/// for the page's actions and those added by an <c>[ExtendsPage]</c> class from any extension; the method takes, in any
/// order, the same as the action (the row, <c>IQueryable&lt;T&gt;</c> with the selection, <c>ActionContext&lt;T&gt;</c>,
/// <c>IDataContext</c>, <c>ICurrentUser</c>, <c>CancellationToken</c>, services) and <see cref="PageActionEvent"/>, and runs
/// in the action's transaction.
/// </summary>
public sealed class EventSubscriberAttribute<T> : EventSubscriberAttribute
{
    /// <summary>Subscribes to a table event.</summary>
    public EventSubscriberAttribute(TableEvent tableEvent) : base(typeof(T), tableEvent) { }

    /// <summary>Subscribes to a page action.</summary>
    public EventSubscriberAttribute(string actionName, ActionEvent actionEvent) : base(typeof(T), actionName, actionEvent) { }
}

/// <summary>
/// An extension's own integration event: a record or class with the data the subscriber sees. The publisher raises it
/// with <see cref="IEventPublisher.PublishAsync{TEvent}"/>; subscribers from any installed extension receive it in
/// dependency order and inside the same transaction.
/// </summary>
public interface IIntegrationEvent
{
}

/// <summary>Publishes integration events. Injected into actions, subscribers, jobs and services.</summary>
public interface IEventPublisher
{
    /// <summary>
    /// Calls the event's subscribers one by one in the current transaction. With a <see cref="HandledEvent"/>, it stops at
    /// the first one that marks it as handled.
    /// </summary>
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent;
}

/// <summary>
/// Published when "Copy company" finishes: the data of <see cref="Source"/> is already in <see cref="Target"/> (in the
/// same transaction). Per-company install steps do not run on a copy; a subscriber adjusts its own data here (resetting a
/// counter, removing something that must not be copied).
/// Subscribe with <c>[EventSubscriber] Task M(CompanyCopied e, IDataContext data)</c>; <c>data</c> works in the new company.
/// </summary>
public sealed record CompanyCopied(string Source, string Target) : IIntegrationEvent;
