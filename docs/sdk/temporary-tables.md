# Temporary tables

**English** · [Español](../es/sdk/temporary-tables.md)

A **temporary table** is an in-memory instance of a table: rows of an ordinary `TableEntity` class that are never written
to the database and disappear with the variable that holds them. Code uses one as a buffer in the middle of a process
(totals per customer before posting, the lines a process is about to create) and can show its rows on a list so that the
user picks one or several.

```csharp
[PageAction("Totals by customer", Icon = Icon.ChartBar, Permission = "Read")]
public async Task TotalsByCustomer(ActionContext<SalesLine> context)
{
    var totals = new TemporaryTable<CustomerTotal>();
    foreach (var line in await context.Data.Query<SalesLine>().ToListAsync())
    {
        var total = totals.Find(line.CustomerNo) ?? totals.Add(new CustomerTotal { CustomerNo = line.CustomerNo });
        total.Amount += line.Amount;
        total.Lines++;
    }

    var picked = await context.LookupAsync<CustomerTotalList, CustomerTotal>(totals);
    if (picked is not null)
        context.OpenFiltered<SalesLineList>(new() { [nameof(SalesLine.CustomerNo)] = picked.CustomerNo });
}
```

`CustomerTotal` is declared like any table (`[Table]`, `[Key]`, fields) and its list like any list. Its database table
exists but stays empty: only the temporary instance holds rows.

## Rows and keys

`TemporaryTable<TEntity>` (namespace `DotFoundry.Tables`) works with the table's primary key:

- **Key.** The `[Key]` properties in declaration order, or `SystemId` if the table has none. The company is not part
  of it: a temporary table belongs to the code that created it, not to a company.
- **`Add(row)`** adds the row and returns it. A second row with the same key throws `PlatformException` with `DF0642`
  and the key values; `TryAdd(row)` returns false instead. A row without a `SystemId` gets one, and an `[AutoIncrement]`
  key left at 0 gets the highest number in the table plus one. `AddRange(rows)` and the constructor
  `new TemporaryTable<T>(rows)` add several.
- **`Find(key…)`** returns the row with that key or null; **`Get(key…)`** throws `DF0643` if it is not there, like
  `IDataContext.GetAsync` on a stored table; `Contains(key…)` says whether it is. The values go in the order of the key
  fields, and a wrong number of values is an `ArgumentException`.
- **`Remove(row)`**, **`RemoveWhere(predicate)`** and **`Clear()`** take rows out. `Count` and `IsEmpty` say how many there
  are.
- Changing a key field of a row that is already in the table is allowed: the next lookup by key finds it by its new
  value, and the old value is free again.

## Queries and copies

- **`Query()`** is ordinary LINQ over the rows, sorted by the key: `totals.Query().Where(t => t.Amount > 1000).Sum(t => t.Amount)`.
  The async operators of `DotFoundry.Linq` (`ToListAsync`, `SumAsync`…) work on it too. Enumerating the table itself
  (`foreach (var row in totals)`) also goes in key order.
- The rows `Query()` returns are the table's own objects: changing them changes the table.
- **`CopyFromAsync(query)`** adds a copy of every row of a query (`await buffer.CopyFromAsync(data.Query<Item>().Where(…))`):
  the copies are independent, so changing them does not change the database. The table keeps the objects it is given,
  so a row read with `IDataContext.Query` and added directly with `Add` is still tracked and its changes would be
  saved: copy it first (`CopyFromAsync` or `row.Clone()`).

## Showing the rows

The [dialogs](../dialogs-triggers.md#picking-rows-and-opening-a-card-from-code) have overloads that take a temporary
table instead of filters:

| Call | Shows | Returns |
| --- | --- | --- |
| `LookupAsync<TPage, TEntity>(rows)` | The list `TPage` over the rows, to pick one | That row object of the temporary table, or null if the user cancels |
| `LookupAsync<TEntity>(rows)` | The table's lookup list (`[Table(LookupPage = …)]`, its `DrillDownPage` or its first list) | The same |
| `LookupManyAsync<TPage, TEntity>(rows)` | The list with the selection checkboxes | The marked rows, empty if the user cancels |

- The list has its columns, search, filters, sort, totals and paging, all in memory; it is read-only (no *Edit list*,
  *New*, *Delete* or actions).
- `TPage` must be an installed list over `TEntity`, which may be a stored or a virtual table (`DF0581`), and the user
  must be allowed to open it (`DF0584`).
- The question rules apply (`DF0204` with no user, `DF0205` after writing, `DF0206` with no answer).
- They are available in `IUserDialogs`, `ActionContext`, `PageContext` and the static `Dialog`.

`LookupManyAsync` is also the way to review computed rows before processing them: show what would be created and process
only the rows the user marks.

## What does not happen

A temporary table is plain memory, so nothing runs on its own:

- No save hooks (`OnInsert`, `OnModifyAsync`…), table events, field rules, change log, permissions or company.
  `data.CheckAsync(row)` checks a row's [validation rules](validations.md) without saving, if they matter.
- Its calculated fields (FlowFields) are not calculated: they keep whatever the code put in them. Computed fields
  calculated in memory are calculated when the rows are shown.
- It is not thread-safe and lives as long as the variable: to keep rows between actions, store them.

## Errors

| Code | When |
| --- | --- |
| `DF0642` | `Add` (or `AddRange`, `CopyFromAsync`) with a key that is already in the temporary table |
| `DF0643` | `Get` with a key that is not in the temporary table |

## Tests

`TemporaryRecordsTests` covers keys, auto-increment, LINQ, copies and both errors, and the lookups over a temporary table
in an action. In the [test kit](../extension-testing.md#page-triggers-and-questions), `session.Answer(row)` answers a lookup over a
temporary table with one of its rows.
