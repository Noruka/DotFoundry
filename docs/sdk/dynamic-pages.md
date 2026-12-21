# Dynamic pages: Visible, Editable and variables

**English** · [Español](../es/sdk/dynamic-pages.md)

Fields visible or editable depending on the row, and page variables calculated when each record is read.
Everything is evaluated on the server over the loaded row; there is no JavaScript.

```csharp
public class OpportunityCard : CardPage<Opportunity>, IAfterGetRecord<Opportunity>
{
    [PageVariable, Caption("Open Activities")]
    public int OpenActivities { get; set; }

    public Task OnAfterGetRecordAsync(Opportunity o, RecordContext context)
    {
        OpenActivities = context.Data.Query<Activity>().Count(a => a.OpportunityNo == o.No && !a.Done);
        return Task.CompletedTask;
    }

    public bool IsOpen(Opportunity o) => !o.Closed;

    protected override void Build(CardBuilder<Opportunity> card)
    {
        card.Editable(o => !o.Closed, "This opportunity is closed and can no longer be changed.");
        card.Group("Stage", g =>
        {
            g.Field(o => o.ClosedOn).ReadOnly().Visible((Opportunity o) => o.Closed);
            g.Variable(() => OpenActivities);
        });
    }

    [PageAction("Mark as won", Enabled = nameof(IsOpen))]
    public Task MarkWon(Opportunity o, ActionContext<Opportunity> context) { … }
}
```

- **Visible**: `FieldBuilder.Visible((T r) => ...)` on a field or column (in a list the cell stays empty),
  `GroupBuilder.Visible(r => ...)` on a group and `PartBuilder.Visible(r => ...)` on a part or FactBox (based on the host
  record). On the card it is re-evaluated every time a field is saved.
- **Editable**: `FieldBuilder.Editable((T r) => ...)` on a field or column, `card.Editable(r => ..., message)` for the whole
  card (a notice at the top and all fields read-only) and `list.Editable(r => ...)` for rows in "Edit list". The
  rules look at the **saved** row, and `TableService.SaveAsync(page, row, version)` checks them again on the
  server: a change to a locked field is a `FieldValidationException`; to a locked row, a `PlatformException`
  with the page's message. They are page rules: to prevent a change wherever it comes from, the table still
  has `OnModify` and its [validation rules](validations.md). A card the user cannot save (no Modify permission on the table, or a source without
  `ModifyAsync`) shows every field read-only, and so does a field that the source fills in and ignores on save: mark it
  `.ReadOnly()` so it does not look editable.
- **Actions**: `[PageAction(Enabled = nameof(M), Visible = nameof(M))]` with `public bool M()` or `public bool M(T record)` in the
  same class. With `bool M()` it is a page boolean, without a row, and works on any action:
  for example, a state field of the class or a query. With `bool M(T record)` it is evaluated on the row, which in a
  list is the single selected one; without a row it does not restrict, and it only applies to row actions. When disabled, the button is grayed out;
  when hidden, it is not rendered. Sample in `tests/Fixtures/Acme.Customers` (customer card): "Hidden by a boolean" (`Visible`) and
  "Disabled by a boolean" (`Enabled`), both with `bool Off()`; covered by `tests/e2e/actions.mjs`.
  `PageActionRunner` also checks them when running (with the row read, if any). A badly
  declared `M` (another return type, other parameters, or `M(T)` on a page action) is `DF0083`.
- **Page variables**: public properties with `[PageVariable]` in the page class, rendered with
  `list.Variable(() => X)`, `g.Variable(() => X)` or `factBox.Variable(() => X)`. The page implements
  `IAfterGetRecord<T>` (one call per row; before each row the variables go back to their initial value) and, if it needs
  to read other tables for the whole batch, `IAfterGetRecords<T>` (one call with all the rows first, to avoid one
  query per row). `RecordContext` gives `Data` (read-only: whatever is changed is rolled back), `User`, `Now`, `Today`
  and cancellation. The loaded batch is calculated (a page of the list, the row of the card or of the FactBox), never the
  whole table; on the card, also after each save. A variable is not in the database: it cannot be sorted,
  filtered or shown in the filter panel (calculated fields are for that). Badly declared: `DF0084`.
- What is not available: variables declared from a page extension.
- **Page state and method conditions**: `[PageState]` on a page property keeps it across
  instances while the page is open, and `.Visible(nameof(M))` / `.Editable(nameof(M))` use a `bool M()` or
  `bool M(T)` of the page. See [Dialogs and page triggers](../dialogs-triggers.md#page-state-and-method-conditions).

## Page triggers and questions to the user

A page can implement `IOnOpenPage` (filters on open, or refusing to open), `IOnNewRecord<T>` (values of a new row),
`IOnQueryClosePage<T>` (staying when leaving) and put a "..." button next to a field with `.AssistEdit(nameof(M))`. The code
asks midway with `context.ConfirmAsync(...)` / `StrMenuAsync(...)` (or the static class `Dialog`), before writing
to the database. Sample in Northwind CRM (*My Opportunities* and the opportunity card); full guide in
[Dialogs and page triggers](../dialogs-triggers.md).
