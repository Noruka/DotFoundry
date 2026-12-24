# Pages: addresses, navigation and saving

**English** · [Español](../es/sdk/pages.md)

A page is a class that derives from one of the page base types and describes its content in `Build`; the platform
renders it with Blazor Blueprint, with the action bar, filters, paging, saving and its own address. Extensions never
write Razor or CSS.

```csharp
[Page(UsageCategory.Lists)]
public class VehicleList : ListPage<Vehicle>
{
    protected override void Build(ListBuilder<Vehicle> list)
    {
        list.Column(v => v.Plate);
        list.Column(v => v.Model);
        list.Column(v => v.DailyRate).Format("N2");
        list.CardPage<VehicleCard>();                  // the key column links to its card
        list.OrderBy(v => v.Plate);
    }
}

[Page]
public class VehicleCard : CardPage<Vehicle>
{
    protected override void Build(CardBuilder<Vehicle> card) => card.Group("General", g =>
    {
        g.Field(v => v.Plate);
        g.Field(v => v.Model);
        g.Field(v => v.DailyRate);
    });
}
```

## Page types

| Base type | What it is | Covered in |
| --- | --- | --- |
| `ListPage<T>` | A paginated list of rows | [Lists](lists.md) |
| `CardPage<T>` | One record, with groups of fields | This page, [Controls and layouts](../components.md) |
| `ListPartPage<T>`, `FactBoxPage<T>` | A list or a set of fields shown inside another page | [Parts and FactBoxes](parts.md) |
| `SetupPage<T>` | The single row of a setup table | [Tables](tables.md#setup-and-number-series) |
| `WizardPage<T>`, `WorksheetPage<T>` | A step-by-step wizard; a journal of lines | [Wizards and journals](wizards-journals.md) |
| `DiagramPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>` | Visual views of a table | [Diagrams, calendar, kanban and Gantt](diagrams-planning.md) |
| `ApiPage<T>` | A table published over OData v4 | [API pages](api-pages.md) |
| `RoleCenter` | The home page of a profile | [Role Centers and widgets](role-centers.md) |

`[Page]` options:

| Option | Default | What it does |
| --- | --- | --- |
| `[Page(UsageCategory.X)]`, `[Page<TCategory>]` | None | The group the page appears in when searching with `Ctrl+K` (`Lists`, `Tasks`, `ReportsAndAnalysis`, `Documents`, `History`, `Administration`, or the extension's own: [Usage categories](icons-personalization.md#usage-categories)). Without a category, the page is not searchable and is opened from other pages, like a card from its list |
| `DelayedInsert` | `false` | New rows are inserted in the grid itself, or later on a card ([Inline insertion](#inline-insertion-delayedinsert)) |
| `Access` | `PageAccess.Internal` | `Public` or `Embedded` ([Public and embedded pages](public-embedded-pages.md)) |
| `Personalizable` | `true` | Whether users can personalize the page ([Personalize a page](icons-personalization.md#personalize-a-page)) |
| `ExcelExport`, `ExcelImport` | `true` on lists | The *Excel* menu of a list ([Excel from lists](excel-copy-company.md#excel-from-lists)) |

The caption of a page is its `[Caption]` or the class name split into words. A page shows the fields its `Build`
declares and nothing else. How each field is rendered (controls, formats, layouts of a card) is in
[Controls and layouts](../components.md); what changes per row (visibility, editability, variables) in
[Dynamic pages](dynamic-pages.md); the page's own logic in [Actions](actions.md) and
[Dialogs and page triggers](../dialogs-triggers.md).

## Addresses, navigation and saving

Every page has its own readable address and opening any detail **navigates** to it: the browser's back
button returns to the previous page and a link can be shared or reloaded. A list is its caption in lowercase with
hyphens (`/customers`, `/customers-scroll`, `/sales-invoices`); the card of a row is the list plus the record's
key (`/customers/C0001`; a composite key, one segment per field; without a key of its own, the `SystemId`); a new row,
`/customers/new`. A card that is not the declared card of any list uses its own caption (`/customer-tabs/C0001`).
When several lists declare the same card, a record stays under the list it was opened from (`/my-opportunities/OPP-00001`),
and so do its breadcrumb and *Back*; opened from anywhere else, it goes under the list that shows every row before one that opens
filtered (`IOnOpenPage` or a fixed table view).
If two extensions declare pages with the same caption, both are told apart with the name of their extension in front
(`/acme-customers/customers`). The filters a list is opened with (a Role Center cue) go in the query string with the
filter syntax (`/customers?Blocked=Yes&CreditLimit=..5000`), and the new card opened from a part
gets its link this way (`/customer-contact-card/new?CustomerNo=C0001`). The old addresses (`/page/{type}`,
`/page/{type}/{systemId}`) redirect to the readable one. All of them go after the customer and the environment
(`/default/production/customers/C0001`, see [environments](../environments.md)); `PageRoutes` returns them relative to that base, so
a hand-made link does not start with a slash either (`customers/C0001`). `Back` on a card goes back through the history when it was reached from the
app, and to its list when it was opened through a direct link. The route's list remembers its filters, ordering and page for the
duration of the browser session, so when you come back from the card it is as you left it.

A list can open the **card of another table** when a row is clicked, like the steps inbox that opens the
document: `list.OpensCard<ApprovalDocumentCard>(s => s.ApprovalNo)`, with the row field that holds the card's
key (its single-field primary key or its `SystemId`). The row, its link (the column of that field or, if it is not shown, the
first one) and *Detail* navigate to the card's address (that of its own list: `/approval-documents/12`); the list does not
offer *New*. Together with `CardPage<T>()`, pointing at something that is not a card, or with a field that does not have the key's type, is
`DF0111`.

The card **saves itself**, without a *Save* button: when you leave a field the
value goes through its [validation rules](validations.md) and, if accepted, **stays in the record** (the page variables are recalculated); if not,
the error stays under the field and what you typed is not lost. The record is **written** (`Modify`) when needed:

- when **leaving the page** (Back, a breadcrumb, `Ctrl+K`, the browser's back button, opening another page);
- before **running an action** of the page;
- when **reloading** from the bar;
- when a **part** needs it: adding, editing or opening a line, or running an action of the part
  (when moving from the header to the lines).

If it cannot be written (a hook rejects it, someone changed the row), the reason is shown and you neither leave nor continue to the
part; leaving again without changing anything discards what is pending. An indicator next to the title says *Unsaved changes*,
*Saving…*, *Saved* or *Not saved* (with an error). Reloading or closing the tab with unwritten changes makes the browser
ask first (`NavigationLock`): a full reload does not go through the app and would lose what is pending. An action that
reloads the page (`Hyperlink` to an address of this site) writes what is pending first and waits for the browser to
disarm that prompt, so it does not ask.

A new row is **inserted as soon as its key is complete** (when leaving the key field, the default
behavior) and the address changes to the row's without unmounting the card; if the insert fails (a relation without a value, a hook),
the error is shown and the next accepted field tries again. With a key numbered by a number series or auto-increment,
the key already counts as complete and the row is inserted when the first field is accepted. With `card.NewDialog(…)`, *New* asks for
the fields in a [dialog](#creating-in-a-dialog-newdialog) instead. With `[Page(DelayedInsert = true)]` on the
card, the new row is **not** inserted when the key is complete but when leaving it or when a part needs it (see
[Delayed insert on a card](#delayed-insert-on-a-card)). Leaving a new row with something typed but with the
key half filled warns about what is missing; leaving again discards it.

Lists are **read-only** by default; the pencil icon on the right of the bar (only with modify permission
and some editable column) switches to **inline editing** ("Edit list"), cell by cell: the grid is drawn as a sheet, with ruled cells
and the ones that cannot be edited shaded (no pencil per cell), and clicking a cell opens it in place, selects its row and shows
its field's editor and the focus inside, the value goes through its validation rules, and Enter, the accept icon or clicking another cell
accept it; Escape discards the change. The accepted value stays in the row and **the row is written when leaving
it**: opening a cell of another row, going back to read-only, reloading, running an action, creating a new
line or leaving the page; it checks that nobody changed the row since the list was loaded and, if it cannot be written,
it warns and does not leave the row. Changing the page or sorting does not lose an unwritten row. The same
indicator as on the card says whether there are unwritten rows, one is being saved or it was saved. In a part, the card that
contains it writes its own changes first (and is inserted, if it is new). The
columns declared `ReadOnly`, the key, calculated fields and system fields are not editable; a column rendered
as a badge or bar is edited with the default control for its type.

## Inline insertion (`DelayedInsert`)

By default **New** opens the card. A list or list part can declare that its new rows are created **in the
grid itself** with `DelayedInsert`:

```csharp
[Page(UsageCategory.Lists, DelayedInsert = true), Caption("Customer Comments")]
public class CustomerCommentList : ListPage<CustomerComment> { … }

[Page(DelayedInsert = true), Caption("Comments")]
public class CustomerCommentsPart : ListPartPage<CustomerComment> { … }   // on the card: card.Part<…>().Link(…)
```

With it, **New** switches the list to editing, adds an empty line at the top (with the link fields already set if it is a
part) and opens its first editable cell. The line is filled cell by cell (including the key, which on a new line does
have an editor, except an auto-increment one) and **is not saved cell by cell**: it is inserted when **leaving the line** (clicking another
row, another new line, reloading, going back to read-only or leaving the page). A new line that was not touched is discarded;
one that cannot be inserted (the key is missing, `OnInsert` rejects it or it already exists) warns and does not let you leave, with what you typed
intact. Inserted lines stay at the top until you stop editing and then move to their place according to the list's
ordering. On rows already saved the key is not editable. Insert permission is required; without modify permission, only
new lines are editable.

In a list, the list must let the key be filled in: every key field that is not auto-increment must be an
editable column or, in a part, come through its `Link`. Otherwise it is `DF0071`. `DelayedInsert` is only valid on `ListPage`,
`ListPartPage` and `CardPage` (`DF0071` when compiling the metadata; the analyzer already flags the attribute in the editor on
any other page).

### Delayed insert on a card

On a `CardPage`, `DelayedInsert` postpones the insert: the new row is not inserted when its key is complete but
**when leaving it** (leaving the page) or **when a part needs it** (adding its first line, editing or opening
one). It is meant for documents whose header should not exist until it is used, especially with a key numbered by a number series:
the number is taken on insert, not when the card is opened. Parts are shown as soon as the key is complete (with a
number series, from the start) and, when *New* is clicked in one, the header is inserted, the address changes to its own and the new line
inherits the number through the link. The row's actions are enabled once the key is complete, and running one inserts the
row first (before that, they stay disabled). Sample: the CRM account card (`Northwind.Crm.AccountCard`). For a record
that is created from a few fields, a [dialog](#creating-in-a-dialog-newdialog) fits better.

```csharp
[Page(DelayedInsert = true), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }   // Account.No with [NumberSeries]; card.Part<AccountContactsPart>()…
```

### Creating in a dialog (`NewDialog`)

With `card.NewDialog(…)`, **New** opens a dialog over the current page instead of an empty card: the user fills in what the
record needs, and **Create** inserts it and opens its card. Until then nothing is created, even when the key is complete, and
**Cancel** discards it. It is meant for records whose creation does real work or that should not exist half filled in: a
company, an environment, a user.

```csharp
[Page(DelayedInsert = true), Caption("Company")]
public class CompanyCard : CardPage<Company>
{
    protected override void Build(CardBuilder<Company> card)
    {
        card.Group("General", g => { g.Field(c => c.Name); g.Field(c => c.DisplayName); });
        card.NewDialog();                                    // all the fields the user can fill in
        // card.NewDialog(c => c.Name, c => c.DisplayName);  // only these
    }
}
```

- The fields keep the groups, order, controls and rules of the card. The key to fill in and the `NotBlank` fields are always
  asked for, even if they are not named, and so is whatever the record was opened with (`ActionContext.OpenNew`, a part's link).
  A group's `Description` is shown above its fields.
- `IOnOpenPage` and `IOnNewRecord` run as on the new card. If the insert is rejected, the reason is shown in the dialog with
  what was typed intact.
- A field that is not on the card is `DF0650`.
- It applies wherever a new record is opened: the list, a part, a calendar or an action. The address of a new card
  (`/companies/new`) still opens the empty card, so `DelayedInsert` still says when that one inserts.

The base system's cards (companies, users, roles, permission sets, profiles, number series, email accounts, job queue entries
and the Admin center cards) are created this way. The API client card is the exception: it inserts when its name is filled in,
because the secret is only shown when the client is created.

## Card controls and layouts

Each field is rendered with the Blazor Blueprint component that matches its type, or with the one requested by `.Control(FieldControl.X)`
(stars, slider, tags, mask, time, multi-select, color, rich text, image, badge,
barcode…), with options such as `.Range(...)`, `.Mask(...)`, `.Help(...)`, `.Importance(...)` or `.Style(...)`; the card lays out
its groups as cards, collapsible FastTabs or tabs (`card.Layout(CardLayout.FastTabs)`). The full inventory, with what
is left out and why, is in [`docs/components.md`](../components.md).

## Field tooltips and page about text

```csharp
[Page(AboutText = "A project with its plan, tasks and time. Hours logged on its tasks count against the budget.")]
public class ProjectCard : CardPage<Project>
{
    protected override void Build(CardBuilder<Project> card) => card.Group("General", g =>
    {
        g.Field(p => p.Code);
        g.Field(p => p.Manager).ToolTip("Who answers for this project's dates and budget.");
    });
}
```

- A field's tooltip comes from its table (`[ToolTip("…")]`, [Fields](fields.md#declare-a-field)); `.ToolTip("…")` on a
  card field or a list column gives this page its own text. A page extension changes it with
  `Modify(name, m => m.ToolTip("…"))` or on the fields it adds ([Extending other extensions](table-page-extensions.md)).
- On a card the caption of a field with a tooltip is underlined with dots and the text appears when the pointer rests on
  it; in a list it is the column header. A list column without a tooltip shows its `.Help(…)` there, since a list has no
  room for help under each cell.
- `[Page(AboutText = "…")]` is a short explanation of the page: an information button next to the title shows it.
- Both are translation keys, like captions. On an API page the field tooltips and the page's about text are the
  descriptions (`Core.Description`) of its properties and entity type in `$metadata`.
