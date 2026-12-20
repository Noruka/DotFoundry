# Errors and protected work

**English** · [Español](../es/sdk/protected-work-errors.md)

By default an error stops what is running and rolls back everything it did: the user sees one message and nothing is
saved. That is right for most actions. This page covers what to use when it is too coarse:

- an error that says which record and field it is about and offers a way to fix it;
- reporting every error of a run at once (a journal with ten wrong lines shows the ten);
- work that may fail without failing its caller (a batch that skips the records it cannot process);
- actions that must never commit halfway.

## Errors with their record and actions (`UserError`)

A `PlatformException` can carry a `UserError`: the message, a longer explanation (`Detail`), the record and field it is
about and the actions the UI offers next to it.

```csharp
var error = UserError.For(order, o => o.CustomerNo, T("Customer {0} is blocked.", order.CustomerNo))
    .WithDetail(T("Unblock the customer or choose another one."))
    .WithAction(ErrorAction.ShowRecord())
    .WithAction(ErrorAction.OpenPage<CustomerList>(T("Show blocked customers"), new Dictionary<string, string> { ["Blocked"] = "Yes" }))
    .WithAction(ErrorAction.Fix<UnblockCustomer>(T("Unblock customer")));
throw new PlatformException(error);
```

- `UserError.For(record, message)` and `UserError.For(record, x => x.Field, message)` set the record and the field; a
  `new UserError(message)` has neither. `WithDetail`, `WithData` and `WithAction` return a copy with that added.
- `ErrorAction.ShowRecord()` opens the record on its table's card (the button is not shown if the table has no card),
  `ErrorAction.OpenPage<TPage>(caption, filters)` opens a list with filters or a card, and `ErrorAction.Fix<TFix>(caption)`
  runs a fix (below).
- An error with actions, or several errors, open in a side panel on the page: each error with the record and field it is
  about, its explanation and its buttons. The message also appears in the page's alert, as any error.
- The error of a field (`Field` set) is a `FieldValidationException` when it is thrown from `ErrorCollector.Report`
  (below), so the card shows it next to the field. `TestField` and the field rules attach the record and the field to
  their errors.
- Over the API an error is the usual OData error ([Calling API pages](../api.md#10-errors)); actions are only for the UI.

### Fixes (`IErrorFix`)

A fix is a class that implements `IErrorFix`. It runs when the user presses its button, after the failed work was
rolled back: in its own transaction, with the user's permissions plus the indirect permissions the class declares,
created through dependency injection like a service.

```csharp
public class UnblockCustomer : IErrorFix
{
    public async Task FixAsync(ErrorFixContext context)
    {
        if (await context.RecordAsync<Customer>() is { } customer)
            customer.Blocked = false;
    }
}
```

- `context.RecordAsync<T>()` reads the error's record again, tracked in the fix's transaction (null if it no longer
  exists); `context.Data` is the fix's `IDataContext`; `context.Error.Data` holds the values the error put there with
  `WithData(key, value)` (plain text, never shown).
- If the fix throws, nothing it did is saved and the error appears under the one it was fixing. A fix that worked is
  marked done and the page is reloaded; the user then runs the action again.
- A fix whose extension is no longer installed (or was updated since the error) does not run (`DF0561`).
- Fixes go in `ErrorFixes/` with the `.ErrorFix.cs` suffix ([Project structure](create-extension.md#project-structure)).

## Collecting errors instead of stopping

While a run collects errors, `TestField`, the field rules checked when saving and `ErrorCollector.Report(error)` note
their error and go on instead of throwing. When the run ends with errors, it throws `CollectedErrorsException` with all of
them, so the action is rolled back and the user sees the whole list.

- An action collects with `[PageAction("Post", CollectErrors = CollectMode.On)]`. **Worksheet actions collect by
  default** ([Journals](wizards-journals.md#journals-worksheetpaget)); `CollectMode.Off` makes one stop at the first error.
  The changes the action leaves are written while still collecting, so the field rules report every value they reject,
  but only if no error was noted before (a database error would hide the list).
- From code, `await data.CollectErrorsAsync(async () => { … })` does the same around any block.
- `ErrorCollector.Report(error)` notes the error while collecting and throws it otherwise, so the same code works both
  ways. `ErrorCollector.Count` says how many errors the run has so far: compare it before and after checking a line to
  skip the line.
- A `PlatformException` that escapes the run ends it and is added to the list; if nothing else was collected it is
  thrown as is. Any other exception (a lost lock, a database error, a cancellation) stops at once. A nested collecting
  block reports to the outermost one.
- To go on after a line that throws, run it with `TryRunAsync` (below) and report its error:
  `ErrorCollector.Report(result.Error!.Error)`.
- With several errors the message of `CollectedErrorsException` says how many there are and quotes the first one
  (`DF0560`). The API returns them in `details` ([Calling API pages](../api.md#10-errors)); the test kit returns them with
  `InvokeFailingAsync` ([Extension testing](../extension-testing.md)).

```csharp
foreach (var line in lines)
{
    var reported = ErrorCollector.Count;
    line.TestField(line.ProjectCode);
    if (line.Hours <= 0)
        ErrorCollector.Report(UserError.For(line, l => l.Hours, T("Line {0} has no hours.", line.LineNo))
            .WithAction(ErrorAction.Fix<DeleteJournalLine>(T("Delete line"))));
    if (ErrorCollector.Count > reported) continue;
    context.Data.Add(new TimeEntry { /* … */ });
    context.Data.Remove(line);
}
```

## Protected work (`TryRunAsync`)

`data.TryRunAsync(work)` runs a block that may fail without failing its caller. If the block throws, what it did is
undone and the error is returned instead of thrown:

```csharp
var failed = new List<string>();
foreach (var order in await data.Query<SalesOrder>().Where(o => o.Status == OrderStatus.Open).ToListAsync())
{
    var result = await data.TryRunAsync(() => ReleaseAsync(order, data));
    if (!result.Succeeded) failed.Add($"{order.No}: {result.Message}");
}
```

- **What is undone.** In PostgreSQL, everything after a savepoint taken before the block. In the unit of work, the tracked
  rows get back their values and state: rows the block added are no longer tracked, rows it changed or deleted are as
  they were. Change log entries and jobs enqueued for the commit by the block are dropped too.
- **Before and after.** Pending changes from before are saved first, so they are not part of the block. What the block
  leaves pending is saved inside it, so a failure writing it is undone too.
- **Nesting.** A protected block can contain others; each failure undoes only its own block.
- **No commits inside.** `CommitAsync` in a protected block is refused (`DF0601`): the block could no longer be undone.
- **What is not caught.** A cancellation and a transient database failure (a lock held too long, a deadlock, `DF0530`)
  are undone and propagate, so the job queue retries the run. Any other unexpected exception is returned as an error
  with an id, logged like an action's (`DF0381`).
- **Cost.** The block takes a copy of the values of every tracked row and, on failure, puts them back. Keep the unit of
  work small: read the records of a batch inside the loop or in pages, not all of them at once.

### Batch jobs

The usual pattern for a job is to process each record protected and note the ones that fail, so one wrong record does not
stop the batch and the job does not run again forever:

```csharp
[Job("release-orders")]
public class ReleaseOrders(ILogger<ReleaseOrders> logger) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var data = context.Data;
        foreach (var order in await data.Query<SalesOrder>().Where(o => o.Status == OrderStatus.Open && !o.ReleaseFailed).ToListAsync())
        {
            var result = await data.TryRunAsync(() => ReleaseAsync(order, data));
            if (result.Succeeded) continue;
            order.ReleaseFailed = true;
            order.ReleaseError = result.Message!;
            logger.LogWarning("Order {No} was not released: {Error}", order.No, result.Message);
        }
    }
}
```

The failed records keep their error in a field the user sees on a list, and a later run skips them until someone fixes
them. See [Job queue](../job-queue.md) for attempts and retries.

## Isolated subscribers

`[EventSubscriber<Customer>(TableEvent.OnAfterInsert, Isolated = true)]` runs the subscriber protected: if it fails, what
it did is undone, the failure is logged (`DF0603`) and the save or action that raised the event goes on. It is for work
that must not stop the user, such as notifying another system. See [Isolated subscribers](events.md#isolated-subscribers).

## Actions that never commit midway (`NoCommit`)

`[PageAction("Post", NoCommit = true)]` refuses `CommitAsync` inside the action, its subscribers and whatever they call
(`DF0602`): the action saves everything or nothing. Use it on actions whose result must never be half-done, when they
call code from other extensions that might commit.
