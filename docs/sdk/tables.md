# Tables

**English** · [Español](../es/sdk/tables.md)

A table is a C# class that derives from `TableEntity`. Every public read/write property is a field, and the platform
creates and widens the PostgreSQL table when the extension is installed. No attribute is required: the class name in
snake_case is the table name and its properties in snake_case are the columns.

```csharp
public class Vehicle : TableEntity
{
    [Key, MaxLength(20)] public string Plate { get; set; } = "";
    [MaxLength(100)] public string Model { get; set; } = "";
    [MaxLength(20)] public string? CustomerNo { get; set; }
    public decimal DailyRate { get; set; }
    public DateOnly? InServiceSince { get; set; }
}
```

## Declare a table

- **Name.** The table is `<extension schema>.<class name in snake_case>` (`Vehicle` → `vehicle`). The physical name is
  its identity: renaming the class renames the table, which is a destructive change, so `[Table("vehicle")]` keeps the
  old name when the class is renamed ([Physical names](../data.md#physical-names)). Class names are unique in an
  environment (`DF0006`): prefix generic ones with the extension's name.
- **Caption.** The text users see is `[Caption("…")]` or, without it, the class name split into words. It is also the
  translation key ([Languages](../languages.md)).
- **Primary key.** `[Key]` on one or more fields, in declaration order. Without a key, rows are identified by their
  `SystemId`. A key field of type `int` can be numbered by the database ([Auto-increment fields](#auto-increment-fields-autoincrement))
  and a text key by a number series ([Setup and number series](#setup-and-number-series)).
- **Secondary keys.** `[Index(nameof(A), nameof(B))]` on the class creates an index, `Unique = true` makes the
  combination unique, and `[Unique]` on a field is the single-field shortcut ([Secondary keys](../data.md#secondary-keys)).
- **System fields.** `TableEntity` adds `SystemId`, `SystemCreatedAt/By`, `SystemModifiedAt/By` and, in a per-company
  table, `CompanyName` ([System columns](../data.md#system-columns)).
- **Defaults.** A new row takes the values the C# class gives it (`= ""`, `= true`); there is no separate init step.
- **Rules.** The table's field rules and change reactions (`IValidations<T>`, [Validation rules](validations.md)) and its
  save hooks (`OnInsert`, `OnModify`, `OnDelete` and their `…Async` versions, [Data access](data-access.md)) hold the
  business rules that must apply wherever a row is saved from.

`[Table]` options:

| Option | Default | What it does |
| --- | --- | --- |
| `[Table("name")]` | Class name in snake_case | Physical name, to keep a name when the class is renamed |
| `DataPerCompany` | `true` | Each company sees only its rows; `false` shares the table across the environment's companies |
| `Type` | `TableType.Normal` | `TableType.Virtual`: no PostgreSQL table, the rows come from a source ([Virtual tables](virtual-tables.md)) |
| `CopyWithCompany` | `true` | `false` leaves the table empty when a company is copied ([Copy company](excel-copy-company.md#copy-company)) |
| `AllowRename` | `true` | Whether the key of a saved row can be changed ([Renaming records](relations.md#renaming-records)) |
| `DrillDownPage` | The table's first list | List opened by a FlowField over this table ([Search, drill-down and lookup](lists.md#search-drill-down-and-lookup)) |
| `LookupPage` | `DrillDownPage` | List of the "Select from full list" dialog of a relation to this table |

```csharp
[Table("platform_plan", DataPerCompany = false, AllowRename = false)]
public class Plan : TableEntity { … }
```

## Changing a table

Adding a table, a field or an index, and widening a field, are applied on install. Removing or
narrowing anything is refused; it goes through `[Obsoleted(ObsoleteState.Pending)]`, an upgrade step that moves the data,
and later `[Obsoleted(ObsoleteState.Removed)]` ([Schema synchronization](../data.md#schema-synchronization)). The same
table can be extended by other extensions with new fields ([Extending other extensions](table-page-extensions.md)).

## Setup and number series

Two building blocks for configuration: a setup table with a single row per company, and number series that number
document keys.

- **Setup table**: a class that inherits from `SetupTable` (with `[Table]` like any other) has a single row
  per company; its key is `PrimaryKey`, inherited and always empty (another `[Key]` is `DF0080`). Code reads it with
  `await data.SetupAsync<CrmSetup>()`, which creates it with the C# default values if it does not exist yet.
- **Setup page**: `SetupPage<T>` is a card that always opens that row (creating it the first time), without
  "New" or "Delete", at its own address (`/crm-setup`); with `[Page(UsageCategory.Administration)]` it shows up in Ctrl+K.
- **Number series**: maintained by the administrator in `/no-series` (code, "Default Nos.", "Manual Nos.", "Date
  Order" and lines with a starting date, starting and ending number, increment and "Allow Gaps"). A key text field
  with `[NumberSeries<CrmSetup>(nameof(CrmSetup.AccountNos))]` is numbered automatically on insert if it is empty, with the
  series whose code is stored in that setup field; if typed by hand, the series must allow it (`DF0081`
  if the attribute is misplaced). The setup field carries `[NoSeriesCode]` to choose the series from a list.
- **`INumberSeries`** through injection: `GetNextNoAsync`, `PeekNextNoAsync`, `TestManualAsync`, `AreRelatedAsync` and
  `EnsureAsync` (create a series from installation). No gaps: the number is reserved in the transaction of whoever
  requests it, and two users numbering at the same time wait for each other.

```csharp
[Table("crm_setup"), Caption("CRM Setup")]
public class CrmSetup : SetupTable
{
    [MaxLength(20), Field("account_nos"), Caption("Account Nos."), NoSeriesCode]
    public string? AccountNos { get; set; }
}

public class Account : TableEntity
{
    [Key, MaxLength(20), Field("no"), Caption("No.")]
    [NumberSeries<CrmSetup>(nameof(CrmSetup.AccountNos))]
    public string No { get; set; } = string.Empty;
}

[Page(UsageCategory.Administration), Caption("CRM Setup")]
public class CrmSetupPage : SetupPage<CrmSetup> { /* Build like a card */ }

public sealed class CrmLifecycle(INumberSeries numbers) : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        await numbers.EnsureAsync("NW-ACC", "Northwind accounts", "NW-5000", manualNos: true);
        (await context.Data.SetupAsync<CrmSetup>()).AccountNos = "NW-ACC";
    }
}
```

## Auto-increment fields (`[AutoIncrement]`)

With `[AutoIncrement]`, PostgreSQL numbers the field on insert (a `GENERATED BY DEFAULT AS IDENTITY` column):

```csharp
[Key, AutoIncrement]
[Field("entry_no"), Caption("Entry No.")]
public int EntryNo { get; set; }
```

Only on a **primary key** field (`[Key]`, single or composite: the lines of a document with `DocumentNo` +
`LineNo`), only of type **`int`** and only one per table; any other use is `DF0070`, in the
analyzer and when compiling the metadata. The field is not editable: the card and the list show it empty until the row is
inserted and then with its number, and a new row does not wait for it to have a value (the card inserts it when the first
field is accepted if the rest of the key is complete). A number set by hand in code is respected (imports). The counter belongs to
the table, not to each company, and it can leave gaps: a failed insert consumes its number. Turning an existing field into
an auto-increment one is a lossless change: the synchronizer adds the identity and moves the counter forward to the highest
existing number; removing `[AutoIncrement]` leaves the data as it is.
