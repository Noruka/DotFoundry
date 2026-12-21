# Events

**English** · [Español](../es/sdk/events.md)

Events let code react to what happens elsewhere without changing it: when a row of a table is inserted, changed,
deleted or validated, when a page action runs, or when another extension publishes an integration event. A subscriber
is a method with `[EventSubscriber]`; it runs in the same transaction as whatever raised the event, so throwing rolls
everything back. A rule that belongs to a table itself goes in its hooks instead ([Data access](data-access.md)).

```csharp
public class CustomerEvents
{
    [EventSubscriber<Customer>(TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithVehicles(Customer customer, IDataContext data)
    {
        if (data.Query<Vehicle>().Any(v => v.CustomerNo == customer.No))
            throw new PlatformException($"Customer {customer.No} still has vehicles.");
    }

    [EventSubscriber<Customer>(TableEvent.OnAfterValidate, Field = nameof(CustomerFleet.FleetDiscount))]
    public void RequireManager(Customer customer) { /* when the value is accepted on the card */ }
}

public sealed record VehicleRetired(string Plate) : IIntegrationEvent;

public class VehicleRetiredHandler
{
    [EventSubscriber] public void OnRetired(VehicleRetired retired, IDataContext data) { /* … */ }
}
```

- **Table events** (`TableEvent`): `OnBeforeInsert/Modify/Delete` run inside `SaveChanges`, after the row's own hooks and
  before writing; `OnAfterInsert/Modify/Delete`, after writing, in the same transaction (whatever they change is saved
  too; if the "after" subscribers keep changing rows after 10 consecutive rounds, the transaction is rolled back with
  `DF0380`, so that two subscribers that trigger each other do not hang it). `OnAfterValidate` runs when the card accepts a value
  (its [validation rules](validations.md) pass), with `Field` for a specific field (own or from an extension). A
  subscriber that throws rolls everything back and its message reaches the user. Subscribing to `TableEntity` listens to all tables.
- **Integration events**: a `record` that implements `IIntegrationEvent`, published with `IEventPublisher.PublishAsync`
  (injectable in actions, jobs, subscribers and services); subscribers receive it in the same transaction.
- **Signature** (`DF0052`): a public method of a concrete class (or static) that returns `void`, `Task` or `ValueTask`;
  parameters in any order: the row (the table type or a base), the event, `string` (field name in
  `OnBeforeValidate` and `OnAfterValidate`), `IDataContext`, `ICurrentUser`, `CancellationToken` and any service (own
  or from the platform). The class is instantiated through injection each time.

## Before validating a field (`OnBeforeValidate`) and validating from code

`TableEvent.OnBeforeValidate` runs with the new value already assigned and before the table's rules; with `Field`
it is limited to one field, like `OnAfterValidate`. The complete order when validating is: assign the value,
`OnBeforeValidate` subscribers, the rules of the table, its extensions and the page, the `OnChange` reactions,
`OnAfterValidate` subscribers and the page's reactions ([Validation rules](validations.md#on-a-field-change)). If any of
them throws, the field gets its previous value back and the error appears next to it. The card, the editable list, the
API, planning, Excel and code use it:

```csharp
[EventSubscriber<Customer>(TableEvent.OnBeforeValidate, Field = nameof(Customer.CreditLimit))]
public async Task CheckLimit(Customer customer, IDataContext data)
{
    if (customer.CreditLimit > 100_000 && !await data.Query<Manager>().AnyAsync())
        throw new FieldValidationException(nameof(Customer.CreditLimit), T("Only a manager can set a limit over 100,000."));
}

// From code, the same path as the card, in the caller's transaction:
await data.ValidateAsync(customer, c => c.CreditLimit, 5000m);
```

`data.ValidateAsync(row, x => x.Field, value)` checks the value's type at compile time and first applies the field's
properties (`[MaxLength]`, `[NotBlank]`, minimums and maximums, decimals) and the user field check. Without it, assigning
the property runs nothing.

## Action events

An extension hooks into a page action of another one, defined on the page itself or added with `[ExtendsPage]`:

```csharp
public class CustomerCardActions
{
    [EventSubscriber<CustomerCard>(nameof(CustomerCard.ToggleBlocked), ActionEvent.OnBefore)]
    public void WarnAboutVehicles(Customer customer, ActionContext<Customer> context, IDataContext data)
    {
        if (customer.Blocked) return;
        var vehicles = data.Query<Vehicle>().Count(v => v.CustomerNo == customer.No);
        if (vehicles > 0) context.Message(T("{0} vehicle(s) of {1} will be released.", vehicles, customer.Name));
    }
}
```

- The subscriber receives, in any order it wants, the same as the action (the row, `IQueryable<T>` with the selection,
  `ActionContext<T>`, `IDataContext`, `ICurrentUser`, `CancellationToken`, services) and `PageActionEvent`, with the page,
  the action name and `Handled`. A page that is not installed, an action that does not exist on it or a parameter that
  cannot be supplied is `DF0190`.
- Order in `PageActionRunner`: permission, `Enabled`/`Visible`, `OnBefore` subscribers, the action method, `OnAfter`
  subscribers and the confirmation. All in the same transaction, also from the API (`[ServiceEnabled]`); a subscriber that
  throws rolls everything back.
- An `OnBefore` that sets `e.Handled = true` **replaces the action**: its method does not run, nor do the following
  `OnBefore`s, while the `OnAfter`s do (with `Handled` set to `true`).
- Without subscribers it costs nothing: the metadata already says who listens to each action.

## Events that can be handled (`HandledEvent`)

An integration event that inherits from `HandledEvent` carries `Handled`. The first subscriber that sets it to `true` cuts
the chain: the dispatcher does not call the following ones and the publisher checks it to skip its own work. It is a
class, not a `record struct`, so that the publisher sees what the subscribers change.

```csharp
public sealed class OnBeforeCalcDiscount : HandledEvent
{
    public required SalesLine Line { get; init; }
    public decimal Discount { get; set; }
}

var e = new OnBeforeCalcDiscount { Line = line };
await events.PublishAsync(e);
if (!e.Handled) e.Discount = StandardDiscount(line);

[EventSubscriber]
public void VipDiscount(OnBeforeCalcDiscount e)
{
    if (e.Line.CustomerGroup != "VIP") return;
    e.Discount = 15;
    e.Handled = true;
}
```

Table events and `OnBeforeValidate` have no `Handled`: there you reject by throwing.

## Isolated subscribers

A subscriber whose work must not stop the user, such as notifying another system or updating a statistic, runs isolated:

```csharp
[EventSubscriber<Customer>(TableEvent.OnAfterModify, Isolated = true)]
public async Task UpdateStatistics(Customer customer, IDataContext data)
{
    var stats = await data.Query<CustomerStats>().FirstOrDefaultAsync(s => s.CustomerNo == customer.No);
    if (stats is not null) stats.LastChange = DateTime.UtcNow;
}
```

- It runs protected ([Errors and protected work](protected-work-errors.md#protected-work-tryrunasync)): if it throws, what
  it did is undone, the failure is written to the log as a warning with `DF0603`, the subscriber and its extension, and
  the save or action that raised the event goes on. A cancellation and a transient database failure still propagate.
- It is allowed on `OnAfterInsert`, `OnAfterModify`, `OnAfterDelete`, `OnAfterRename`, `ActionEvent.OnAfter` and
  integration events. On the "before" events and `OnAfterValidate` throwing is how a subscriber rejects, so `Isolated`
  there does not compile (`DF0600`).
- On insert, modify and delete the isolated subscribers run after the others, once the save and what the other "after" subscribers
  changed are written. What they change is saved in one more round, within the same limit of 10 rounds (`DF0380`).
- It still runs in the caller's transaction: if the caller fails afterwards, the subscriber's work is rolled back with it.
