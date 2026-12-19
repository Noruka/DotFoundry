# Relations between tables

**English** · [Español](../es/sdk/relations.md)

A field that stores a value of another table carries a relation. It works for a table of the same extension or of
another one this extension depends on (`Dependencies` in `[assembly: Extension]`; the project references it with
`PrivateAssets="all"`, like `tests/Fixtures/Fabrikam.Vehicles`). A simple relation is declared with `[TableRelation]`:

```csharp
[MaxLength(20), Field("customer_no"), Caption("Customer No.")]
[TableRelation<Customer>(DisplayField = nameof(Customer.Name))]
public string CustomerNo { get; set; } = string.Empty;          // string? if the relation is optional
```

- By default it points to the primary key of the related table; an argument names another field
  (`nameof(Item.SearchName)`, `nameof(TableEntity.SystemId)`), unique or not. The field must have the same .NET type as
  the field it points to.
- **Foreign key** when the target is unique: the primary key (a single field, or completed by the row, see below) or
  `SystemId`. The synchronizer creates it (`fk_<table>_<field>`), also across schemas of different extensions.
  `OnDelete` chooses `Restrict` (default: the row cannot be deleted while something references it; the UI shows which
  table holds it), `Cascade` or `SetNull` (the field must allow null; only the field is cleared, never the company or the
  other key fields).
- **No foreign key** when the target is not unique (any other field, also one with `[Unique]`, whose index ignores empty
  values): the framework checks on save that some row has that value, and blocks deleting, or changing the value of,
  the last row that has it while something references it. `OnDelete = RelationDelete.None` turns that off; `Cascade` and
  `SetNull` are not possible (`DF0183`). Each save looks the value up, so the related table needs an index that starts
  with that field: without one the package validation warns with `DF0187`.
- Multi-company: every table is per company unless `[Table("x", DataPerCompany = false)]` (see `docs/environments.md`).
  Between two per-company tables the value is looked up in the row's company (the foreign key carries the company first);
  a shared table can only have a foreign key to a per-company table through `SystemId` (`DF0030`).
- On the card the field is edited with a Blueprint dropdown (`BbCombobox`) that searches on the server by the target
  field and by `DisplayField`, in batches of 50 with infinite scrolling (one option per value, even if several rows share
  it). A value that does not exist is rejected on save with an error next to the field.
- Each option shows the value and the display field (`C0001 · Acme`). With `ShowKey = false` (and a `DisplayField`) the
  dropdown and the read-only value (list cells, FactBoxes) show only the display field: for keys that are technical
  identifiers, such as the type name of a Role Center. The read-only text is looked up once per value and circuit, so use
  it for small related tables.
- A relation field added to a table that already has rows must allow null: otherwise, the default value of the
  existing rows would not be in the related table and the foreign key could not be created.
- All foreign keys carry `ON UPDATE CASCADE`: renaming the row they point to (see below) also changes
  the field of the rows that reference it. The synchronizer recreates those that were created without it.

## Relations with conditions and filters

Relations that depend on the row or filter the related table are declared in code: the table implements
`ITableRelations<T>` and lists them in its static `Relations` method, with typed expressions instead of text, so renaming a
field is a compiler error. A field cannot have both `[TableRelation]` and a line in `Relations` (`DF0185`).

```csharp
public class SalesLine : TableEntity, ITableRelations<SalesLine>
{
    public SalesLineType Type { get; set; }
    [MaxLength(20)] public string? No { get; set; }
    [MaxLength(10)] public string? VariantCode { get; set; }

    public static void Relations(RelationBuilder<SalesLine> r)
    {
        // Branches: the first whose When holds applies.
        r.Field(x => x.No).When(x => x.Type == SalesLineType.Item)
            .To<Item>().Where((x, i) => !i.Blocked).Display(i => i.Description);
        r.Field(x => x.No).When(x => x.Type == SalesLineType.Resource)
            .To<Resource>().Display(res => res.Name);

        // The variant of the line's item: the key (ItemNo, Code) is completed by the row.
        r.Field(x => x.VariantCode).To<ItemVariant>(v => v.Code).Where((x, v) => v.ItemNo == x.No);
    }
}
```

- `Field(x => x.F)` is the field that stores the value; `To<T>()` points to the primary key of `T` and
  `To<T>(t => t.Field)` to any field. `Display`, `ShowKey(false)` and `OnDelete(…)` are the attribute's `DisplayField`,
  `ShowKey` and `OnDelete`.
- `Where((x, t) => …)` limits which rows can be chosen: a comparison with a row field (`c.AccountNo == x.AccountNo`)
  takes the value of the row being edited, one with a constant filters always. `Where(t => !t.Blocked)` when the row is
  not needed; several calls are combined with AND. The dropdown only offers those rows and saving another one fails next
  to the field ("Contact '7' does not meet the filter Account No.=C0001.").
- If the target is a key field and `Where` takes the rest of the key from row fields (`v.ItemNo == x.No`), the relation
  is unique and gets a composite foreign key (`(company_name, no, variant_code) → item_variant(company_name, item_no, code)`);
  `To<ItemVariant>()` without a field picks the key field that `Where` leaves open. Other parts of `Where` are checked by the
  framework on top of the foreign key.
- `When(x => …)` makes the line a branch: several lines on the same field are evaluated in declaration order, the first
  whose `When` holds applies, one without `When` (at most one, it goes last) is the "otherwise", and with none active the
  field accepts any value (the card edits it as text). A key field cannot have branches (`DF0183`).
- `LookupOnly()` offers the dropdown but checks nothing and creates no foreign key.
- `When` and `Where` run in memory (to pick the branch while editing) and in SQL (dropdown, checks, deletes), so they
  only use stored fields of the row and of the related table, constants and enum values (also `ExtensibleEnum` values),
  `==`, `!=`, `<`, `<=`, `>`, `>=`, `&&`, `||`, `!`, yes/no fields, `new[] { … }.Contains(t.Field)`, `StartsWith`,
  `EndsWith` and `Contains` on text, and `== null`. Anything else is `DF0180` (`When`) or `DF0181` (`Where`); `When` cannot
  use the relation's own field.
- A conditional relation has no foreign key: the framework checks the value when validating the field (card, list,
  API, `IDataContext.ValidateAsync`) and on every save, also from code, when the field changes or anything its relation
  reads changes (the row fields in `When` and `Where`). The errors are the same as those of the foreign key: "'X' does not
  exist in Account.".
- Deleting a row that a relation without a foreign key references is prevented, like `Restrict` (`Cascade` and `SetNull`
  give `DF0183`; `None` allows it). Renaming it updates the rows that reference it through that relation, in its company,
  when the target is unique.
- The card's dropdown follows the row: if `Type` changes, it reloads with the other table. The simple comparisons of
  `Where` become fixed filters of the "Select from full list" dialog (and defaults of a row created there); the rest is
  applied as a fixed condition. The filter panel, the kanban and planning only use simple relations (one without `When`).

A table extension adds branches to a field of the table it extends, for example for a value it adds to an extensible
enum. The table's author allows it with `Extensible()` on the field (every branch of the field then needs `When`); the
added branches go after the table's own.

```csharp
[ExtendsTable<SalesLine>]
public class SalesLineRental : TableExtension<SalesLine>, ITableRelations<SalesLineRental>
{
    public static void Relations(RelationBuilder<SalesLineRental> r)
        => r.Base<SalesLine>().Field(x => x.No).When(x => x.Type == SalesLineTypes.Rental).To<RentalAsset>();
}
```

A branch on a field that is not `Extensible()`, or without `When`, is `DF0186`.

## Renaming records

Changing the key of a saved row is renaming it. It is possible on every table except virtual tables, setup tables,
tables with an auto-increment key and those without `[Key]`; `[Table("x", AllowRename = false)]` prevents it on a specific
table (`AllowRename = true` on one of those that cannot be renamed is `DF0184`).

- On the card the key of a saved row can be edited: when leaving the field it asks "Do you want to rename the
  record?", and on accepting the row is renamed and the address moves to the new key. The list in edit mode does not rename.
- From code: `await data.RenameAsync(customer, "C0099")` (the values of the `[Key]` fields in order, without the company), in the
  caller's transaction. Through the API, a `PATCH` that changes a key field renames after saving the rest.
  `TableService.RenameAsync(table, systemId, version, key)` is what the card and the API use.
- The order: the `TableEvent.OnBeforeRename` event, the table's `OnRename()`/`OnRenameAsync(data, ct)` hook (the row already
  has the new key; the previous one is read with `data.OriginalAsync(this)`), the `UPDATE` of the key (with the version read:
  if another session changed the row, a concurrency conflict), the conditional relations that point to the row and
  `TableEvent.OnAfterRename`. It does not go through `OnModify`. Foreign keys change on their own with `ON UPDATE CASCADE`.
- If a row with the new key already exists: "Customer 'C0099' already exists.". The change log records the change
  of each key field.
