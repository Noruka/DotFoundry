# Data access

**English** · [Español](../es/sdk/data-access.md)

An extension's code reads and writes with `IDataContext` (actions, subscribers, jobs, installation and table hooks),
always inside the action's transaction:

- **LINQ queries** with `Query<T>()`. They see pending changes: before a query runs, whatever was added, changed or
  deleted and not yet written is saved inside the same transaction, so there is no need for `SaveChangesAsync` between a change and the query that counts it. `SaveChangesAsync`
  is now only useful to learn an auto-increment id before continuing.
- **Read by key**: `await data.GetAsync<Plan>("BUSINESS")` (the values in the order of the
  `[Key]` fields, without the company; an enum can be passed as text) returns the tracked row with its table extensions, or
  throws the usual error: "The Plan does not exist. Identification fields and values: Code='BUSINESS'".
  `FindAsync<T>(…)` does the same and returns null. Both look first at what the unit of work already tracks, including what was
  added and not yet written.
- **Table hooks and rules with data**: `OnInsertAsync`, `OnModifyAsync` and `OnDeleteAsync` receive the
  `IDataContext` of the same transaction. By default they call the hook without
  data (`OnInsert`…), so a table overrides one or the other. The asynchronous `MustAsync` rules and `OnChange` reactions of
  [Validation rules](validations.md) receive it too. This way a rule that looks at another table lives in its table and
  not in a subscriber (subscribers remain for what needs an injected service or for reacting from another extension):

```csharp
public static void Validations(ValidationBuilder<Booking> v)
    => v.OnChange(x => x.ServiceCode, async (x, data, ct) =>
    {
        if (await data.FindAsync<Service>(x.ServiceCode) is { } service)
        {
            x.EndTime = x.StartTime.AddMinutes(service.DurationMinutes);
            x.Price = service.Price * x.Attendees;
        }
    });
```

- **Previous value**: `await data.OriginalAsync(this)` in `OnModifyAsync`/`OnDeleteAsync`
  (or `data.OriginalAsync(row)` in a before-write or after-write subscriber) gives an untracked copy of the row as
  it was stored when the save started; null on a new row. It is useful for change history or to compare
  a state. The card, the list and the API write the whole row, so `TableService` reads its stored values first
  (one more query per save). A table extension requests its own with its row: `data.OriginalAsync(row.Extension<X>())`.

```csharp
[EventSubscriber<ApprovalDocumentValue>(TableEvent.OnAfterModify)]
public async Task Log(ApprovalDocumentValue value, IDataContext data)
{
    if (await data.OriginalAsync(value) is { } before && before.Value != value.Value)
        data.Add(new ApprovalValueChange { ApprovalNo = value.ApprovalNo, OldValue = before.Value, NewValue = value.Value });
}
```

Limits: save hooks run inside the save itself, so their queries see the database and not the rows of that
same batch (`GetAsync`/`FindAsync` do find them, because they look at tracked rows first). A field change runs its rules and
reactions from the card or the list in a short transaction: whatever they change in other tables is committed with it, and the
validated row is saved afterwards as usual. `EntityTools.Validate` (without data) fails with a clear error if a rule or
reaction tries to query.

## Asynchronous queries

Extensions only see the SDK, so EF Core's asynchronous operators are not available; the SDK's
are in `using DotFoundry.Linq;`: `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `FirstAsync`, `FirstOrDefaultAsync`,
`SingleOrDefaultAsync`, `CountAsync`, `AnyAsync`, `SumAsync`, `MinAsync` and `MaxAsync`, with pending changes saved first
like any `IDataContext` query. On an in-memory query (tests, virtual tables) they simply run.

## Locks and committing midway

```csharp
// Locks only the rows this query returns until the end of the transaction.
var setup = await data.Query<SalesSetup>().ForUpdate().SingleAsync();
setup.LastEntryNo++;

// From here on, every read of the table in this transaction locks (Query, FindAsync, GetAsync).
data.LockTable<LedgerEntry>();
var last = await data.Query<LedgerEntry>().OrderByDescending(e => e.EntryNo).FirstOrDefaultAsync();

// Without waiting: an immediate error if another session holds it, or skip the locked ones (to distribute a queue).
var next = await data.Query<Task>().Where(t => t.Status == TaskStatus.Ready).ForUpdate(LockWait.SkipLocked).FirstOrDefaultAsync();

// In a long process: what is done stays even if what follows fails.
if (++batch % 500 == 0) await data.CommitAsync(cancellationToken);
```

- `ForUpdate(LockWait.Wait | NoWait | SkipLocked)` adds `FOR UPDATE OF` the query's table (not those of a `LEFT JOIN`).
  PostgreSQL does not lock aggregates: `ForUpdate()` followed by `Count`, `Sum`, `Any`, `GroupBy`, `Distinct`… is a clear error
  at run time and an analyzer warning (`DF0193`). Read the rows with `ForUpdate` and count them afterwards.
- `LockTable<T>()` makes every read of the table lock until the next `CommitAsync` or the end of the transaction.
  `FindAsync`/`GetAsync` re-read, locked, the copy the unit of work was already tracking if it has no changes.
- Each transaction waits at most `DotFoundry:Data:LockTimeout` (10 s) for another one to release a row. If it times out, or there is
  a deadlock, the user sees "We can't save your changes right now, because a record in table '…' is being updated in
  a transaction done by another session." and the transaction is rolled back.
- `CommitAsync` saves what is pending, commits and opens another transaction in the same context: tracked rows stay
  tracked and the locks are released. It works in actions, jobs, integration event subscribers and
  installation steps. It is refused with `PlatformException` inside a save (the `OnInsert`… hooks and table event
  subscribers; the analyzer warns with `DF0192`), a field validation, the shared transaction of a deep
  insert or an atomic `$batch` group of the API, protected work (`TryRunAsync`, `DF0601`) and an action with
  `NoCommit = true` (`DF0602`).
- If an action fails after a `CommitAsync`, what was committed stays and only the rest is rolled back; the page is reloaded
  so it does not show stale data. A process that commits in batches must be resumable: a job that fails and is retried
  redoes what it already committed.
- To let one part fail without failing the rest, instead of committing before it, run it with `data.TryRunAsync(…)`: if it
  fails, only what it did is undone and its error is returned ([Errors and protected work](protected-work-errors.md#protected-work-tryrunasync)).
