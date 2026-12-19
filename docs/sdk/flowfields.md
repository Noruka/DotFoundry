# Calculated fields (FlowFields)

**English** · [Español](../es/sdk/flowfields.md)

A FlowField is a calculated field that aggregates another table: it has no column; it is a subquery over that table
that travels in the same query that brings the rows of the list or card (one query, not one per row). It is shown
read-only and, like any column, it can be sorted and filtered (the subquery goes into the `ORDER BY` and the
`WHERE`). It is a `[Computed]` property declared in the table's `IComputedFields<T>` (like the
[computed fields](computed-fields.md)) with typed expressions: the source table, its field and the condition that says
which of its rows count.

```csharp
public class Customer : TableEntity, IComputedFields<Customer>
{
    [Key, MaxLength(20)] public string No { get; set; } = string.Empty;

    [Computed] public decimal Balance { get; private set; }
    [Computed] public int InvoiceCount { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.Balance).Sum<SalesInvoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No && i.Open);
        c.Field(x => x.InvoiceCount).Count<SalesInvoice>((x, i) => i.CustomerNo == x.No);
    }
}

// In SalesInvoice: the customer's name.
c.Field(x => x.CustomerName).Lookup<Customer>(cu => cu.Name, (x, cu) => cu.No == x.CustomerNo);
```

| Method | What it calculates | Property type |
| --- | --- | --- |
| `Sum<T>(t => t.Field, …)` | sum of the source field (0 without rows) | the source field's (`decimal`, `int`...) |
| `Count<T>(…)` | rows that meet the condition | `int` |
| `Exist<T>(…)` | whether any row meets the condition | `bool` |
| `Lookup<T>(t => t.Field, …)` | the source field of the first row by primary key | the source field's, nullable (`string?`, `decimal?`) |
| `Min`, `Max` | minimum or maximum (null without rows) | the source field's, nullable |
| `Average` | average (null without rows) | nullable; `double?` if the source is an integer |

The condition `(x, t) => …` (optional: without it every row counts) is a chain of `&&` whose parts are:

- a source field equal to a field of the row: `i.CustomerNo == x.No`;
- a source field compared with a constant: `i.Open`, `!i.Blocked`, `t.Status != TicketStatus.Closed`,
  `i.Amount > 0`, `i.Note == null`;
- a source field in a constant list: `new[] { TaskState.Open, TaskState.Blocked }.Contains(t.State)` (instead of `||`);
- a FlowFilter field of the row: `x.DateFilter.Matches(t.Date)` (below);
- a filter text, for relative dates: `t.DueDate.MatchesFilter("..t-1D")`.

Anything else (`||`, a method, a calculation) is `DF0014`, which the metadata compiler also gives for a table that is not
installed, a source that is not a stored field, or a property type that does not match the method. A `MatchesFilter`
text that cannot be parsed is `DF0082`. Each part also becomes a filter of the [drill-down](lists.md#search-drill-down-and-lookup), which is why the
condition only takes these forms.

## Filtering by another calculated field

The source field of a condition can itself be a FlowField of the source table
(one level only): a task dependency filters by `FromState`, a `Lookup` of the state of the task it depends on, without
storing a boolean copy.

## FlowFilter fields (`[FlowFilterField]`)

They have no column, are not columns or card fields and only serve to filter
totals. They must be nullable. A condition `x.DateFilter.Matches(t.Date)` uses the filter the user has set on it, and is
ignored while it is empty; filtering by it does not remove rows from the list. In the filter panel they appear under
**Filter totals by**:

```csharp
[Field("date_filter"), Caption("Date Filter"), FlowFilterField]
public DateOnly? DateFilter { get; set; }

[Computed] public decimal HoursLogged { get; private set; }

// In Computed:
c.Field(x => x.HoursLogged).Sum<TimeEntry>(t => t.Hours, (x, t) => t.ProjectCode == x.Code && x.DateFilter.Matches(t.Date));
```

With `DateFilter` = `-CM..CM` the project list shows the hours of the current month.

## In code queries

`data.Query<Customer>().Where(c => c.Balance > 0).OrderBy(c => c.Balance)` is translated:
when compiling the query, `Querying/CalculatedFieldsQueries` replaces each FlowField (and each `Sql` computed field) with
its subquery. The rows `Query` returns arrive **uncalculated**; to get the values, `CalcFieldsAsync` ([Computed fields](computed-fields.md)). Relative
dates in a `MatchesFilter` (`t`, `-7D`) are fixed when the query is compiled for the first time: in a code query that
repeats over several days, prefer a filter with the date as a parameter.
