# Declarative queries

**English** · [Español](es/queries.md)

A query declares in C# which tables it reads, how they are joined, which columns it groups or sums and with which
filters, and the platform translates it into **a single SQL statement**. It serves for "sales by customer and year",
"open tickets by agent" or any summary that today would have to be written with LINQ in each place (2026-12-03, item 3.5
of the base system review).

The result behaves like a **read-only table**: a `ListPage`, the home page widgets (cues and charts), an `ApiPage` and
code (`data.Query<Row>()`) read it unchanged, with filters, sorting and paging in SQL.

## Declaring a query

A query is two classes: the **row** (`QueryRow`), with a public `get; set;` property per column, and the
**definition** (`QueryDefinition<TRow>` with `[Query("name")]`), which links each property to its source. The row has no
`[Table]` or `[Field]`: it has no table in PostgreSQL. The query name is snake_case and unique in the extension, like a
table's.

```csharp
using DotFoundry.Pages;
using DotFoundry.Queries;
using DotFoundry.Tables;

[Caption("Customer Sales")]
public class CustomerSalesRow : QueryRow
{
    public string CustomerNo { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public int Year { get; set; }
    public decimal Amount { get; set; }
    public int Invoices { get; set; }
    public DateOnly? PostingDateFilter { get; set; }   // filter field: not a column
}

[Query("customer_sales")]
public class CustomerSales : QueryDefinition<CustomerSalesRow>
{
    protected override void Build(QueryBuilder<CustomerSalesRow> q)
    {
        var customer = q.From<Customer>().Where(c => c.Blocked, "No");              // fixed filter
        var invoice = customer.Join<SalesInvoice>(QueryJoin.Inner)
            .On(i => i.CustomerNo, c => c.No);                                     // several On = all at once

        q.Group(r => r.CustomerNo, customer, c => c.No);
        q.Group(r => r.CustomerName, customer, c => c.Name);
        q.Group(r => r.Year, invoice, i => i.PostingDate, DatePart.Year);
        q.Sum(r => r.Amount, invoice, i => i.Amount);
        q.Count(r => r.Invoices, invoice);
        q.FilterField(r => r.PostingDateFilter, invoice, i => i.PostingDate);

        q.OrderBy(r => r.Year, descending: true).OrderBy(r => r.Amount, descending: true);
    }
}
```

The complete sample is in `tests/Fixtures/Acme.Customers`: the query (`Queries/CustomerSales.Query.cs` and its row
`Queries/CustomerSalesRow.QueryRow.cs`), the list with drill-down (`Pages/CustomerSalesList.Page.cs`), the Role Center
chart (`Widgets/SalesByYearChart.Widget.cs`) and the API page (`Pages/CustomerSalesApi.Page.cs`).

### Data items and joins

- `q.From<T>()` is the first data item: the table each row comes from. There is only one.
- `item.Join<T>(QueryJoin.X)` hangs another one from a previous one; `.On(ownField, previousField)` says which fields
  must match (several `On`, all at once; same types).
  - `Inner`: only the rows with a match on both sides.
  - `Left`: all rows of the previous one; this one's columns are empty if there is no match (they must be nullable,
    except the `Sum` and `Count` totals, which give 0).
  - `Cross`: each row with each row, without `On`.
- `item.Where(x => x.Field, "filter")`: a fixed filter with the [filter syntax](sdk/lists.md#filters) (`"No"`,
  `"Open|Pending"`, `"-CM..CM"`, `"<>''"`), applied to that table before joining it.
- Up to 8 tables per query. Only tables stored in PostgreSQL from the extension itself or from those it depends on: no
  virtual tables, no table extensions, no other queries.
- Each table's company filter is already part of its read: a query in company A does not see rows from B, and a shared
  table (`DataPerCompany = false`) is simply joined.

### Columns

| Method | What it gives | Column type |
| --- | --- | --- |
| `Group(col, item, field)` | The field's value; if the query has any total, it groups by it (`GROUP BY`) | The field's (nullable if it can be missing) |
| `Group(col, item, date, DatePart.Year\|Month\|Day)` | The year, month number or day of a date (`DateOnly`, `DateTime`, `DateTimeOffset` in UTC) | `int` or `int?` |
| `Sum` | The sum; with no values, 0 | The numeric field's |
| `Average` | The average | `decimal`, `double` or `float` |
| `Min`, `Max` | The smallest or largest value | The field's |
| `Count(col)` / `Count(col, item)` | How many rows; with an item, how many have a match in it (what counts in a `Left`) | `int` or `long` |

Each row property is a column or a filter field, only once; a property that is neither carries `[NotMapped]`. Sources
are columns of their table: no calculated fields, no JSON, no table extension fields (outside this first version).
`[Caption]`, `[DecimalPlaces]` and `[BlankZero]` on the row work as on a table.

### Filters, sorting and Top

- `q.FilterField(r => r.Filter, item, field)`: a filter field, a nullable row property that is not a column. It appears
  in the list's filter panel, under "Filter totals by", and filters the field **before grouping** (each customer's 2026
  sales). It is the same mechanism as a table's `[FlowFilterField]`.
- `q.Where(r => r.Column, "filter")`: a fixed filter **after grouping** (`HAVING`), for example `">1000"` on a total.
- `q.OrderBy(r => r.Column, descending)`: the order the list shows if the user does not sort; several calls, several
  levels. The grouped columns follow.
- `q.Top(n)`: only the first `n` rows in that order (the user's filters apply to those `n`).

## Using it

| Where | How |
| --- | --- |
| List | `class CustomerSalesList : ListPage<CustomerSalesRow>`: columns, filter panel, sorting, views, totals, paging, Excel. No "New", "Edit list" or "Delete". |
| Drill down | `list.DrillDown<SalesInvoiceList, SalesInvoice>().Link(i => i.CustomerNo, r => r.CustomerNo)`: clicking the row's link (its first column) opens that list filtered by the row's values (`/sales-invoices?CustomerNo=C0001`). Works on any list without a card. |
| Home page | `ChartWidget<CustomerSalesRow>`, `CueWidget<CustomerSalesRow>`, `ListWidget<CustomerSalesRow>` as on a table. |
| API | `ApiPage<CustomerSalesRow>` with `[ApiPage(...)]`: only `GET` with `$filter`, `$orderby`, `$top`, `$skip`, `$count`; writing returns 405 and there are no change subscriptions. |
| Code | `data.Query<CustomerSalesRow>().Where(r => r.Year == 2026).ToListAsync()`: an `IQueryable` that can be further composed with LINQ, in the same statement. |
| Code, with filter fields | `data.Query<CustomerSalesRow>(f => f.Set(r => r.PostingDateFilter, "-CY..CY"))`: filter fields filter before grouping; a `Set` on a column, after. |

Rows are not tracked: `data.Add`/`data.Remove` of a query row, or saving it, throws `PlatformException` with `DF0277`.
Page actions of a list over a query do work: they receive the selected rows.

The pages a query supports are lists, list parts, FactBoxes and API pages (`DF0276` for the rest, or for a list with a
card, `DelayedInsert`, attachments, change log or public access).

## Permissions

Reading a query requires **reading each source table** (`PrincipalPermissions.Can`): without any of them, the page does
not appear in Ctrl+K, the list, the widget and the API reject it and an extension's code reads it only if it has that
permission, direct or indirect (`[IndirectPermission]` on each table; see
[Permissions in code](security.md#permissions-in-code)). A query never grants permission to insert, modify or delete.
There is no permission of the query itself.

## How it works

- **Metadata.** `MetadataCompiler.Queries` (after tables and before pages) runs `Build` and compiles the row as a table:
  `TableMetadata.Query` (`QueryMetadata`: data items, columns, filter fields, column filters, order and `Top`) and
  `IsQuery`. Each property is a normal `FieldMetadata` (filter fields with `IsFlowFilter`), so the list, the filter
  panel, the widgets and the API treat it like any table. `TableMetadata.IsStored` (neither virtual nor query) is what
  everything that needs a table in PostgreSQL checks: the EF Core model, the synchronizer, the change log, copy company,
  file cleanup.
- **SQL.** `DotFoundry.Data/Querying/QueryExpressions` builds the `IQueryable`: the read of each table (with the company
  filter, its fixed filters and the set filter fields) → `SelectMany` over an intermediate row (`JOIN`; `LEFT JOIN` with
  `DefaultIfEmpty`; `CROSS JOIN`) → `GroupBy` with the row itself as key if there are totals → projection to the row →
  `HAVING`, order and `Take`. `PlatformDbContext.Query(table)` returns it for a query, and `Query(table, FlowScope)` with
  the filter fields; whatever the user asks for afterwards (column filters, order, page, count) `TableQuery` adds on
  top, in the same statement.
- **Row identity.** `SystemId` is `md5(values of the grouped columns separated by |)::uuid`, computed in SQL by the
  `QueryExpressions.RowId` function that `PlatformDbContext` registers: the same on every read, so the list selects,
  pages and finds a row by it. In a query without totals, it is all the columns; two rows with the same values share an
  id (a null and an empty text too; an extensible enum is not part of the id).
- **Performance.** A join on fields without an index over large tables is slow: declare `[Index]` on the `On` fields.
  The platform does not create indexes on its own.

## Outside this version

Writing through a query, query extensions, `FullOuterJoin` (EF Core does not translate it), calculated fields or table
extension fields as a column, free expressions as a column (`i => i.Amount * i.Qty`) and a permission of the query
itself.

## Errors

`DF0270`–`DF0278`, in [Error codes](errors.md#declarative-queries-df0270df0279).
