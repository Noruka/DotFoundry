# Computed fields

**English** · [Español](../es/sdk/computed-fields.md)

A computed field is calculated from the row itself, like a *computed* property of a component: no
column, read-only, with its calculation declared in the table. The property carries `[Computed]` and `{ get; private set; }`
(without `[Field]`, its name is the property's in snake_case), and the table implements `IComputedFields<T>` with a
static `Computed` method that defines each one exactly once:

```csharp
public class Customer : TableEntity, IComputedFields<Customer>
{
    [Computed, Caption("Available Credit")]
    public decimal AvailableCredit { get; private set; }

    [Computed, Caption("Credit Used %")]
    public decimal CreditUsedPct { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.AvailableCredit).Sql(x => x.CreditLimit - x.Balance);
        c.Field(x => x.CreditUsedPct).Value(x => x.CreditLimit == 0 ? 0 : Math.Round(x.Balance / x.CreditLimit * 100, 1));
    }
}
```

| Form | Where it is calculated | Sort and filter | Used for |
| --- | --- | --- | --- |
| `.Sql(x => …)` | In the same query as the row (like a FlowField) | Yes, also in code queries and in totals | Arithmetic and text over columns, FlowFields and other `Sql` |
| `.Sum<T>(…)`, `.Count<T>(…)`… | In the same query as the row | Yes | FlowFields: aggregates over another table ([Calculated fields](flowfields.md)) |
| `.Value(x => …)` | In memory, on read, and again on the card each time a field is accepted | No | What does not translate to SQL and reads no data |
| `.ValueAsync((x, ctx) => …)` | In memory, one call per row, with `RecordContext` (data, user, today) | No | What reads data, with few rows (the card) |
| `.Batch((rows, ctx) => …)` | In memory, one call for the whole chunk; returns a row → value dictionary | No | What reads data in a list: one query for all rows |

In-memory ones are calculated in the order they are defined, after the FlowFields and the `Sql` ones (which already have
a value), in the list, the card, FactBoxes, the API, Excel and reports (everything that reads through `TableService`).
They run as extension code, with the permissions of whoever is acting plus the table's indirect ones, in a unit of work
that is rolled back: whatever they change is not saved. If one fails in a list, the field keeps its default value for the
whole chunk and the list warns once ("'...' could not be calculated..."); on the card it appears as a page error. In the
list, the column of an in-memory computed field cannot be sorted or filtered and does not appear in the filter panel; a
`Total()` on it is `DF0154`.

From code, `Query` brings the rows uncalculated and `CalcFieldsAsync` calculates FlowFields and computed fields:

```csharp
var customers = await data.Query<Customer>().Where(c => c.AvailableCredit < 0).ToListAsync(); // Sql: translated
await data.CalcFieldsAsync(customers);                    // all calculated fields, with one Batch for all rows
await data.CalcFieldsAsync(customer, c => c.Balance);     // only those
```

Using an in-memory computed field in a query (`Where(c => c.CreditUsedPct > 80)`) throws with `DF0154`. A calculated
field whose source table the acting user cannot read stays uncalculated, as in the list. The `Sql` expression can only use
fields of the row (not the whole row or in-memory fields) and is checked when validating the package: if EF Core does not
translate it to SQL, `DF0152`. Computed fields are declared on tables; a table extension only declares FlowFields, and a
virtual table no `Sql` ones (`DF0153`). The other codes (`DF0150`–`DF0156`) are in [errors.md](../errors.md#computed-fields-df0150df0159).
