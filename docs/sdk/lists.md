# Lists: filters, views, totals and search

**English** · [Español](../es/sdk/lists.md)

A list (`ListPage<T>`, and `ListPartPage<T>` inside another page) shows the rows of a table in a paginated grid. This
page covers what the user does with those rows and how the page adjusts it: the filter syntax, named views, totals
under the grid, the search box, and the drill-down and lookup that open other lists.

## Filters

The whole platform understands the same filter syntax (`DotFoundry.Metadata/FilterExpression`): the filter pane,
a list's address (`/tasks?State=<>Done&DueDate=..t`), `MatchesFilter` in a FlowField, widgets, diagrams and
views.

| Type | Means |
| --- | --- |
| `C100`, `<>C100` | equal, not equal |
| `>1000`, `>=1000`, `<1000`, `<=1000` | comparisons (numbers, dates, times and text) |
| `1000..5000`, `1000..`, `..5000` | between, from, up to |
| `Open\|Pending` | OR (the lowest precedence) |
| `>=10&<=20`, `<>Resolved&<>Closed` | AND |
| `(A\|B)&<>C` | parentheses |
| `''`, `<>''` | empty, not empty |
| `A*`, `*review*`, `C?00` | wildcards (text only, case-insensitive) |
| `@abc` | case-insensitive (text is already case-insensitive; accepted for compatibility) |
| `'a\|b'` | literal text in single quotes (`''` inside is a quote) |
| `Yes`, `No` | booleans (also `true`/`false`, `sí`, `1`/`0`) |
| `t`, `today`, `w`, `workdate` | today (work date = today) |
| `-7D`, `t+1M`, `CM`, `-CM`, `CW`, `CQ`, `CY`, `CM+1D` | date formulas: units `D`, `W`, `M`, `Q`, `Y`; `C` is the end of the period and `-C` its start (week from Monday to Sunday) |
| `%me` | the user code of the person querying (text; meant for `[UserCode]` fields) |

An enum is written by the member name or by its caption; an [extensible enum](enums.md), also by its ordinal, with the values the installed extensions add to it. Relative dates are computed when the
query runs, so the "Due this week" view (`DueDate` = `-CW..CW`) always looks at the current week. Text that cannot
be understood is rejected with the reason (`'x' is not a number.`, `A '(' is not closed.`, `Use Yes or No.`…): in the pane,
under the field; in code, with `DF0082` at compile time.

In the query, a simple expression (`<>C100`, `1..5`) becomes the grid's operator and is shown in the column
header; a compound one travels whole as text (`ListOperator.Matches`, `ListFilter.Of(field, "A*|B*")`) and is translated to
SQL in `TableQuery` (`ILIKE` for wildcards, `NOT` with `IS NULL` for `<>`).

## List views

A list can declare named filters that show up at the top of the filter pane. Choosing one navigates
to the list's address with its filters (it can be shared and you can go back as with any filter); *All* removes them.

```csharp
list.View("Open", v => v.Where(t => t.State, "<>Done"));
list.View("Overdue", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "..t-1D"));
list.View("Due this week", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "-CW..CW"));
```

A page extension adds views with `AddView(caption, …)`. A view without a caption, with a repeated caption or on a
field that is not from the table is `DF0082`.

In a list with infinite scrolling (`list.Paging(PagingMode.InfiniteScroll)`) you filter from the pane, not from the
column header: Blueprint 4.1.0, virtualized with `ItemsProvider`, renders "No results" without requesting data as soon as its
state carries a filter, so `ListView` keeps the filters there in a separate state and adds them to the query.

## List totals

Like the totals under a document's lines, a list or list part can show a totals bar
under the grid. Each column with `Total()` gets its total; `ShowCount()` adds the row count (useful in a
part, which does not have the header with the count).

```csharp
protected override void Build(ListBuilder<SalesLine> list)
{
    list.Column(l => l.Quantity).Total();                   // sum
    list.Column(l => l.Amount).Total().Format("N2");
    list.Column(l => l.UnitPrice).Total(TotalKind.Average); // also Min and Max
    list.ShowCount();
}
```

- They are computed in SQL (`TableService.TotalsAsync` → `TableAggregates.TotalAsync`) over **all** the rows that match
  the list's filters (pane, columns, view, `SourceTableView`, the part's link and search), not only the
  loaded ones. With no rows, the sum is 0 and the rest is empty.
- A FlowField can also be totaled (each row's subquery inside the aggregate); if the viewer cannot calculate it
  (`CanCalculate`), its total is empty like the column.
- With rows checked, under each total goes the selection's total ("Selected: …"). With "all matching" it is the
  same as the filter's and is not repeated.
- They are recalculated when the filters change, on reload and when a row edited or inserted inline is written.
- The format is the column's (`Format`); if it has none, `N0` for integers (except the average) and `N2` for the rest.

`Total()` on a column that is not numeric, on a page variable, on a group or filter pane field, or on
a page that is not a list, and `ShowCount()` outside a list, are `DF0320`.

## Search, drill-down and lookup

Three UI aids that come automatically from the metadata and are adjusted from
the page or the table:

```csharp
public sealed class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No);
        list.Column(c => c.Name);
        list.Column(c => c.Balance);
        list.SearchIn(c => c.No, c => c.Name, c => c.Email);  // without SearchIn: the visible searchable columns
        // list.Searchable(false);                             // no magnifier
    }
}

[Table("customer", LookupPage = typeof(CustomerList))]           // the list of the "Select from full list" button
public sealed class Customer : TableEntity { … }

[Table("sales_invoice", DrillDownPage = typeof(SalesInvoiceList))] // the list a calculated field over this table opens
public sealed class SalesInvoice : TableEntity { … }
```

- **Search**: the magnifier of every list searches in `SearchIn` or in the visible stored columns of text, number, date,
  yes/no or enum type (not in calculated fields, variables, FlowFilter, `[Media]` or JSON; `DF0140` if `SearchIn` names
  one of those). It is an OR across the fields: text that contains, enum whose display name contains, and number, date or
  yes/no equal if the text can be read as that type. For code it is `ListFilter.Search(fields, text)` in a `ListQuery`,
  which `TableQuery.Where` translates; count, delete all, actions and Excel respect it.
- **Drill-down**: the value of a FlowField in lists, cards and FactBoxes is a link to the list of its source table
  with the parts of its condition as address filters (a row field → equal to the row's value, or empty if it is null;
  a constant → the same comparison; a list → one of its values; `MatchesFilter` → the text as is; `Matches` with a
  `[FlowFilterField]` → whatever value the panel has, or nothing if it is empty). The list is `DrillDownPage` or, without it, the table's first `ListPage` (`MetadataModel.DrillDownPageFor`);
  `DF0141` if it is not a list of that table.
- **Lookup**: next to a relation's dropdown there is a button that opens the full list in a dialog to search, filter and
  choose. It is `LookupPage`, or the drill-down one (`MetadataModel.LookupPageFor`); `DF0142` if it is not a list of that
  table. The relation's filters (`Where`, conditionals) are applied as fixed filters. "New" only appears if that list is
  `[Page(DelayedInsert = true)]`. In a list cell in edit mode the button does not appear (it took almost the whole column
  width from the dropdown): there you search in the dropdown.

None has an analyzer rule. Sample: `Customer` and `SalesInvoice` in Acme.Customers; walkthrough
`tests/e2e/search.mjs`.
