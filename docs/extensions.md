# Installable extensions

**English** · [Español](es/extensions.md)

An extension is a C# project that references only `DotFoundry.Sdk` and declares tables and pages with attributes. `[Page(UsageCategory.Lists)]` gives a page its usage category: with it, the page appears in the search (`Ctrl+K`) within that group (`Lists`, `Tasks`, `ReportsAndAnalysis`, `Documents`, `History`, `Administration`, or a group the extension declares itself: [Extension usage categories](#extension-usage-categories)); a `[Page]` without a category is not searchable and is opened from other pages, like a card from its list.
It is distributed as an ordinary `.nupkg` (`dotnet pack`), whose **package id is the extension id**
(`[assembly: Extension("acme.sales")]` ↔ `<PackageId>acme.sales</PackageId>`).

## Addresses, navigation and saving

Every page has its own readable address (2026-10-10) and opening any detail **navigates** to it: the browser's back
button returns to the previous page and a link can be shared or reloaded. A list is its caption in lowercase with
hyphens (`/customers`, `/customers-scroll`, `/sales-invoices`); the card of a row is the list plus the record's
key (`/customers/C0001`; a composite key, one segment per field; without a key of its own, the `SystemId`); a new row,
`/customers/new`. A card that is not the declared card of any list uses its own caption (`/customer-tabs/C0001`).
If two extensions declare pages with the same caption, both are told apart with the name of their extension in front
(`/acme-customers/customers`). The filters a list is opened with (a Role Center cue) go in the query string with the
filter syntax (`/customers?Blocked=Yes&CreditLimit=..5000`), and the new card opened from a part
gets its link this way (`/customer-contact-card/new?CustomerNo=C0001`). The old addresses (`/page/{type}`,
`/page/{type}/{systemId}`) redirect to the readable one. All of them go after the customer and the environment
(`/default/production/customers/C0001`, see [environments](environments.md)); `PageRoutes` returns them relative to that base, so
a hand-made link does not start with a slash either (`customers/C0001`). `Back` on a card goes back through the history when it was reached from the
app, and to its list when it was opened through a direct link. The route's list remembers its filters, ordering and page for the
duration of the browser session, so when you come back from the card it is as you left it.

A list can open the **card of another table** when a row is clicked (2026-10-19), like the steps inbox that opens the
document: `list.OpensCard<ApprovalDocumentCard>(s => s.ApprovalNo)`, with the row field that holds the card's
key (its single-field primary key or its `SystemId`). The row, its link (the column of that field or, if it is not shown, the
first one) and *Detail* navigate to the card's address (that of its own list: `/approval-documents/12`); the list does not
offer *New*. Together with `CardPage<T>()`, pointing at something that is not a card, or with a field that does not have the key's type, is
`DF0111`.

The card **saves itself** (2026-10-10 and 2026-10-17), without a *Save* button: when you leave a field the
value goes through `OnValidate` and, if accepted, **stays in the record** (the page variables are recalculated); if not,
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
the key already counts as complete and the row is inserted when the first field is accepted. With `[Page(DelayedInsert = true)]` on the
card, the new row is **not** inserted when the key is complete but when leaving it or when a part needs it (see
[Delayed insert on a card](#delayed-insert-on-a-card)). Leaving a new row with something typed but with the
key half filled warns about what is missing; leaving again discards it.

Lists are **read-only** by default; the pencil icon on the right of the bar (only with modify permission
and some editable column) switches to **inline editing** ("Edit list"), cell by cell: clicking a cell opens it with
its field's editor and the focus inside, the value goes through `OnValidate`, and Enter, the accept icon or clicking another cell
accept it; Escape discards the change. The accepted value stays in the row and **the row is written when leaving
it** (2026-10-17): opening a cell of another row, going back to read-only, reloading, running an action, creating a new
line or leaving the page; it checks that nobody changed the row since the list was loaded and, if it cannot be written,
it warns and does not leave the row. Changing the page or sorting does not lose an unwritten row. In a part, the card that
contains it writes its own changes first (and is inserted, if it is new). The
columns declared `ReadOnly`, the key, calculated fields and system fields are not editable; a column rendered
as a badge or bar is edited with the default control for its type.

### Inline insertion (`DelayedInsert`)

By default **New** opens the card. A list or list part can declare that its new rows are created **in the
grid itself** with `DelayedInsert` (2026-10-11):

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

#### Delayed insert on a card

On a `CardPage` (2026-10-17), `DelayedInsert` postpones the insert: the new row is not inserted when its key is complete but
**when leaving it** (leaving the page) or **when a part needs it** (adding its first line, editing or opening
one). It is meant for documents whose header should not exist until it is used, especially with a key numbered by a number series:
the number is taken on insert, not when the card is opened. Parts are shown as soon as the key is complete (with a
number series, from the start) and, when *New* is clicked in one, the header is inserted, the address changes to its own and the new line
inherits the number through the link. The row's actions are enabled once the key is complete, and running one inserts the
row first (before that, they stay disabled). Sample: the CRM account card (`Northwind.Crm.AccountCard`). The base
system's cards (companies, users, roles, permission sets, profiles, number series, email accounts, job queue entries and
the Admin center cards) use it too, so nothing is created while the card is being filled in; the API client card is the
exception, because the secret is only shown when the client is created.

```csharp
[Page(DelayedInsert = true), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }   // Account.No with [NumberSeries]; card.Part<AccountContactsPart>()…
```

### Auto-increment fields (`[AutoIncrement]`)

With `[AutoIncrement]`, PostgreSQL numbers the field on insert (a `GENERATED BY DEFAULT AS IDENTITY` column):

```csharp
[Key, AutoIncrement]
[Field("entry_no"), Caption("Entry No.")]
public int EntryNo { get; set; }
```

Only on a **primary key** field (`[Key]`, single or composite: the lines of a document with `DocumentNo` +
`LineNo`), only of type **`int`** and only one per table (2026-10-11); any other use is `DF0070`, in the
analyzer and when compiling the metadata. The field is not editable: the card and the list show it empty until the row is
inserted and then with its number, and a new row does not wait for it to have a value (the card inserts it when the first
field is accepted if the rest of the key is complete). A number set by hand in code is respected (imports). The counter belongs to
the table, not to each company, and it can leave gaps: a failed insert consumes its number. Turning an existing field into
an auto-increment one is a lossless change: the synchronizer adds the identity and moves the counter forward to the highest
existing number; removing `[AutoIncrement]` leaves the data as it is.

## Card controls and layouts

Each field is rendered with the Blazor Blueprint component that matches its type, or with the one requested by `.Control(FieldControl.X)`
(stars, slider, tags, mask, time, multi-select, color, rich text, image, badge,
barcode…), with options such as `.Range(...)`, `.Mask(...)`, `.Help(...)`, `.Importance(...)` or `.Style(...)`; the card lays out
its groups as cards, collapsible FastTabs or tabs (`card.Layout(CardLayout.FastTabs)`). The full inventory, with what
is left out and why, is in [`docs/components.md`](components.md).

## Parts, FactBoxes and filter pane

A page can place other pages inside it (2026-10-10):

- **`ListPartPage<T>`** (ListPart): a list shown inside another page. On a card it goes in the content, below
  the groups, with `card.Part<CustomerContactsPart>()`; in the right side panel, with `FactBox<T>()`. It is linked to the
  host record: `.Link<CustomerContact>(c => c.CustomerNo, c => c.No)` (part field,
  host field; it can be repeated). The link filters the part without the user seeing it or being able to remove it, and a
  new record created from it (**New** navigates to its card with the link in the address) is born with those fields filled in.
  Rows open in their card (`CardPage<T>()`), and when going back the part is reloaded.
  Like a card group, it collapses and expands by clicking its title or the chevron (`Shared/FoldableCard`): when collapsed it does not load
  its rows, and the state is remembered per page for the life of the circuit (`Services/CardFolds`).
- **`FactBoxPage<T>`** (CardPart): read-only fields (`factBox.Field(c => c.CreditLimit).Format("N2")`) for the right side
  panel, `list.FactBox<CustomerDetailsFactBox>()` or `card.FactBox<…>()`. On the same table as the host
  page it shows the current record; on another table, the first record that matches the `Link`. In a list, the
  FactBoxes follow the selected row (the last one checked or clicked); with no row, they ask for one to be selected.
- The **FactBox pane** collapses and expands with the panel icon on the right of the action bar (it starts
  open); a list's **filter pane**, with the *Filters* button (it starts collapsed). Both slide when opening
  and closing (`Shared/SidePane`, Tailwind width transition; the content is unmounted once it finishes closing).
  The state is remembered per page during the session.
- The **filter pane** starts with only the fields that already have a filter (those from the address or from a view) and with the
  **Add filter** selector you add whichever are needed; **Remove** takes the field out of the pane and clears
  its filter. The fields are the list's columns and the ones declared with `list.FilterField(c => c.Email)`. Each one has
  the control that suits it: an **enum** has a multi-option drop-down; a field with `[TableRelation]` has a
  multi-select that searches the related table on the server (batches of 50, like the card's lookup); the rest, a
  text box with the filter syntax (see [Filters](#filters)).
  The drop-down choices are written as a list of values (`Open|Pending`, the filter syntax). An expression that
  is not a list (`<>Done`, wildcards, dates) stays in the text box. No box has placeholder text.
  It writes to the same filter state as the grid headers, so what is set in one place shows in the other; text
  that cannot be understood is explained under the field and does not filter. Changing the pane does not rewrite the address: **views** and
  links do carry their filters in it. At the top are the list's **views** and, if the table has
  `[FlowFilterField]` fields, a **Filter totals by** section with them (also only those set or added).
- Parts have no usage category (they do not show up in `Ctrl+K`). A part that is not an installed `ListPartPage` or
  `FactBoxPage` is `DF0020`; a `Link` between fields that do not exist or have different types, `DF0021`. Both types
  go in any zone: a `FactBoxPage` in the content is rendered as a collapsible card with its fields, and a
  `ListPartPage` in a side panel, as an embedded list.

### Composite pages: zones and named elements

Since 2026-11-25 the layout of a list or a card is a **tree of named elements** spread over three
zones. `ListBuilder` and `CardBuilder` derive from `PageBuilder<T>`, which adds the generic parts; the usual methods (`Group`, `Part`,
`FactBox`, `Column`…) stay the same and are shortcuts over that tree.

| Zone | Method | What it accepts |
| --- | --- | --- |
| Content | `Content(c => …)` | groups, parts, rows, tabs and, in a list, the table (`Repeater`) |
| Left pane | `Start(s => …)` | parts (`Part<T>()`) |
| Right pane | `End(e => …)` | parts; `FactBox<T>()` is the shortcut |

```csharp
// A list with its table at the top, a row below with the activities of the selected opportunity and a summary, and the
// account statistics in the left pane.
list.Content(c => c.Row("Selected", r =>
{
    r.Part<OpportunityActivitiesPart>().Caption("Activities").Span(8).Link<Activity>(a => a.OpportunityNo, o => o.No);
    r.Group("Summary", g => { g.Field(o => o.Stage); g.Field(o => o.ExpectedClose); }).Columns(1).Span(4);
}));
list.Start(s => s.Part<AccountStatisticsFactBox>().Caption("Account").Link<Account>(a => a.No, o => o.AccountNo));

// A card with tabs in the content.
card.Content(c => c.Tabs("Details", t =>
{
    t.Tab("Billing", b => b.Group("Invoicing", g => g.Field(x => x.PaymentTerms)));
    t.Tab("Shipping", s => s.Part<ShipToAddressesPart>().Link<ShipToAddress>(a => a.CustomerNo, x => x.No));
}));
```

- **Elements**: `Group(caption, …)`, `Part<T>()`, `Repeater()` (a list's table; if it is not placed, it goes first in the
  content), `Row(name, …)` (a 12-column grid: each child takes `Span(n)`, from 1 to 12, from large screens
  up; without `Span`, the whole row) and `Tabs(name, t => t.Tab(caption, …))`. In a list, groups show the selected row
  read-only; on a card they are edited as usual, with their layout (`Cards`, `FastTabs`, `Tabs`).
- **Names**: every element has one, unique on the page, and it is the anchor for extensions and the key for
  personalization. They are derived automatically: a group's caption, the class name of a part (`AccountContactsPart`),
  `Repeater` for the table and the property for a field. `.Name("…")` sets another one and overrides the derived one; it is needed, for
  example, to place the same part twice.
- **Following another part** (`FromPart`): `card.FactBox<ContactDetailsFactBox>().FromPart<AccountContactsPart>()` (or
  `.FromPart("name")`) makes the part follow the row chosen in that `ListPart` of the same page instead of the
  host record; the `Link` is then written against that part's table, and without a `Link` a `FactBoxPage` on the
  same table shows the chosen row. While no row is chosen, it asks for one to be chosen.
- Groups and parts can still be reordered and hidden in *Personalize*: each one takes the slots of its kind in
  its container, in the personalized order.
- Compiler rules: repeated name, `DF0022`; a group, row or tab in a side pane, a table outside the top-level content
  of a list or repeated, or anything other than the table in the content of a `ListPart`, `DF0024`;
  `Span` outside 1 to 12 or on an element that is not in a row, `DF0025`; `FromPart` to a part that does not exist, that is not a `ListPart`, to itself or with a
  `Link` against fields that are not from its table, `DF0026`.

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

An enum is written by the member name or by its caption; an [extensible enum](#extensible-enums), also by its ordinal, with the values the installed extensions add to it. Relative dates are computed when the
query runs, so the "Due this week" view (`DueDate` = `-CW..CW`) always looks at the current week. Text that cannot
be understood is rejected with the reason (`'x' is not a number.`, `A '(' is not closed.`, `Use Yes or No.`…): in the pane,
under the field; in code, with `DF0082` at compile time.

In the query, a simple expression (`<>C100`, `1..5`) becomes the grid's operator and is shown in the column
header; a compound one travels whole as text (`ListOperator.Matches`, `ListFilter.Of(field, "A*|B*")`) and is translated to
SQL in `TableQuery` (`ILIKE` for wildcards, `NOT` with `IS NULL` for `<>`).

### List views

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

### List totals

Like the totals under a document's lines, a list or list part can show a totals bar
under the grid (2026-11-13). Each column with `Total()` gets its total; `ShowCount()` adds the row count (useful in a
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

### Personalize a page

With *Personalize* (2026-11-13), the user changes a page's layout without touching the code.
The *Personalize* button (sliders icon, on the right of the action bar) opens a side panel with what the
page declares:

- In a list, the columns: drag to reorder and a switch to show or hide. In the list itself you can also
  drag the header to move it and its edge to widen it; it is saved on drop.
- On a card, the groups and the fields of each group, and the parts (`Part<T>()`).
- In both, the FactBoxes, including the system ones (attachments and viewer).

A column takes the width the page gives it (`list.Column(c => c.Name).Width(240)`, in pixels) or, without one, a width
computed from its title and the kind of value. When the columns do not fit, the list scrolls horizontally; when there is
room, they stretch to fill it. A value longer than its column ends in an ellipsis.

Only what the page declares is shown (2026-11-13): table fields the code did not include are not added. What
the code marks `Hidden()` starts hidden and the user can show it; the key, `[Required]` fields and anything marked
`Locked()` are never hidden:

```csharp
list.Column(c => c.Notes).Hidden();     // hidden by default; "Personalize" shows it
list.Column(c => c.Balance).Locked();   // always visible
```

There are two levels: the **profile** level (the base for all its users) and the **user** level on top. In each list
(columns, groups, fields of a group, parts, FactBoxes) the user's one wins if there is one; if not, the profile's. Whoever
can modify `dotfoundry.page_personalization` (an administrator) chooses a profile in the "Personalize for" panel and saves
for it. "Restore default" clears that level.

What is saved uses stable keys (`FieldMetadata.Key` for each field, the code caption for each group, the page
name for each part or FactBox, `attachments` and `preview` for the system ones): a key the code removed is ignored
and an element the code adds later appears after the one that precedes it in the code, so updating an extension
never breaks a personalization. `[Page(Personalizable = false)]` turns it off on a page. `Hidden()` together with `Locked()`, or
`Hidden()` on the key or on a `[Required]` field, is `DF0321`.

### Favorites and recent pages

The star next to the title of a page that shows up in the search (with a usage category) marks it as a favorite; opening it
records it as recent. When `Ctrl+K` opens, with the search still empty, it shows only Home and the user's "Favorites"
and "Recent" groups (the last 10), with the pages the user can still open, plus a hint to type; the full list of pages
grouped by category appears once the user types.

### Extension usage categories

Besides the built-in categories, an extension can declare its own search groups. A category is a sealed class derived from
`UsageCategoryDefinition`; its caption is its `[Caption]` (translated in `Translations/*.es.json` like any other
caption) or, without it, the class name split into words. Pages and reports pass its type instead of a `UsageCategory`:

```csharp
[Caption("Fleet")]
public sealed class FleetCategory : UsageCategoryDefinition;

[Page<FleetCategory>, Caption("Vehicles")]
public class VehicleList : ListPage<Vehicle> { … }

[Report<FleetCategory>("vehicle-usage"), Caption("Vehicle usage")]
public class VehicleUsageReport : ReportDefinition { … }
```

- `Ctrl+K` shows the built-in groups first, in their usual order, and then the extension groups that have at least one
  page or report the user can open, by caption. Typing the category's caption finds all its pages.
- The identity of a category is its full type name: an extension that depends on another one can place its pages and
  reports in the other's groups by using its type. Two different classes are two different groups, even with the same caption.
- One class per file, in `UsageCategories/` (`UsageCategories/FleetCategory.UsageCategory.cs`).
- A type that does not derive from `UsageCategoryDefinition`, is abstract or is not in an installed extension is `DF0460`.
- *Page Information* shows the caption of the category, built-in or the extension's own.

### User fields (`[UserCode]`) and `%me`

To relate a record to a user: `[UserCode]` on a text field stores the code of a platform
user (`ICurrentUser.UserCode`, see [security](security.md#user-code)). The card edits it with a lookup that
searches users by code, name or email; on validation the code is stored in uppercase and one that does not exist is rejected
(`'X' is not a user.`). It also works on a calculated field (`FlowMethod.Lookup` of another table's user field), which
is rendered and filtered the same way.

In a filter, `%me` is the code of the person querying: in lists, views, widgets, actions (`ActionContext.User.UserCode`) and
deletion filters. Without a user (an M2M client, a job), `%me` matches nothing. Sample in Northwind.Helpdesk:

```csharp
[UserCode, MaxLength(50), Field("user_code"), Caption("User")]
public string? UserCode { get; set; }                                   // Agent: the user who works as the agent

[UserCode, MaxLength(50), Field("agent_user"), Caption("Agent User"), Computed]
public string? AgentUser { get; set; }                                  // Ticket: the assigned agent's user
// In Ticket.Computed:
c.Field(x => x.AgentUser).Lookup<Agent>(a => a.UserCode, (x, a) => a.Code == x.AgentCode);

list.View("My tickets", v => v.Where(t => t.Status, Ticket.OpenFilter).Where(t => t.AgentUser, "%me"));
```

`[UserCode]` on something that is not text or together with `[TableRelation]` or `[FlowFilterField]` is `DF0087`. There is no platform "User
Setup" table: each extension stores its per-user configuration in its own table with a `[UserCode]` field
as the key.

## Public pages

A card or a list can be opened without a session, like the portal of a SaaS app (item 2, 2026-10-15):

```csharp
[Page(Access = PageAccess.Public), Caption("Open a ticket")]
public class PublicTicketForm : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card) => card.Group("Your request", g =>
    {
        g.Field(t => t.Subject).FullWidth();
        g.Field(t => t.AccountNo).Help("Your customer number, as it appears on your invoices.");
        g.Field(t => t.Description).Control(FieldControl.Textarea).FullWidth();
    });
}

[Page(Access = PageAccess.Public), Caption("Our services")]
public class PublicServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Name);
        list.Column(s => s.Price).Format("N2");
        list.SourceTableView(v => v.Where(s => s.Online, "Yes"));
    }
}

[PermissionSet("NW-HELPDESK-PUBLIC", "Northwind Helpdesk: public ticket form")]
public sealed class PublicTicketPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Ticket>(TablePermission.Insert).Page<PublicTicketForm>();
}
```

- The address is `/{tenant}/{environment}/public/{caption}` (`/default/production/public/open-a-ticket`), with its own layout
  without the app header. A public page does not show up in Ctrl+K or on the home page unless it also has a usage category.
- A **card** is a sign-up form: the fields of its groups with their control (no calculated, system,
  auto-increment or read-only fields) and "Send", which inserts the row through `TableService` (validations, hooks, events and
  number series as usual) and shows its key as a reference. A **list** is read-only and paginated.
- `SourceTableView` is a fixed filter on the list, with the filter syntax, which the
  visitor neither sees nor can remove; it also works on a normal list.
- The visitor uses the **Anonymous** system role (see [security](security.md#public-pages-limits)): the page
  only opens if that role can run it and insert into (card) or read (list) its table, so the extension declares the
  permission set and the administrator assigns it. There are per-IP-address limits for page opens and submissions.
- Setup pages, diagram pages and API pages cannot be public, nor can pages with actions, parts,
  FactBoxes or attachments, nor a list with a card, inline editing or `DelayedInsert`: that is `DF0088`.

## Embedded pages

A card or a diagram opens inside another
application in an iframe (2026-11-13), without a session, with a signed, short-lived link. The page is declared embeddable and an API client
requests the link with `IEmbedLinks`, through injection, in a `[ServiceEnabled]` action:

```csharp
[Page(Access = PageAccess.Embedded), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }

[PageAction("Embed link", Permission = "Read"), ServiceEnabled]
public void EmbedLink(Account account, ActionContext<Account> context, IEmbedLinks links)
    => context.Hyperlink(links.Create<AccountCard>(account));            // POST …/DotFoundry.embedLink → {"value": "https://…"}

// A diagram, with filters by property (filter syntax):
links.Create<AccountHierarchy>(new Dictionary<string, string> { ["No"] = "NW-1000|NW-1010" }, TimeSpan.FromMinutes(5));
```

- `PageAccess.Embedded` is still a normal page inside the application; in addition it can be embedded. Only a card (one
  record) or a diagram, and never on a setup table (`DF0326`).
- The link is `https://…/{tenant}/{environment}/embed/{page}?t=…`. The token is encrypted and signed with Data Protection (the keys
  in `DOTFOUNDRY_KEYS_PATH`) and carries the environment, the company, the page, the record or the filters, the client that requested it and its
  roles. It lasts 10 minutes unless stated otherwise, one hour at most. On opening it is redeemed and removed from the address.
- Only an API client requests it (2026-11-13): the embedded page sees what that client's roles allow it to
  read and is **read-only** even if those roles grant more (no actions, no opening rows, no moving nodes).
- The embedded card renders its groups and its parts; it has no FactBoxes, attachments or viewer, because downloading
  files requires a session.
- Who can put it in an iframe is decided by `DotFoundry:Embedding:AllowedOrigins` ([deployment](deployment.md)).

Sample: the CRM account card and hierarchy, with the `embedLink` and `hierarchyLink` actions of the accounts API.

## Create an extension

The short way is the `dotnet dotfoundry new` wizard (tool `tools/DotFoundry.Cli`, package `DotFoundry.Tool`; 2026-11-25):
it asks for the extension's details, shows a summary and creates it with the `dotfoundry-extension` template, which ships inside
the tool (always the same version; there is no need to install `DotFoundry.Templates`). With the packages published on
nuget.org, `dotnet tool install -g DotFoundry.Tool` and `dotnet dotfoundry new` are enough. Without a terminal, the
[DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) template repository (*Use this template* on
GitHub and `./rename.sh Contoso.Sales`) gives the same result as the template with its default values. To test with packages
built locally (before publishing a version):

```bash
for p in Sdk Metadata Data ControlPlane Runtime Security Testing; do
  dotnet pack src/DotFoundry.$p -c Release -o ./nupkgs              # the SDK and the test kit (and what it brings)
done
dotnet pack tools/DotFoundry.Cli -c Release -o ./nupkgs           # the wizard (DotFoundry.Tool.0.4.0.nupkg)
dotnet tool install -g DotFoundry.Tool --add-source ./nupkgs      # or without -g, in a dotnet-tools.json in the repository
dotnet dotfoundry new                                             # asks for everything
```

| Question | Option | Default | Rule |
| --- | --- | --- | --- |
| Project name (namespace) | `[name]`, `-n`, `--name` | — (required) | Letters, digits and `_` separated by dots: `Contoso.Sales` (`DF0340`) |
| Display name | `--display-name` | The name | `Name` of `[Extension]` |
| Extension id (package id) | `--id` | The name in lowercase | Lowercase letters and digits separated by `.`, `-` or `_`, 63 characters at most (the schema is derived from it); `dotfoundry.*` belongs to the platform (`DF0341`) |
| Publisher | `--publisher` | The first part of the name (`Contoso`) | Package `Authors` |
| Version | `--version` | `1.0.0` | `major.minor.patch` with an optional fourth number, no suffixes (`DF0342`) |
| Description | `--description` | "A DotFoundry extension." | Package `Description` and first line of the README |
| Sample tables and pages | `--sample [true\|false]`, `--no-sample` | Yes | Without them, only `App.cs`: the extension starts empty |
| Test project | `--tests [true\|false]`, `--no-tests` | Yes | `<Name>.Tests` with the [test kit](extension-testing.md) |
| Folder | `-o`, `--output` | `./<Name>` | It cannot exist with content (`DF0343`) |
| Source of the DotFoundry packages | `--source` | Empty (nuget.org) | An existing folder or an http(s) address (`DF0345`): writes a `nuget.config` that adds it |
| Instance to publish to while developing | `--dev-url` | `https://localhost:7501` | An http(s) address (`DF0524`); the `local` target of `dotfoundry.json` |
| Sandbox to publish to | `--dev-environment` | `default/sandbox` | `organization/environment` (`DF0524`); see [Publishing to a sandbox](developer-publish.md) |
| — | `--dotfoundry-version` | The tool's version | Version of `DotFoundry.Sdk` and `DotFoundry.Testing` that are referenced |

What comes on the command line is not asked and, if it is wrong, is an error (`error DF0342: …`, exit code 1; 2 if
the option does not exist, `DF0347`). With `--yes` or redirected input it asks nothing: whatever is missing takes its default
value and the name is required (`DF0346`). An invalid answer is asked again. The texts come out in Spanish
when the UI culture is Spanish (`LANG=es_ES.UTF-8`) and in English otherwise.

```bash
dotnet dotfoundry new Contoso.Sales --publisher "Contoso Ltd" --version 1.0.0 --no-sample --source ./nupkgs --yes
cd Contoso.Sales
dotnet build                                                    # also leaves the .nupkg in bin/Debug
dotnet test --project Contoso.Sales.Tests                       # with DOTFOUNDRY_TEST_PG, the database ones too
dotnet pack -c Release                                          # contoso.sales.1.0.0.nupkg
```

The project builds with `<DebugType>embedded</DebugType>`: the symbols travel inside the assembly, so errors in an
environment show file and line and the extension can be debugged. A package without symbols is installed with a
warning (`DF0430`). To restore exactly what an environment runs, or to record what the extension does in an environment and replay it in
VS Code, see [Debugging extensions](debugging.md).

To create from the `dotnet new` template without the wizard (the same details are its parameters: `--id`, `--displayName`,
`--publisher`, `--extensionVersion`, `--description`, `--sample`, `--tests`, `--dotfoundryVersion`):

```bash
dotnet pack templates -c Release -o ./nupkgs                    # the template (DotFoundry.Templates.0.4.0.nupkg)
dotnet new install ./nupkgs/DotFoundry.Templates.0.4.0.nupkg
dotnet new dotfoundry-extension -n Acme.Sales                       # tables, lists, cards and their test project
cd Acme.Sales && dotnet new nugetconfig && dotnet nuget add source ../nupkgs -n local
```

While the packages are not in a feed, the `./nupkgs` folder acts as the source in the project's `nuget.config`. The
`<Name>.Tests` project uses the [test kit](extension-testing.md): it checks the model and the package without a database and, with the
sample, installs the extension in a test PostgreSQL to use its cards and lists.

**Checking without installing.** `dotnet dotfoundry check`, run in the extension's folder, builds the project and compiles
the extension's model as the platform will (the dependencies, the DLLs with `[Extension]` in the output folder) and lists
the `DF` errors with their type, without a database or host; it ends with exit code 1 if there is any. With no argument it
looks for the extension project in the current folder: the only `.csproj` there or, in a folder with several projects
(a solution), the only one in it or its subfolders that references `DotFoundry.Sdk` and not `DotFoundry.Testing`. It also
takes a folder, a `.csproj` or an already built `.dll` (`dotnet dotfoundry check Contoso.Sales`), `-c Release` to build
and check another configuration (default `Debug`) and `--no-build` to check the last build. `DF0348` means that it found
no project, the build failed, or the DLL is not an extension. It is useful in the extension's build process before
uploading the package.

**Publishing to a sandbox in one step.** The project also has a `dotfoundry.json` with the sandbox it is published to
and the VS Code tasks for it: `dotnet dotfoundry publish` checks, packs, uploads and installs it (signing in through the
browser the first time), and F5 does the same and attaches the debugger. See
[Publishing to a sandbox from the editor](developer-publish.md).

The wizard is tested in `CliTests`: the arguments, the rules, the questions with typed answers and the extension created
end to end with the repository's template (`--template`, an internal option for that).

### Project structure

An extension project keeps **one object per file**, in a **folder per object type**, and the type goes in the file name
before `.cs` (2026-12-04). The template, the wizard and the sample extensions follow it; the platform does not check it
(the compiler only sees classes), but a shared layout makes any extension easy to find one's way around:

```text
Contoso.Sales/
  App.cs                               [assembly: Extension(...)] and other assembly attributes
  SalesStartup.Startup.cs              IExtensionStartup
  Tables/Customer.Table.cs
  TableExtensions/CustomerLoyalty.TableExt.cs
  Pages/CustomerList.Page.cs
  Pages/CustomerCard.Page.cs
  PageExtensions/CustomerCardLoyalty.PageExt.cs
  Enums/CustomerKind.Enum.cs
  ...
  Translations/Contoso.Sales.es.json
  Icons/loyalty-card.svg
```

| Object | Base type or attribute | Folder | File suffix |
| --- | --- | --- | --- |
| Table | `TableEntity`, `SetupTable` (also virtual tables and the options of a report or dialog) | `Tables/` | `.Table.cs` |
| Table extension | `TableExtension<T>` | `TableExtensions/` | `.TableExt.cs` |
| Page | `ListPage<T>`, `CardPage<T>`, `ListPartPage<T>`, `FactBoxPage<T>`, `ApiPage<T>`, `SetupPage<T>`, `WizardPage<T>`, `WorksheetPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>`, `DiagramPage<T>` | `Pages/` | `.Page.cs` |
| Page extension | `PageExtension<T>`, or a class with `[ExtendsPage]` that adds actions | `PageExtensions/` | `.PageExt.cs` |
| Enum | C# `enum`, `ExtensibleEnum<T>` | `Enums/` | `.Enum.cs` |
| Enum extension | `[ExtendsEnum]` | `EnumExtensions/` | `.EnumExt.cs` |
| Role Center | `RoleCenter` | `RoleCenters/` | `.RoleCenter.cs` |
| Widget | `CueWidget<T>`, `ChartWidget<T>`, `ListWidget<T>`, `LinksWidget`, `ValueWidget<T>` | `Widgets/` | `.Widget.cs` |
| Report | `ReportDefinition`, `ReportDefinition<TOptions>` | `Reports/` | `.Report.cs` |
| Usage category | `UsageCategoryDefinition` | `UsageCategories/` | `.UsageCategory.cs` |
| Query | `QueryDefinition<TRow>` | `Queries/` | `.Query.cs` |
| Query row | `QueryRow` | `Queries/` | `.QueryRow.cs` |
| Permission set | `PermissionSetDefinition` | `PermissionSets/` | `.PermissionSet.cs` |
| Integration event | `IIntegrationEvent` (a `record`) | `Events/` | `.Event.cs` |
| Event subscriber | A class with `[EventSubscriber]` methods (table, page action or integration events) | `EventSubscribers/` | `.EventSubscriber.cs` |
| Job | `IJob` | `Jobs/` | `.Job.cs` |
| Install and upgrade | `ExtensionLifecycle`; an upgrade step class it calls | `Lifecycle/` | `.Lifecycle.cs`, `.Upgrade.cs` |
| Interface | `interface` (a service contract, the interface of an extensible enum) | `Interfaces/` | `.Interface.cs` |
| Service and other code | A service implementation, an implementation of an enum interface, a static helper | `Services/` | `.Service.cs` |
| Startup | `IExtensionStartup` | Project root | `.Startup.cs` |
| Translations | `{Assembly}.{language}.json` | `Translations/` | `.es.json`, … |
| Icon | An SVG file (see [Icons](#icons)) | `Icons/` | `.svg` |

The file is named after its class: `CustomerCard.Page.cs` holds `CustomerCard`. Rules that go with it:

- **Folders do not change the namespace**: every class stays in the project's root namespace (`Contoso.Sales`), so
  moving a file between folders never breaks another extension or a test that uses it.
- **One object per file.** A type that only exists as part of another object's signature (the record a service
  interface returns, for example) goes in that object's file; anything that other objects use gets its own file.
- **The name says what it is**: lists end in `List`, cards in `Card`, parts in `Part`, FactBoxes in `FactBox`, API pages
  in `Api`, permission sets in `Permissions`, jobs in `Job`. A page extension is named after the page it extends plus
  what it adds (`CustomerCardFleet`).
- `App.cs` stays at the root with `[assembly: Extension]` and any other assembly attribute.

## Icons

Every place that shows an icon (an action, a report button, a widget and its links, a diagram node, a wizard step)
takes the icon as a **constant**, never as free text (2026-12-16):

```csharp
[PageAction("Post", Icon = Icon.Send, Promoted = true)]
public void Post(Invoice invoice) { … }

protected override void Build(CueBuilder<Customer> cue) => cue.Count().Icon(Icon.Users);
```

- **Built-in icons**: `DotFoundry.Pages.Icon` has one constant per [Lucide](https://lucide.dev/icons/) icon the UI
  ships (about 1,700): `Icon.ShoppingCart` is `"shopping-cart"`, `Icon.Building2` is `"building-2"`. The editor
  completes them, and `IconTests` keeps the class equal to the icons of the Blazor Blueprint version in use.
- **Checked when building**: the SDK analyzer checks every value given to an icon (the parameters and properties marked
  `[IconName]`). A name that is neither a built-in icon nor an icon of the extension or of one it references is an
  error (`DF0480`); a valid icon written as text (`Icon = "check"`) is a warning (`DF0481`) with a fix that writes the
  constant. When the model is compiled the platform checks the same again (`DF0480`), which also covers names built at
  run time.
- In a class that has a member named `Icon` of its own, the name resolves to that member: write `Pages.Icon.Check` (or
  `DotFoundry.Pages.Icon.Check`) there.

### Icons of an extension

An extension adds its own icons as SVG files in its `Icons/` folder, named in lowercase words joined by hyphens
(`Icons/loyalty-card.svg`). The SDK embeds them in the assembly and generates the `ExtensionIcons` class in the project's
root namespace, with one constant per file whose value is `{extension id}:{file name}`:

```csharp
[PageAction("Loyalty", Icon = ExtensionIcons.LoyaltyCard)]   // "contoso.sales:loyalty-card"
```

The constants are public, so an extension that depends on this one can use them too (`Contoso.Sales.ExtensionIcons.LoyaltyCard`).

- **Drawing**: draw them like Lucide, on a 24×24 `viewBox` with `stroke="currentColor"` and `fill="none"` on the root, so
  they take the text color and follow the theme (light, dark, destructive actions). An icon without colors on its root
  gets `fill="currentColor"`.
- **Sanitized when the model is compiled** (when a package is validated and installed, and at startup): only the
  drawing elements `g`, `path`, `circle`, `ellipse`, `line`, `polyline`, `polygon` and `rect` are kept, with their
  geometry and presentation attributes (`d`, `points`, `fill`, `stroke`, `stroke-width`, `transform`, `opacity`…); scripts,
  event handlers, styles, links, `use`, images, `foreignObject` and any value that is not a number, a color or path data
  are dropped. A file that is not XML, has a DTD, is not an `<svg>`, is larger than 64 KB, has an invalid name or has
  nothing left to draw is `DF0482`, and the package does not install.
- **Where they can go**: everywhere an icon goes except a wizard step, whose step indicator only draws built-in icons
  (`DF0480`).
- The instance icon of the Admin center (branding) is always a built-in icon.

## Field properties

`[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]` and `[Secret]` (text encrypted in the database,
left out of the API, Excel and the change log; see [Secret fields](data.md#secret-fields)) are set on the table's
property (or a table extension's). The platform enforces the rule when validating the field and when saving through
any path, including the extension's code, so there is no need to repeat it in `OnValidate`. Table of
attributes, messages and paths in [data.md, "Field properties"](data.md#field-properties); sample in
`Acme.Customers/Tables/Customer.Table.cs` (`No`, `CreditLimit`, `DiscountPct`, `MonthlyOrders`).

## Extensible enums

A field with a set of values that other extensions can extend is declared with `ExtensibleEnum<T>`
(2026-11-13 and 2026-11-20). It is a sealed class with one
`public static readonly` field per value; the value's name is the field's and the number it is given is its **ordinal**, which is what
is stored in the database:

```csharp
[Implements<ICustomerStatusPolicy>(Default = typeof(InvoicingAllowed), UnknownValue = typeof(InvoicingBlocked))]
public sealed class CustomerStatus : ExtensibleEnum<CustomerStatus>
{
    [Caption("Active"), Style(FieldStyle.Favorable)] public static readonly CustomerStatus Active = Value(0);
    [Caption("On hold"), Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);
    [Caption("Closed"), Style(FieldStyle.Unfavorable), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus Closed = Value(2);
}

[Field("status"), Caption("Status")]
public CustomerStatus Status { get; set; } = CustomerStatus.Active;   // required; CustomerStatus? if it can be missing
```

Another extension adds values to it with a static `[ExtendsEnum]` class. Its values show up in the
card, the list, the filters, the kanban and the API of every environment where both are installed:

```csharp
[ExtendsEnum<CustomerStatus>]
public static class FleetCustomerStatus
{
    [Caption("Fleet review"), Style(FieldStyle.Ambiguous), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus FleetReview = CustomerStatus.Value(50000);
}
```

- **When to use each** (2026-11-20): a closed set that nobody else should extend, or a `[Flags]`, is still
  a C# `enum`; what another extension may want to extend is an `ExtensibleEnum`. Every `ExtensibleEnum` can be
  extended.
- **Values**: each value is a single instance, so `==` compares values (also in LINQ: `c.Status == CustomerStatus.Closed`
  is translated to SQL by the ordinal). `[Caption]`, `[Style]` and `[Obsoleted]` go on the field as in an `enum`; an
  obsolete value is still read and shown, but is not offered when choosing.
- **Ordinals**: chosen by whoever declares the value. The only check is that they are not repeated (2026-11-20: no ranges
  per extension): two values with the same ordinal or the same name in an environment prevent installing the second extension
  (`DF0171`, `DF0172`). Each extension should use high numbers of its own (50000, 50001…) to avoid clashing with others.
- **Unknown values**: if the extension that added a value is uninstalled, its rows keep the ordinal. They are read as
  an unknown value (`IsUnknown`, name and caption = the number), can be filtered by the number and are saved again
  unchanged; the card shows it as one more option that cannot be chosen again.
- **The environment's values in code**: `IEnumValues` (through the constructor or as a parameter of an action, a subscriber or a
  job) provides `All<T>()`, `TryParse<T>(text, out value)` by name, caption or ordinal and `FromOrdinal<T>(n)`. What you should not
  do is a `switch` over the values: it does not know the ones other extensions add.
- **Behavior per value**: `[Implements<IInterface>(Default = …, UnknownValue = …)]` on the class and
  `[Implementation<Class>]` on each value that does not use the `Default`. `IEnumImplementations.Get<IInterface>(value)`
  creates the value's implementation, resolving its constructor with the extension's and the platform's services; an
  unknown value uses `UnknownValue` and, without it, gives an error that explains it. A value with neither an implementation nor a `Default` is
  `DF0174`. Sample: `SalesInvoiceEvents` in Acme asks the customer status policy whether the customer can be invoiced,
  and Fabrikam blocks the invoices of customers in "Fleet review" with its own.
- **Filters and addresses**: a value is written by its name (`?Status=FleetReview`), its caption or its ordinal, with the
  usual filter syntax (`Active|FleetReview`, `<>Closed`).
- **API**: the field is an OData `EnumType` with the environment's values, by name; an unknown ordinal travels as its
  number and cannot be written.
- **Errors**: the class is not sealed, does not derive from `ExtensibleEnum` of itself, or a value is not `public static readonly`
  (`DF0170`); `[ExtendsEnum]` on a class that is not static, on a C# `enum` or on an enum that is not
  installed (`DF0173`); a page that names a value no installed extension declares (`DF0175`). The analyzer
  warns about `DF0170` and `DF0173` while typing.

Details on how it is stored in [data.md, "Enums"](data.md#enums); walkthrough `tests/e2e/enums.mjs`.

## Data access: hooks and queries

An extension's code reads and writes with `IDataContext` (actions, subscribers, jobs, installation and table hooks),
always inside the action's transaction (2026-10-15, items 10 and 16 of the SaaS plan):

- **LINQ queries** with `Query<T>()`. They see pending changes: before a query runs, whatever was added, changed or
  deleted and not yet written is saved inside the same transaction, so there is no need for `SaveChangesAsync` between a change and the query that counts it. `SaveChangesAsync`
  is now only useful to learn an auto-increment id before continuing.
- **Read by key**: `await data.GetAsync<Plan>("BUSINESS")` (the values in the order of the
  `[Key]` fields, without the company; an enum can be passed as text) returns the tracked row with its table extensions, or
  throws the usual error: "The Plan does not exist. Identification fields and values: Code='BUSINESS'".
  `FindAsync<T>(…)` does the same and returns null. Both look first at what the unit of work already tracks, including what was
  added and not yet written.
- **Table hooks with data**: `OnInsertAsync`, `OnModifyAsync`, `OnDeleteAsync` and `OnValidateAsync(field, …)` receive the
  `IDataContext` of the same transaction. By default they call the hook without
  data (`OnInsert`…), so a table overrides one or the other. This way a rule that looks at another table lives in its table and not in
  a subscriber (subscribers remain for what needs an injected service or for reacting from another extension):

```csharp
public override async Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
{
    if (fieldName == nameof(ServiceCode) && await data.FindAsync<Service>(ServiceCode) is { } service)
    {
        EndTime = StartTime.AddMinutes(service.DurationMinutes);
        Price = service.Price * Attendees;
    }
}
```

- **Check a field** with `TestField`, from a hook or on any row (`invoice.TestField(invoice.Status, …)`). It has two forms:
  - `TestField(Name)` fails if the field holds its type's default value: null, an empty or blank text, `0`, `false`, the
    default date or time, `Guid.Empty` or an enum value with ordinal 0. Message: "Name must have a value."
  - `TestField(Status, DocumentStatus.Open)` fails if the field holds any other value (text is compared exactly, and a
    null text equals `""`). Message: "Status must be equal to 'Open'. Current value is 'Released'."

  Both throw `FieldValidationException` for that field, so the card shows the error next to it. The field name is taken
  from the expression and the message shows its caption in the user's language. Do not pass the name yourself:
  `TestField(Code, nameof(Code))` is analyzer error `DF0135`, because on a text field the second argument is the value it
  must have.

```csharp
public override void OnInsert()
{
    TestField(CustomerNo);
    TestField(Status, DocumentStatus.Open);
}
```

- **Previous value** (2026-10-19): `await data.OriginalAsync(this)` in `OnModifyAsync`/`OnDeleteAsync`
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
same batch (`GetAsync`/`FindAsync` do find them, because they look at tracked rows first). `OnValidateAsync` runs from the
card or the list in a short transaction: whatever it changes in other tables is committed with it, and the validated row is saved
afterwards as usual. `EntityTools.Validate` (without data) fails with a clear error if the hook tries to query.


### Locks and committing midway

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
  subscribers; the analyzer warns with `DF0192`), a field validation and the shared transaction of a deep
  insert or an atomic `$batch` group of the API.
- If an action fails after a `CommitAsync`, what was committed stays and only the rest is rolled back; the page is reloaded
  so it does not show stale data. A process that commits in batches must be resumable: a job that fails and is retried
  redoes what it already committed.

## Setup and number series

2026-10-15 (items 14 and 8 of the SaaS plan): setup tables and number series.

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

## Files: attachments and `[Media]` fields

2026-10-15 (item 9 of the SaaS plan). An environment's files go to its storage (by default its own database; a folder, an
S3-compatible service or a store an extension adds if platform staff choose so: [File storage](file-storage.md)), never into the row, and travel
with it when it is copied to a sandbox. To add a store of your own (a cloud drive, an FTP server), derive from
`FileStoreHandler<TSettings>`: see [Writing a store](file-storage.md#writing-a-store).

- **Record attachments**: `card.Attachments()` or `list.Attachments()` adds the
  *Attachments* FactBox with the record's files (in the list, those of the selected row): upload several, download and
  delete. Reading them requires being able to read the table; attaching and deleting, modifying it. Deleting the record deletes its attachments in the
  same transaction.
- **File field**: a `Guid?` with `[Media]` stores the id of a file in storage.
  The card edits it with `FieldControl.File` (the default) or `Image`, which upload the file and set its id; the list and the
  FactBoxes show the thumbnail or the download link. A file no row references anymore is deleted by the
  daily cleanup (after 24 h). `[Media]` on another type, or together with `[Key]`, `[Computed]`, `[FlowFilterField]` or
  `[TableRelation]`, is `DF0085`.

```csharp
[Table("agent")]
public class Agent : TableEntity
{
    [Key, MaxLength(20), Field("code")] public string Code { get; set; } = "";
    [Media, Field("photo"), Caption("Photo")] public Guid? Photo { get; set; }
}

// On the card: g.Field(a => a.Photo).Control(FieldControl.Image);   and   card.Attachments();
```

### PDF and image preview

Since 2026-11-13 a PDF or an image can be viewed without downloading it, with a single viewer
(`Shared/FilePreview`): the PDF in the browser's own viewer, inside an `iframe` (the approved exception to "only
Blueprint"), and the image with `BbImage`; for everything else it offers a download. It goes in three places:

```csharp
card.Group("Document", g => g.Field(d => d.DocumentFile).Control(FieldControl.Preview)); // on the card: the viewer and, below it, remove or upload another
list.Preview(d => d.DocumentFile);                                                        // "Preview" FactBox that follows the row
list.Preview();                                                                           // without a field: the row's first attachment
```

- `FieldControl.Preview` and `Preview(field)` are only valid on a `[Media]` field (`DF0322`). In a list cell the
  `Preview` control is the download link, like `File`. With `ReadOnly()` the card only shows the viewer, with its name and the
  buttons to open in another tab and to download.
- In the *Attachments* FactBox, clicking a file name opens the viewer in a wide `BbSheet`, with *Previous* and *Next*
  to go through the attachments.
- The viewer requests `/files/{id}?inline=1`, with the same permissions as the download. Only PDFs and raster images
  (PNG, JPEG, GIF, WebP, BMP, AVIF; `FilePreviews.CanPreview`) are served with `Content-Disposition: inline`; SVG, HTML and the
  rest are always downloaded, so that the content of an uploaded file never runs on our domain. See
  [security](security.md#file-preview).

From code (an action, a subscriber, a job), `IFileStorage` through injection (`DotFoundry.Files`): `AttachAsync(record,
name, type, content)`, `AttachmentsAsync(record)`, `SaveAsync(name, type, content, typeof(Table), "Field")` for
a `[Media]` field, `OpenReadAsync(id)`, `DeleteAsync(id)` and `DownloadUrl(id)` (`/files/{id}`). Within that run, the
file's row is part of its transaction: if the action fails, the file is not registered (and the cleanup deletes its
content). An `OnAfterInsert` or `OnAfterModify` subscriber runs in the transaction of whoever saves (the card, the list or
an API request): it can save a file and point to it in the row, and if it fails neither the row nor the file remains.

```csharp
[PageAction("Attach summary", Icon = Icon.Paperclip, Permission = "Modify")]
public async Task AttachSummary(Ticket ticket, IFileStorage files)
{
    var text = $"Ticket {ticket.No}: {ticket.Subject}";
    await files.AttachAsync(ticket, $"{ticket.No}-summary.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)));
}
```

## Change log

2026-11-20 (item 3.6 of the review). A change log that is **always on**: every
PostgreSQL table of every extension records what changes, with no configuration (2026-11-13). Every committed
change leaves entries in the environment's `dotfoundry.change_log_entry` system table:

| Change | Entries |
|---|---|
| Insert | One per row, without values (the row itself has them). |
| Modify | One per field that changed, with the old and the new value. |
| Delete | One per row, with a snapshot of all its fields in `snapshot` (`jsonb`). |

Each entry records when, who (`user_id`, `user_code`), the origin (`User`, `API client` or `System`, from the session's
claims), the company (empty for a shared table), the table (`schema.table`), the row's `SystemId`, its key as
text (`No=C0001`) and a `transaction_id` shared by a whole save. Values are stored as invariant text: ISO
8601 dates in UTC, decimal point, the member name of an enum. A field that some page renders with
`FieldControl.Password` is recorded as `***`: the fact that it changed is kept, never the value. A table extension field is a
change of the extended row, with the extension's schema in front (`fabrikam_vehicles.rating`).

**It does not affect saving.** The interceptor compares the original and current values in memory (no queries), keeps
the entries in the context and only hands them over when the transaction commits; a rolled-back transaction or a failed
save leaves nothing. An in-process memory queue writes them every second with binary `COPY`, on another connection and in
another transaction: if the database does not respond, it retries, and whatever cannot be written (queue full after waiting one
second, or five failed attempts) goes in full to the application log instead of being silently lost. That is why an entry
appears about a second after the save. On a normal host shutdown what is pending is written; if the
process dies abruptly (out of memory, `kill -9`, the server shuts down), whatever was still in the queue is lost, at most
the last second of already committed changes. The log is a history to consult, not an accounting guarantee.

**Excluding something.** `[NoChangeLog]` on the table or on a field. It is for what changes all the time or is of no interest:
telemetry, queues, a number series' "last number used". The system tables of that kind (`api_change`, `stored_file`,
the Report Inbox, packages, personalization, diagram layout…) already have it. System columns
(`system_*`) are never logged. On a virtual table, a calculated field or a FlowFilter it does nothing and is `DF0281`.

```csharp
[Table("sensor_reading"), NoChangeLog]          // the whole table excluded
public class SensorReading : TableEntity { … }

[NoChangeLog, Field("last_seen")]               // only this field excluded
public DateTimeOffset LastSeen { get; set; }
```

**Viewing it.** The *Change Log Entries* page (Ctrl+K, administration) lists the whole environment, newest first, with
"Open record" and "Deleted record" (the values it had when it was deleted). `card.ChangeLog()` or `list.ChangeLog()` adds to
a page the *Change Log* FactBox with the row's latest changes and a link to the list filtered by it; only on
lists and cards whose table is logged (otherwise `DF0280`). From code, `IChangeLog` is received through injection:

```csharp
public async Task Audit(Customer customer, ActionContext<Customer> context, IChangeLog changeLog)
{
    var history = await changeLog.HistoryAsync(customer, take: 20);   // most recent first
    context.Show("History", string.Join("\n", history.Select(h => $"{h.ChangedAt:g} {h.FieldCaption}: {h.OldValue} → {h.NewValue}")));
}
```

`FlushAsync` writes what is pending right away (for a test or a report that needs it immediately).

**Retention and permissions.** *Change Log Setup* stores how many days entries are kept (365 by default; 0, for
ever); a daily job deletes the oldest ones in batches and the "Delete old entries" action does it right away. Entries
cannot be inserted, changed or deleted from the application. `CHANGELOG-VIEW` grants the list and the FactBox; `CHANGELOG-ADMIN`,
also the setup.

**Limits.** What does not go through EF Core is not logged: `ExecuteUpdate`/`ExecuteDelete` and direct SQL (the same as the
`OnModify`/`OnDelete` hooks). Neither are virtual tables (security changes will have their own log) nor reads
(the access log is a separate development). The entry's key is a v7 `Guid` (`entry_id`) and not a sequential number: that way no
shared sequence is needed and ordering by key is capture order.

## API pages (OData v4)

2026-10-15 (item 4 of the SaaS plan). An
`ApiPage<T>` class with `[ApiPage]` publishes a table over OData v4 for integrations (BI, Power Automate, another ERP). Only
what `Build` declares is exposed, with the name it is given; a whole table is never exposed by default. This section is
about publishing one; to call it from an integration (token, reading, writing, actions, `$batch`, webhooks, errors), see
[Calling API pages](api.md).

```csharp
[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "account", EntitySetName = "accounts")]
public class AccountApi : ApiPage<Account>
{
    protected override void Build(ApiBuilder<Account> api)
    {
        api.Field(a => a.No).Name("number");       // by default, the property name in camelCase
        api.Field(a => a.Name).Name("displayName");
        api.Field(a => a.Type);                    // enum: travels as the member name
        api.Field(a => a.OpenPipeline);            // calculated: read-only
        api.Field<AccountSupport, SupportTier>(s => s.SupportTier);   // field of a table extension
        api.Part<ContactApi>("contacts").Link<Contact>(c => c.AccountNo, a => a.No);
    }

    [PageAction("Mark as won", Permission = "Modify"), ServiceEnabled]
    public Task MarkWon(Account account, ActionContext<Account> context) => ...;
}
```

- **Address**: `/{tenant}/{environment}/api/{publisher}/{group}/{version}/companies({id})/{entitySetName}`. `tenant` is the
  code of the environment's customer and `environment` its name (`/default/production/api/northwind/crm/v1.0/...` in development);
  `companies` lists the environment's companies with their `id`. `Version` defaults to `v1.0` (or `vX.Y`, `beta`).
- **Key**: always `id`, the row's `SystemId`: `accounts(01a1...)`. It comes first and is read-only.
- **Reading**: `$filter` (comparisons, `and`/`or`/`not`, `null`, `contains`, `startswith`, `endswith`, `in`; text is
  case-insensitive, like the list), `$orderby`, `$select`, `$expand` of the parts (with no nested options), `$top`,
  `$skip` and `$count=true`. Each response returns at most `PageSize` rows (100 by default) and `@odata.nextLink` to
  continue. Without `$orderby` or `$skip`, the read goes in `id` order and the link continues with `$skiptoken=<last id>`
  (2026-12-03): reading page 500 costs the same as the first one and no rows are skipped or repeated if others are inserted
  in the meantime. With `$orderby` or `$skip`, the link uses `$skip`. Each client has a limit of requests per minute
  (`DotFoundry:Api:RequestsPerMinute`, 600): beyond it, 429 with `Retry-After` (`DF0387`). `$metadata` gives the CSDL (namespace `DotFoundry`) and the route root, the service document.
- **Writing**: `POST` on the set (or on a row's navigation, `accounts({id})/contacts`, which fills in the links),
  `PATCH` and `DELETE` on `set({id})` with `If-Match` (the `@odata.etag` returned by the read, or `*`): without it, 428;
  if the row changed, 412. Each property is validated as on the card (`OnValidate`, the `OnAfterValidate` subscribers), in
  the page's order and in the same transaction as the save, so what a validation writes to other tables is kept only if
  the row is saved; then the hooks and the number series run just as when saving from the UI. A `DELETE` deletes the row
  only if it still has the version of `If-Match` when it is deleted. An unknown or read-only
  property is a 400 error with the property in `target`. `InsertAllowed`, `ModifyAllowed` and
  `DeleteAllowed = false` respond 405. A `PATCH` that changes a key field [renames](#renaming-records) the
  row after saving the rest, in the same transaction; on a table that cannot be renamed it is a 400 error.
- **Deep insert** (2026-10-19): the `POST` of a row can carry the rows of its parts as arrays named after the
  part (`{"displayName": "...", "contacts": [{...}, {...}]}`). Everything goes in one transaction: the row first (with its number series
  or auto-increment already set), then each part with the links filled in, including parts of parts; if one fails, nothing
  is left. The validation of each property sees what has already been written to it. The part needs `InsertAllowed`. The
  response (201) returns the row with the inserted parts. `TableService.InTransactionAsync` is what supports it.
- **Actions**: a `[PageAction]` method with `[ServiceEnabled]` that acts on a row is published as a bound action:
  `POST .../opportunities({id})/DotFoundry.markWon` (204). It runs as on the page: permission, `Enabled`, transaction.
  Its options ([Actions that ask for data](#actions-that-ask-for-data)) are its parameters, in camelCase and optional:
  `POST .../DotFoundry.markLost` with `{"closedOn": "2026-10-01"}`; each one is validated as in the dialog, inside the
  action's transaction, and those that do not arrive keep their default value. A parameter the action does not have is a 400. An action that calls
  `context.Hyperlink(url)` responds 200 with `{"value": "url"}` instead of 204 (that is how it returns the link of an
  [embedded page](#embedded-pages)).
- **Permissions**: the token belongs to an M2M client (`client_credentials`, [security](security.md)); its roles decide. It
  needs to be able to run the API page (`Execute` in the permission set) and the table permissions for each operation;
  otherwise, 403 with `{"error":{"code":"Forbidden",...}}`.
- Compiler errors: `DF0086` (names, version, sets repeated in a route, invalid parts and actions).
- **`lastModifiedDateTime`** (2026-11-13): every entity carries it, read-only and last, with the row's
  `SystemModifiedAt`; it lets you read only what changed (`$filter=lastModifiedDateTime gt ...`). If the
  page already publishes `SystemModifiedAt` (under that name or another), it is not repeated. No other field can be named that
  (`DF0086`).
- Sample: `tests/Fixtures/Northwind.Crm/Pages/` (`AccountApi.Page.cs`, `ContactApi.Page.cs`, `OpportunityApi.Page.cs`) (`accounts`, `contacts`, `opportunities` with `markWon` and `markLost`); walkthrough
  `tests/e2e/api.mjs`.

```bash
TOKEN=$(curl -s https://host/connect/token -d grant_type=client_credentials -d client_id=... -d client_secret=... -d scope=dotfoundry | jq -r .access_token)
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies"
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies(<id>)/accounts?\$filter=type eq 'Customer'&\$expand=contacts"
```

### Busy database and repeated requests

- **Transient failures** (`DF0530`): when the request meets a row another session holds locked for longer than the lock
  timeout (`DotFoundry:Data:LockTimeout`, 10 s), a deadlock or a serialization failure, nothing is saved and the answer is
  503 `ServiceUnavailable` with `Retry-After: 2`. The same request can be sent again as is. Inside a `$batch`, the
  operation's response carries `retry-after`.
- **`Idempotency-Key`**: a `POST` (insert, action or a whole `$batch`) with an `Idempotency-Key` header (1 to 255
  printable ASCII characters, unique per client) runs once. If the client did not get the answer (a timeout, a dropped
  connection), it sends the same request with the same key and gets the stored response with
  `Idempotent-Replayed: true`, without inserting or running anything again. The key is claimed before the request runs:
  - while the first request runs, or if it stopped before its outcome was known, another with the same key gets 409;
  - the same key with another method, address or body gets 422 (`DF0532`);
  - a key that is empty, too long or not printable ASCII gets 400 (`DF0534`);
  - a request that fails (any status from 400) releases its key, because nothing was saved, so it can be retried with it;
  - a response larger than 1 MB is not kept: a repeat gets 409 (`DF0533`) and the result is read with `GET`.

  Keys and responses are kept for `DotFoundry:Api:IdempotencyHours` (24) in `dotfoundry.api_idempotency_key`
  ([data](data.md)). The operations inside a `$batch` do not use their own keys: the batch's key covers them.

### Batches: `$batch`

2026-11-13 (item 6.1 of the base system review). `POST .../api/{publisher}/{group}/{version}/$batch` with the
OData 4.01 JSON format (`Content-Type: application/json`; `multipart/mixed` is not supported and responds 415). Each
operation is a request to the same API with `id`, `method` (`GET`, `POST`, `PATCH`, `DELETE`), `url` (relative to the
route, starting with `/` or absolute, but always of this environment), `headers` and `body`:

```json
{
  "requests": [
    { "id": "1", "atomicityGroup": "g1", "method": "POST", "url": "companies(<id>)/accounts",
      "headers": { "Content-Type": "application/json" }, "body": { "displayName": "Contoso" } },
    { "id": "2", "atomicityGroup": "g1", "method": "POST", "url": "$1/contacts",
      "body": { "name": "Ana" } },
    { "id": "3", "dependsOn": ["g1"], "method": "GET", "url": "companies(<id>)/accounts?$top=5" }
  ]
}
```

- **Response**: always 200 with `{"responses": [{"id", "status", "headers", "body"}]}`, one per operation and in the same
  order; each one carries the status and body the standalone request would have returned (including OData errors).
- **Atomic groups**: operations with the same `atomicityGroup` (consecutive) run in one transaction
  (`TableService.InTransactionAsync`): if one fails, nothing of the group is left and all its responses are that error. With the
  `Isolation: snapshot` header the whole batch is one group.
- **References**: `$<id>` at the start of a `url` is the row created by that operation (its `Location`), also within the
  group. `dependsOn` lists earlier operations or groups; if any of them failed, the operation does not run and responds 424.
- **Errors outside a group**: they do not stop the batch, except with `Prefer: odata.continue-on-error=false`, which stops
  processing at the first one.
- **Limits**: 100 operations per batch (400 `BatchTooLarge`); unique `id`, not matching a group; a `$batch` inside
  another, an address of another environment or outside the API is a 400 for that operation. Permissions and company are those
  of each operation, just as when standalone.

### Change subscriptions (webhooks)

2026-11-13 (item 6.1). An API client asks to be notified when a
set of a company changes and the platform sends it a `POST` with what changed. The address is fixed per environment:
`/{tenant}/{environment}/api/v1.0/subscriptions`.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "https://host/default/production/api/v1.0/subscriptions" \
  -d '{"notificationUrl": "https://erp.example.com/hooks/dotfoundry",
       "resource": "/api/northwind/crm/v1.0/companies(<id>)/accounts",
       "clientState": "a-client-secret"}'
```

- **Creation** (`POST`): `notificationUrl`, `resource` and, optionally, `clientState` (returned in every notification). `resource` is `{publisher}/{group}/{version}/companies({id})/
  {set}`, with or without `/api/` or the full address in front; only top-level sets. Before saving, the
  platform performs the *handshake*: `POST notificationUrl?validationToken=...` with no body, and the receiver must respond
  200 with the token as is in the body within 5 seconds; otherwise, 400 with `target` `notificationUrl`. It responds 201 with the
  subscription (`subscriptionId`, `expirationDateTime`, `@odata.etag`...) and, **only that once**, `signingSecret`.
- **Signature** (2026-12-03, audit S-08): each notification carries `X-DotFoundry-Timestamp` (Unix seconds) and
  `X-DotFoundry-Signature: v1=<hex>`, the HMAC-SHA256 of `{timestamp}.{body}` with the `signingSecret`. The receiver
  recomputes it over the body exactly as received, compares it in constant time and discards notifications older than five minutes.
  The secret is stored encrypted and is never shown again: if it is lost, delete the subscription and create another.
- **Expiration and renewal**: it lasts 3 days. `PATCH subscriptions('id')` with `If-Match` renews it (repeats the *handshake*;
  it can change `notificationUrl` and `clientState`) and reactivates a disabled one. An expired one is deleted automatically.
- **Reading and deletion**: `GET subscriptions` lists the client's own (others' are not visible), `GET subscriptions('id')` one, and
  `DELETE subscriptions('id')` with `If-Match` removes it.
- **Notification**: every 30 seconds, `POST notificationUrl` with
  `{"value": [{"subscriptionId", "clientState", "expirationDateTime", "resource", "changeType", "lastModifiedDateTime"}]}`,
  one element per changed row (`resource` = `.../accounts(<id>)`, `changeType` = `created`, `updated` or `deleted`). Several
  changes to one row are merged into one (created and deleted within the window: nothing). With more than 1000, a single
  `collection` element arrives with the set as `resource` and the receiver re-reads with `lastModifiedDateTime gt ...`. The receiver responds
  2xx within 10 seconds; otherwise it is retried with increasing delay (30 s, 1 min, 2 min... up to 1 h) and, after 36 hours of failures,
  the subscription is disabled (visible on the *API subscriptions* page; a `PATCH` reactivates it).
- **What counts as a change**: everything saved to the table, from the UI, the API, a job or extension code, in the
  same transaction (a rolled-back change is not notified). A change in a table extension is a change of the base row.
  Notifications for a per-company table are only those of the subscription's company.
- **Who**: only M2M clients (a user with a cookie gets 403). It needs to be able to run the API page and read its table.
  At most 200 subscriptions per client and environment.
- **Receiver address**: `https://` (in development also `http://`), with no user or password. By default
  private, *loopback* and link-local addresses are rejected (also if the name resolves to one at call time), and
  redirects are not followed: a client cannot use the platform to reach the internal network. For an ERP on the same
  network, `DotFoundry__Api__Webhooks__AllowPrivateNetworks=true` ([deployment](deployment.md#environment-variables)).
- **Not notifying for a set**: `[ApiPage(..., WebhooksAllowed = false)]`; requesting a subscription to it gives 400.
- **Administration**: the *API subscriptions* page (Ctrl+K, Administration category) lists the environment's subscriptions with their
  status, attempts and last error, with the *Failing* and *Disabled* views; from there they can only be deleted, the
  client creates them.


## Dynamic pages: Visible, Editable and per-row variables

Fields visible or editable depending on the row, and page variables calculated when each record is read
(2026-10-15, items 13 and 15). Everything is evaluated on the server over the loaded row; there is no JavaScript.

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
  has `OnModify`/`OnValidate`. A card the user cannot save (no Modify permission on the table, or a source without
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
- **Page state and method conditions** (2026-12-03): `[PageState]` on a page property keeps it across
  instances while the page is open, and `.Visible(nameof(M))` / `.Editable(nameof(M))` use a `bool M()` or
  `bool M(T)` of the page. See [Dialogs and page triggers](dialogs-triggers.md#page-state-and-method-conditions).

### Page triggers and questions to the user

A page can implement `IOnOpenPage` (filters on open, or refusing to open), `IOnNewRecord<T>` (values of a new row),
`IOnQueryClosePage<T>` (staying when leaving) and put a "..." button next to a field with `.AssistEdit(nameof(M))`. The code
asks midway with `context.ConfirmAsync(...)` / `StrMenuAsync(...)` (or the static class `Dialog`), before writing
to the database. Sample in Northwind CRM (*My Opportunities* and the opportunity card); full guide in
[Dialogs and page triggers](dialogs-triggers.md).

## Actions on pages

A page declares its actions as methods with `[PageAction]`. The action bar (`ActionBar`) renders them next to the CRUD operations: promoted ones
(`Promoted = true`) as their own button and the rest in a dropdown menu per area (`Area`: `Process` → "Actions",
`Navigation` → "Navigate", `Reports`, `Related`), with a submenu per `Group`. All
buttons in the bar are flat and go in a single row; the sections (`ActionGroup`: Filters, New, selection and Delete,
promoted, menus, Back) are separated by a line, and a section that ends up empty (no permission to insert or
delete, no actions allowed for the user, nothing selected) is not rendered and leaves no separator. On the right
there are only icons: edit list, the *Excel* menu, personalize, reload and FactBoxes.

```csharp
[Page(UsageCategory.Lists), Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list) { /* columns */ }

    [PageAction("Block", Icon = Icon.Ban, Promoted = true, Confirm = "Block {count} customer(s)?", Destructive = true)]
    public void Block(IQueryable<Customer> selected)            // the list selection
    {
        foreach (var customer in selected) customer.Blocked = true;   // saved when it finishes
    }

    [PageAction("Customer statistics", Icon = Icon.ChartBar, Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)      // page action
        => context.Message($"{context.Data.Query<Customer>().Count()} customers.");

    [PageAction("Customers (scroll)", Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();
}
```

A real report (dataset, request page, PDF and Excel) is a `[Report]` and is placed in the area with `[PageReport]`; see
[Reports](reports.md).

- **Signature.** A public instance method that returns `void`, `Task` or `ValueTask`. Its parameters, in any order:
  `ActionContext<TEntity>`, the entity (`TEntity`), `IQueryable<TEntity>` (the selected rows), `IDataContext`,
  `ICurrentUser` and `CancellationToken`. Anything else is a metadata error `DF0011` and the package is not installed.
- **Scope.** It is inferred from the parameters or set with `Scope`: with the entity, `Record` (enabled with the row of the
  card or with exactly one row selected in the list); with `IQueryable`, `Selection` (one or more rows; if the
  user chose "select all matching", the query covers all rows that match the filters,
  even if they are not loaded); without rows, `Page` (always enabled). On a card with a new unsaved row, the
  row and selection actions are disabled.
- **Transaction.** Each run opens its own `UnitOfWorkScope`: the row and the selection arrive tracked, the changes
  made to them (and whatever is added or deleted with `context.Data`) are saved and committed when the method ends; if it throws,
  everything is rolled back and the message of a `PlatformException` is shown on the page. The card saves its pending
  changes before running an action, and is read again afterwards; the list is reloaded.
- **Confirmation and notices.** `Confirm` asks for confirmation before running (`{count}` is the number of rows) and
  `Destructive` renders it in red. `context.Message("...")` shows a notification at the end; `context.Open<TPage>()`
  (or `Open<TPage>(row)`) navigates to another page (its address); back returns.
- **Permissions.** `Permission = "..."` names the permission the action requires. The runtime asks `IPageActionAuthorizer`
  (in `DotFoundry.Runtime.Actions`) before showing and before running each action; while there is no permission system
  `AllowAllActions` is registered, and the permission system replaces it by registering its own authorizer. **Without
  `Permission`** (2026-12-03), a *Process* action requires `Modify` on the page's table and *Navigation*,
  *Reports* and *Related* actions require `Read`: a *Process* action that only reads declares it with `Permission = "Read"`.
- **Errors.** A `PlatformException` (or a validation error) reaches the user with its message. Any other exception
  from the extension's code does not bring down the page: the notice says something failed, with an identifier (`DF0381`), and the
  detail goes to the application log with that same identifier. A concurrency conflict is `DF0382` and a database
  error that no rule translates, `DF0383`.
- **Actions from another class.** `[ExtendsPage<CustomerList>]` on a class with `[PageAction]` methods
  adds them to that page, also from another extension (declaring the dependency). The
  class needs a parameterless constructor (`DF0012` if the page does not exist).
- **A file.** An `ActionFile` parameter (name, type and content) makes the action ask for the file before
  running: the UI opens a dialog with its picker and without a file it does not run.
  `[PageAction(Accept = ".nupkg", MaxFileSize = 32 * 1024 * 1024)]` limits the types and the size (10 MB by default).
  More than one `ActionFile`, a size that is not positive, or `Accept`/`MaxFileSize` on an action without a file is `DF0101`.
- **Opening something else when done.** `context.OpenNew<TPage>(values)` opens the new card of a page with fields already
  set (by property name), without inserting anything until the user completes it: "Copy" on an environment opens the
  new environment with the source and type filled in. `context.OpenFiltered<TPage>(new() { ["Field"] = "filter" })` opens a
  list, a diagram, a calendar, a kanban or a Gantt with filters in its address
  (the diagram of a single flow: `/flow-designer?FlowCode=STANDARD`). `context.Hyperlink(url)` navigates to a full address when done
  (the `/jobs` dashboard, another environment `/{customer}/{environment}/`, `?company=Main`); an `http(s)` address of another site opens
  in another tab. `context.Show(title, text)` shows a dialog with a long text that can be copied (a report, a
  secret that is shown only once); for a short notice, `Message`.
- **Downloading a file** (2026-10-19). `context.Download("export.csv", "text/csv", bytes)` delivers the file to the
  browser when done, without leaving the page. One per action (several, in a ZIP). It does not
  go through storage: `ActionDownloads` keeps it in memory for five minutes under a random token, for a single
  download by whoever ran the action (`/{customer}/{environment}/downloads/{token}`). A file that must stay with a
  record goes through `IFileStorage`.

### Actions that ask for data

An action that needs the user to type something before running (a rejection reason, whom to reassign to, a
date) receives its **options**: a row of a virtual table with no source
(2026-10-19). There is no need for a "request" table with its card or a
`TableSource`: the table is not stored anywhere.

```csharp
[Table("reject_options", Type = TableType.Virtual), Caption("Reject")]
public class RejectOptions : TableEntity
{
    [MaxLength(250), Field("reason"), Caption("Reason")] public string Reason { get; set; } = "";
    [Field("notify_requester")] public bool NotifyRequester { get; set; } = true;          // the default value comes from C#
    [MaxLength(50), Field("delegate_to"), UserCode] public string DelegateTo { get; set; } = "";   // user lookup
}

[PageAction("Reject", Icon = Icon.X)]
public void Reject(IQueryable<ApprovalStep> selected, RejectOptions options, IDataContext data)
{
    if (options.Reason.Length == 0) throw new PlatformException(T("Give a reason."));
    …
}
```

- **The dialog.** The UI opens a dialog with the action's caption and one editor per field (system and
  obsolete fields are not shown), with the same controls as the card: `[TableRelation]` and `[UserCode]` lookups,
  enums, dates, the class's `OnValidate`/`OnValidateAsync` and the `OnAfterValidate` subscribers. The dialog's
  button runs the action; if it throws a `PlatformException`, the error appears in the dialog with what was typed and the user
  corrects it and tries again. Canceling runs nothing. With `Confirm` the confirmation comes before opening it; with an
  `ActionFile`, the file is requested first.
- **Without a dialog.** Whoever runs the action from code (`PageActionRunner.RunAsync(..., options: ...)`) passes the options or,
  without them, the action receives them with their default values. Required values are checked by the action itself.
- **Errors.** An action with a parameter that is a row of a table that is not virtual (except the page's own), of
  a table extension, or with two options is `DF0112`.

## Excel from lists

Every list (`ListPage`, `ListPartPage`; not public or embedded ones) has an *Excel* menu (spreadsheet icon) on the right of the bar with
**Export to Excel** and **Import from Excel**, without declaring anything (2026-11-20,
second PR of the "Reports, Excel and copy company" plan). A page removes them with
`[Page(ExcelExport = false, ExcelImport = false)]`; setting them to `true` on a page that is not a list is `DF0257`.

- **Export** outputs the current view: the filters (from the grid, the panel, the address, the part's link and the
  search), the sort order and the visible columns, with **all** matching rows, not just the loaded ones. With rows
  marked, it asks whether to export only those. Cells carry their type (numbers with the field's decimals, dates,
  booleans; enums by their caption) and the header is the column caption in the language of the person exporting. A
  hidden `_dotfoundry` sheet stores the table, the page and the field of each column, so the file works as a template even if
  captions or the language change. Rows are read in batches of 1,000 with `TableService` (the permissions of the person
  exporting). More than 50,000 rows (`ExcelLimits.MaxExportRows`) are not downloaded immediately: the user confirms and the
  export is queued in the `reports` queue and arrives in their *Report Inbox* (`report = "@excel"`).
- **Import** asks for the `.xlsx` (10 MB at most) and the options: *Add and update* (default; a row whose key already
  exists is modified, only with the whole key in the file) or *Add only*, and *Validate only*. It never deletes. Columns are
  matched through the `_dotfoundry` sheet; without it, by the column caption on the page, the field caption, the key or the
  property name (case-insensitive). Columns that do not match are ignored, as are those that are read-only in the
  list, calculated, system or auto-increment. Each cell is converted to the field's type (`ExcelValues.Convert`: an
  Excel number or date, or text in the importer's language or invariant; enums by caption or
  name, `[Flags]` comma-separated) and validated as on the card (`EventDispatcher.ValidateAsync`: field
  rules, relations, `OnValidate` and subscribers), and the row is saved with `SaveAsync(page, ...)`, with the page's hooks and
  `Editable` rules. A part sets the values of its link on new rows.
- **All or nothing.** The import runs in a transaction with a savepoint per row: if any row fails none is written,
  and the list shows how many failed along with the first one and offers to download the same workbook with an *Error* column
  holding each row's message. *Validate only* does the same and rolls back at the end. If everything goes well: "N added, M updated".
  Insert permissions are required (and modify permissions for *Add and update*); a workbook exported from another table is
  rejected. At most 10,000 rows per file (`ExcelLimits.MaxImportRows`).

From code, `IExcelExport` (in the SDK, `DotFoundry.Files`) exports a table with the columns of its first list (or
those requested, by `Key`) and filters with the filter syntax:

```csharp
[PageAction("Export open tickets", Area = ActionArea.Process)]
public async Task ExportOpen(ActionContext<Ticket> context, IExcelExport excel)
{
    var file = await excel.ExportAsync<Ticket>(new Dictionary<string, string> { ["Status"] = "Open" });
    context.Download(file.FileName, file.ContentType, file.Content);
}
```

Internals: `DotFoundry.Runtime/Excel` (`ExcelListService`, `ExcelValues`, `ExcelLimits`, `IExcelWorkbook`) and the
ClosedXML engine `DotFoundry.Reporting/ExcelListWorkbook`, registered by `AddDotFoundryReporting()`; without an engine, the list does not show the
menu. Tests in `tests/DotFoundry.Tests/ExcelAndCopyCompanyTests.cs`; walkthrough `tests/e2e/excel.mjs`.

## Copy company

The **Copy** action of *Companies* creates a new company with all the data of another one (see
[environments](environments.md#copy-company)). A per-company table that must not be copied (logs, queues, inboxes)
declares it with `[Table("x", CopyWithCompany = false)]`; on a table that is not per company it is `DF0258`. After copying, in the
same transaction and with the new company as the current one, the integration event `CompanyCopied(Source, Target)` is published
so an extension can adjust whatever it needs:

```csharp
[EventSubscriber]
public void OnCompanyCopied(CompanyCopied copied, IDataContext data)
{
    foreach (var entry in data.Query<SyncState>()) entry.LastSync = null; // the copy starts unsynchronized
}
```

## Declarative queries

For summaries that join and aggregate several tables ("sales by customer and year") there are declarative queries (2026-12-03): a
`QueryRow` row and a `QueryDefinition<TRow>` with `[Query("name")]` that declares `From`, `Join`, `Group`/`Sum`/
`Count`... columns, filter fields, filters, sort order and `Top`. The platform translates it into a single SQL statement and the row is used
as a read-only table in a `ListPage` (with `DrillDown` to the source list), widgets, an `ApiPage` (`GET`
only) and code (`data.Query<TRow>()`). Full guide in [Queries](queries.md).

## Outgoing email

An extension sends email by queuing it with `IEmail.EnqueueAsync` (2026-12-03) in the transaction of whoever requests it: if the
action is rolled back, it is not sent. The mailbox is chosen by the administrator in the extension's setup with an
`[EmailAccountCode]` field (`null`: the default mailbox); the outbox sends in the background with retries and publishes
`OnAfterEmailSent`/`OnAfterEmailFailed`. Full guide in [Outgoing email](email.md).

## Virtual tables and sources

A table whose data is not in the environment's database (Identity users, control plane
environments, Hangfire jobs) is declared **virtual** (that is how
*Users*, *Companies* or *Permission sets* work), and its rows are provided by a **source**. That way system screens are normal pages: list, card,
actions, filters, views, their own address and Ctrl+K (2026-10-15).

```csharp
[Table("platform_environment", Type = TableType.Virtual), Caption("Environment")]
public class PlatformEnvironment : TableEntity
{
    [Key, MaxLength(40), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
    // …
}

public sealed class PlatformEnvironmentSource(ControlPlaneService control, IAdminCenterAccess access)
    : TableSource<PlatformEnvironment>
{
    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);   // on top of permissions
    public override Task<IReadOnlyList<PlatformEnvironment>> ReadAsync(TableSourceQuery query, CancellationToken ct) => …;
    public override Task<PlatformEnvironment> InsertAsync(PlatformEnvironment row, CancellationToken ct) => …;   // "New" is available
    public override Task DeleteAsync(PlatformEnvironment row, CancellationToken ct) => …;                       // "Delete" is available
}

// The platform: services.AddTableSource<PlatformEnvironment, PlatformEnvironmentSource>();
// An extension: in its IExtensionStartup, services.AddScoped<TableSource<T>, Source>().
```

- **Reading.** `ReadAsync` returns the rows the acting user can see; `TableSourceQuery.Equalities` carries the
  equality filters (a part's link, a card's key) in case the source wants to read less. The
  platform filters, sorts and pages in memory with the same syntax as in PostgreSQL, so returning too much is not
  an error. A row's `SystemId` is deterministic (a hash of the table name and the key); a table without
  `[Key]` uses the `SystemId` the source provides (the id of the user, of the API client).
- **Writing.** What the source overrides is what can be done: without `InsertAsync` there is no "New", without
  `ModifyAsync` the card is read-only, without `DeleteAsync` there is no "Delete". `Operations` also removes an operation
  that the source performs but the UI should not offer. The row returned by `InsertAsync` and `ModifyAsync` goes back to the card
  (an id, the secret of an API client that is only shown when it is created), except for the fields the user changed while
  it was saving. The data-less hooks (`OnInsert`, `OnModify`, `OnDelete`) and table permissions apply as on a
  normal table; errors for the user are `PlatformException` or `FieldValidationException`.
- **Access.** `CanAccess` is the source's own condition (platform administrators only). Without access, the
  table's pages do not appear in Ctrl+K or in the home page links, and they do not open (`TableService.CanOpen`).
- **A normal table with a source.** A PostgreSQL table can have a source just for its writes: it is read from the
  database and whatever the source overrides replaces the EF Core save (creating a company runs the per-company
  installs; an extension package is not inserted by hand, it is uploaded with the "Upload" action).
- **Limits.** A virtual table has no columns: it does not support calculated fields or FlowFilters, `[Media]`,
  auto-increment, number series, table extensions or attachments, and it is not used by API pages, diagrams,
  calendars, kanban, Gantt or widgets (`DF0100`). It does support relations (`[TableRelation]`) to another virtual or
  normal table, for the lookup dropdowns.
- **Background processes.** `list.RefreshWhile(row => condition)` and `card.RefreshWhile(...)` re-read the list
  or the card every two seconds while any row meets the condition (a package being validated, an environment being created);
  the card waits if there are unsaved changes.

The platform screens built this way are in `src/DotFoundry.Runtime/Platform` (extensions, companies,
environments, organizations and background jobs) and `src/DotFoundry.Security/Platform` (users, roles,
permission sets, objects, API clients, members, platform users and "My settings"). Those of the
[Admin center](admin-center.md) carry `[AdminCenterPage]` and only open under `/admin`.

## Installing a package

A package reaches the environment in two ways: uploaded by hand, as follows, or downloaded from a NuGet gallery (nuget.org or a
private feed) from **Extension gallery**, which also shows versions and updates; see
[Extension galleries](galleries.md). What is downloaded enters step 2 of this same cycle and, if validation finds it
valid, is installed automatically.

1. `Ctrl+K` → **Extensions** (page `ExtensionPackageList`, address `extensions`) and **Upload**, which asks for the `.nupkg`
   (up to 32 MB).
2. It is stored in the tenant's `dotfoundry.extension_package` table and a Hangfire job (`validation` queue) validates it:
   package format, an assembly with `[assembly: Extension]`, id equal to the package's, reference to
   `DotFoundry.Sdk`, installed dependencies and metadata that compiles together with what is already installed (`DF0001`...).
   A package cannot use an id starting with `dotfoundry.` nor carry an assembly with a reserved name (`System.*`,
   `Microsoft.*`, `DotFoundry.*`, a library the host provides): reference the NuGet package instead of copying its DLL
   (`DF0121`). Packages are uploaded in an environment, never in the Admin center (`DF0128`).
   If the only APIs outside the allow-list are in libraries the package brings, it waits in *Needs consent*: platform
   staff read the report and click **Consent to libraries** for that version (`DF0410`, see
   [security](security.md#libraries-the-package-brings-consent)).
   The list re-reads itself while the package is being validated; the report stays on the row ("Reports" → "Validation report").
   A package compiled against a `DotFoundry.Sdk` newer than the platform's (it uses an attribute, a class or
   a member that does not exist here) ends up *Invalid* with the missing type: the platform must be updated before
   installing it. Any other unexpected validator failure also leaves the package *Invalid* with the reason, never in
   *Validating*.
   The report also says which version it replaces and whether its dependencies are present (see
   [Dependencies and versions](#dependencies-and-versions)) and what will change in the database on install: the tables, columns,
   indexes and keys that will be created, warnings about what is dropped because it is `[Obsoleted(Removed)]` and, as an error, a
   destructive change (see [Schema plan](data.md#schema-plan)). Nothing is applied until **Install** is clicked.
3. **Install**: it is loaded in its own `AssemblyLoadContext` (sharing `DotFoundry.Sdk` with the host), the
   `MetadataModel` is recompiled, its schemas and tables are created (additions only; a destructive change leaves it *Failed* with the
   reason) and the pages appear in `Ctrl+K` without restarting; anyone with a page open sees a notice with "Reload" to
   switch to the new model (the previous one keeps serving what was already running for two minutes). Only platform
   staff (`Administrator`) upload, validate, install or uninstall packages (`DF0120`), and validation rejects code
   that uses forbidden APIs (`DF0121`) or calls something that does not exist (`DF0122`): see
   [security](security.md#extensions-trusted-code). In production, an update first copies the
   environment's database ([environments](environments.md#recycle-bin-and-backups)). A new version of the same extension replaces the
   installed one; its data is kept and the extensions that depend on it are reloaded against the new one.
4. **Uninstall** removes the extension from the model and leaves its tables with their data. If another installed extension depends on it, it is
   rejected with the name of that other one; **Uninstall with dependents** (with confirmation) removes both, also with their
   data intact. On startup, the platform loads the packages in the *Installed* state.

## Dependencies and versions

An extension's dependencies and versions (item 5.1 of the review, 2026-11-13; default answers from the plan):

```csharp
[assembly: Extension("northwind.helpdesk", Name = "Northwind Helpdesk", Dependencies = ["northwind.crm>=1.0"])]
[assembly: AssemblyVersion("1.2.0")]
```

- `ShowMyCode = false` in the same attribute hides the extension's code from the environment's symbol feed: whoever
  downloads it to build on it gets only its structure, without method bodies or symbols ([Debugging extensions](debugging.md)).
- Each dependency is the id of another extension and, optionally, `>=` and its minimum version, from 2 to 4 numbers (`1.2`,
  `1.2.0` and `1.2.0.0` are the same). Without a version any is valid. A malformed, repeated or self-referencing one is
  `DF0290` (also in the analyzer); a missing one or one older than the minimum, `DF0291`; a cycle, `DF0292`.
- The extension's version is that of its assembly (`AssemblyVersion`, the one the lifecycle also uses). The
  package's (`<Version>` in the `.csproj`) must match in the numbers; it can carry a prerelease suffix
  (`1.2.0-beta1`), which with equal numbers is earlier, as in NuGet.
- **No downgrades**: a package with a lower version than the installed one is *Invalid*. To go back, publish
  a new version with the previous code.
- **The same version** is accepted with a warning (WARN), to reinstall a rebuilt package without changing the number; its
  upgrade code does not run because the version does not increase.
- A new version of an extension that others depend on is validated and installed together with them: if one needs a
  higher minimum version (`ERR The installed extension '…' needs …`) or stops compiling with the new one, the package is
  *Invalid*.
- On startup, a package whose dependency is missing or older than the minimum is not loaded (it stays *Failed* with the reason)
  and the rest of the environment starts anyway.

## Metadata and page inspection

Queryable metadata and page inspection
(item 5.4 of the review, 2026-11-13). The environment's model is exposed as **metadata tables**: virtual tables computed
in memory from the loaded metadata, declared in the SDK (`DotFoundry.Metadata`) so that extension code can read them,
and compiled into the platform's system extension (`dotfoundry` schema). They never show row data. Each one has a platform
page in `Ctrl+K` → *Administration* (`DotFoundry.Runtime/Platform/MetadataPages`, `MetadataInformationService`):

| Table (class) | Page and address | What it shows |
| --- | --- | --- |
| `table_information` (`TableInformation`) | *Table Information*, `table-information` | Each table (`schema.table`): caption, extension, type (normal, virtual, table extension, setup, query), whether it is per company, number of fields, estimated rows and size (from `pg_class`) and whether it is obsolete. Its card lists the fields; the **Count records** action counts the actual rows, per company, and requires read permission on that table. |
| `field` (`FieldInformation`) | *Fields*, `fields` | Each field: table, property, column, caption, type with neutral names (`Text`, `Integer`, `Decimal`, `Enum (Status)`...), length, class (normal, calculated, calculation filter), key, required, system, relation, obsolete and the extension that adds it. |
| `page_information` (`PageInformation`) | *Page Information*, `page-information` | Each page: caption, type, table, extension, usage category, number of actions and the page extensions that extend it (`PageMetadata.ExtendedBy`). **Fields** and **Actions** open the page's fields and actions. |
| `page_action_information` (`PageActionInformation`) | *Page Actions*, `page-actions` | Each page action, including those page extensions add: page, name, caption, area, scope, promoted, group, the permission it checks, whether it asks for confirmation, whether a page extension adds it and the extension that declares it. |
| `enum_information` (`EnumInformation`) | *Enum Information*, `enum-information` | Each enum used by a table or declared as an extensible enum: full and short name, type (enum, flags, extensible), extension, number of values and, for an extensible enum, the interfaces its values implement. Its card lists the values. |
| `enum_value_information` (`EnumValueInformation`) | *Enum Values*, `enum-values` | Each value in this environment: enum, ordinal, name, caption, style, obsolete and the extension that declares it (for an extensible enum, the one that adds it). |
| `report_information` (`ReportInformation`) | *Report Information*, `report-information` | Each report: name, caption, class (the name in permissions), extension, usage category, number of data items, the tables of its dataset, whether it has a request page and whether it always runs in the background. |
| `query_information` (`QueryInformation`) | *Query Information*, `query-information` | Each declarative query: row table (`schema.table`), caption, extension, data items, columns, whether it groups, its `Top` and the tables it reads. **Fields** opens its columns and filter fields. |
| `permission_set_information` (`PermissionSetInformation`) | *Permission Set Information*, `permission-set-information` | Each permission set declared in code (`[PermissionSet]`): code, name, extension and how many tables, pages, reports and indirect tables it has. Its card lists the permissions. Sets created by administrators are data and stay in *Permission Sets*. |
| `permission_information` (`PermissionInformation`) | *Permission Information*, `permission-information` | Each permission of those sets: set, object type (table, page, report), object, whether it is indirect and, for a table, read, insert, modify and delete. |
| `extension_information` (`ExtensionInformation`) | *Extension Information*, `extension-information` | Each extension loaded in the environment, the platform's own included: id, name, version, schema, dependencies and how many tables, pages, reports and queries it has. **Tables** and **Pages** open them. |

### Metadata tables

Extension code reads the metadata tables with `IDataContext.Query<T>()`, like any other table; the rows are computed in
memory from the environment's model, so the `DotFoundry.Linq` operators run synchronously and nothing reaches PostgreSQL:

```csharp
using DotFoundry.Linq;
using DotFoundry.Metadata;

// The values another extension added to our extensible enum.
var added = await data.Query<EnumValueInformation>()
    .Where(v => v.EnumName == typeof(CustomerStatus).FullName && v.ExtensionName != "Acme Customers")
    .ToListAsync();

// Whether an extension is loaded, and which version.
var fleet = await data.Query<ExtensionInformation>().FirstOrDefaultAsync(e => e.ExtensionId == "fabrikam.vehicles");
```

- Reading requires read permission on the table, as usual: the **PAGE INSPECTION** set has it. Code that reads them on
  behalf of any user declares it as an indirect permission of its permission set
  (`.Indirect<ExtensionInformation>(TablePermission.Read)`).
- `TableInformation.Records` and `SizeKb` are only filled in on the page, which reads them from PostgreSQL; from code they
  are empty.
- Any other virtual table is read only through its source, on its page: `IDataContext.Query<T>()` over it throws `DF0490`.

**Page inspection**: `Ctrl+Alt+F1` or **Inspect page** in the user menu opens a side panel (`BbSheet`,
`Shell/PageInspector`) with the page being viewed (name, type, table, extension and version, who extends it and the
table extensions of its table), the applied filters and the fields of the current record with their value (in a list, the
selected row if there is only one; those from table extensions, with the extension that adds them; system fields at the
end). A link opens *Fields* filtered by that table.

Permissions: these are normal tables for security purposes. The **PAGE INSPECTION** system permission set ("Page inspection and
metadata", `PageInspectionPermissions`) grants reading the metadata tables and opening their pages; `SUPER` includes it. Without permission to
read *Page Information* inspection is not offered (neither the shortcut nor the menu entry).

## Role Centers and widgets (home page)

The home page is the **Role Center** of the user's profile. An extension declares
widgets and a Role Center that places them; each user can then change their own layout (see
`tests/Fixtures/Acme.Customers/RoleCenters/SalesManagerRoleCenter.RoleCenter.cs` with its `Widgets/` and `src/DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`).

```csharp
[Caption("Blocked customers")]
public class BlockedCustomersCue : CueWidget<Customer>              // cue: count or sum, opens the filtered list
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.Blocked, FilterOperator.IsTrue)               // fixed filters; also passed to the list it opens
        .Icon(Icon.Ban).Description("Need attention")
        .OpensPage<CustomerList>();                                 // by default, the table's first list
}

[Caption("Credit limit")]
public class CreditLimitCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue.Sum(c => c.CreditLimit).Format("N0").Icon(Icon.Wallet);
}

[Caption("Customers by kind")]
public class CustomersByKindChart : ChartWidget<Customer>          // chart: GroupBy + Count/Sum; Bar, StackedBar, Line, Area, Pie…
{
    protected override void Build(ChartBuilder<Customer> chart) => chart.GroupBy(c => c.Kind).Count().Kind(ChartKind.Donut);
}

[Caption("Latest customers")]
public class LatestCustomersList : ListWidget<Customer>            // summary list: columns, order and Take; a row opens its card
{
    protected override void Build(ListWidgetBuilder<Customer> list)
    {
        list.Column(c => c.No); list.Column(c => c.Name);
        list.OrderBy(c => c.SystemCreatedAt, descending: true).Take(6);
    }
}

[Caption("Sales")]
public class SalesLinks : LinksWidget                               // quick links to pages (by type) or addresses
{
    protected override void Build(LinksBuilder links) => links
        .Page<CustomerList>("Customers", "table")
        .Page<ExtensionPackageList>("Extensions", "package");
}

[Profile("SALES MANAGER", Caption = "Sales Manager", IsDefault = true), Caption("Sales Manager")]
public class SalesManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<CustomersCue>();                          // without At, right after the previous one (12 columns)
        roleCenter.Widget<BlockedCustomersCue>();
        roleCenter.Widget<LatestCustomersList>().Size(5, 7);        // width in columns and height in 40 px rows
        roleCenter.Widget<CustomersByKindChart>().At(6, 4).Size(4, 7);
    }
}
```

- **Widgets**: five types, `CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget` and `ValueWidget<T>` (see
  "Charts and cues by period and value widgets"). They are identified by their
  type name, carry `[Caption]` and go into the tenant's **catalog** (`MetadataModel.Widgets`): any user
  can add a widget from any installed extension to their home page. Fixed filters (`Where`) use the same
  operators as lists (`FilterOperator`) or a filter (`.Where(t => t.DueDate, "<t")`, also with relative
  dates, which are recalculated on each load), also on calculated fields (FlowFields, like `%me` in an
  `Exist`), and aggregates (`Count`, `Sum`, `GroupBy`) are calculated in SQL.
- **Role Center**: `RoleCenter` with `Build`, which places widgets on a 12-column grid (`At`, `Size`; without `At`
  they are placed from left to right; a widget that would cover one placed before it moves down until it is clear). The `[Profile]` on the class creates the profile in `dotfoundry.profile` the first time
  the extension is seen (it is not overwritten afterwards); `IsDefault` makes it the profile for users without a profile, if
  there was no default one already. A new environment, with no extensions, already has one: `ADMINISTRATOR` ("Platform
  Administrator", `DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`), with technical information about the environment (installed
  and pending extensions, companies, profiles and links to the system pages). That is why
  installing an extension with `IsDefault` later does not change the home page of those who have not chosen a profile.
- **Profiles**: `dotfoundry.profile` (code, caption, Role Center, default) is managed from the
  **Profiles** page (`Ctrl+K`, Administration group). The profile card picks its Role Center from a dropdown of the Role
  Centers of the installed extensions (virtual table `dotfoundry.role_center_page`, read from the model; the stored value is
  the page's full type name, and the dropdown and the list show only its caption). A profile whose Role Center is no
  longer installed (its extension was uninstalled) is deleted, together with the users' choice of it, the next time a
  home page is resolved; those users go back to the default profile. Each user chooses their profile in the dropdown on the right of the home page or in "My
  settings" (`dotfoundry.user_profile`); without a choice, the default profile. The administrator assigns each user's
  profile on the user card (**Users** page). The three places write the same row: what a user picks is a profile, and the
  profile carries the Role Center.
- **Permissions**: a widget is only rendered (and offered in "Add widget") if the acting user can read its table (or, for a value
  widget, those of `Reads<T>()`); clicking a
  widget only opens pages they can run and links to pages without permission do not appear (see `docs/security.md`).
- **Per-user layout**: "Edit layout" on the home page (Blueprint Dashboard Grid) lets you move, resize,
  remove and add widgets; "Save" stores it in `dotfoundry.role_center_layout` for that user and that Role Center and
  "Restore default" goes back to the declared one. A saved widget whose extension is uninstalled is skipped when rendering.
- **Navigation**: a cue navigates to its list with the filters set in the address (the user sees them
  in the columns and can remove them); a chart segment adds the filter of its group; a row of the summary list
  opens its card; `OpensUrl` is for what is not a declarative page (the `/jobs` dashboard, an external website).
- **Metadata errors**: a widget on a table that is not installed or that fails to build is `DF0015`;
  a Role Center that places an unknown or repeated widget, `DF0016`.

### Charts and cues by period and value widgets

Since 2026-11-13 a chart groups by periods of a date, with series, and a cue is limited to the current period and
compared with another. The boundaries are computed in the **user's time zone** (see "Time zone" below).

```csharp
[Caption("Decisions by month")]
public class DecisionsByMonth : ChartWidget<Decision>
{
    protected override void Build(ChartBuilder<Decision> chart) => chart
        .GroupBy(d => d.DecidedAt, DatePeriod.Month)    // Day, Week (starts on Monday), Month, Quarter or Year
        .Periods(12)                                    // the last 12 up to the current one (12 by default, 60 at most)
        .Series(d => d.Result)                          // one series per value; from 8 on, the rest go into "Other"
        .Kind(ChartKind.StackedBar);                    // Bar, HorizontalBar, StackedBar, Line, Area, Pie, Donut
}

[Caption("Approved this month")]
public class ApprovedThisMonth : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Where(d => d.Result, "Approved")
        .Period(d => d.DecidedAt, DatePeriod.Month)     // only this month's rows
        .Compare(Comparison.PreviousPeriod, Better.Higher);  // change versus last month, green if it goes up
}

[Caption("Approval rate")]
public class ApprovalRate : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Rate(r => r.Where(d => d.Result, "Approved"))  // those that also meet this out of all, as a percentage (P1)
        .Period(d => d.DecidedAt, DatePeriod.Month);
}

[Caption("Average approval time")]
public sealed class AverageApprovalTime : ValueWidget<TimeSpan>
{
    protected override Task<TimeSpan> ComputeAsync(IDataContext data, WidgetPeriod period, CancellationToken ct)
    {
        var steps = data.Query<ApprovalStep>().Where(s => s.DecidedAt >= period.Start && s.DecidedAt < period.End).ToList();
        return Task.FromResult(steps.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)steps.Average(s => (s.DecidedAt - s.CreatedAt).Ticks)));
    }

    protected override void Build(ValueWidgetBuilder value) => value
        .Period(DatePeriod.Month).Compare(Comparison.PreviousPeriod, Better.Lower)
        .Reads<ApprovalStep>();                         // only visible to those who can read that table
}
```

- **By period**: `GroupBy(field, DatePeriod.X)` on a `DateOnly`, `DateTime` or `DateTimeOffset` (`DF0323` otherwise).
  Each row's period is a `CASE` over the precomputed boundaries (`DatePeriods`, in `DotFoundry.Data/Querying`), so
  grouping happens in SQL and the boundary is exact in the user's time zone; periods without rows come out as 0 so the line
  has no gaps. Clicking a period opens the list with that range (`?DecidedAt=2026-10-01..2026-10-31`) and, with series,
  also with the clicked series.
- **Series**: `Series(field)` adds a second grouping, on any chart except pie and donut (`DF0324`). The
  series are sorted by their weight and rendered with the theme colors (`--chart-1`...`--chart-5`).
- **Cue by period**: `Period(date, DatePeriod.X)` counts or sums only the current period (and opens the list with it);
  `Compare(Comparison.PreviousPeriod | SamePeriodLastYear, Better.Higher | Lower)` shows the change in a green or red
  badge; without `Period` it is `DF0324`. `Rate(r => r.Where(...))` divides what also meets those filters by the total
  (without rows, "—").
- **Value widget** (`ValueWidget<T>`, `WidgetKind.Value`): the figure is computed by the extension in C#, with the type
  declared and checked by the C# compiler, like a Vue `computed`: `int`, `long`, `decimal`, `double` or
  `TimeSpan` (`DF0325` with another; a `TimeSpan` is rendered as a duration, "3 h 20 min"). `ComputeAsync` receives the
  `IDataContext` and the `WidgetPeriod` (`Start`/`End` as UTC instants, `StartDate`/`EndDate` as dates, end excluded;
  without `Period`, `IsAll` and all time); with `Compare` it is called twice. It runs in an `ExtensionExecution` inside
  a transaction that is never committed, with a 5 s limit (`WidgetDataService.ValueTimeout`): an error or a
  timeout is shown in the widget and the rest of the home page carries on. Extension code does not go through permissions, so
  `Reads<T>()` declares the tables it reads and the widget is only offered and rendered to those who can read them.

#### Time zone

Days, weeks and months start at midnight in the user's time zone (`UserTimeZone`, 2026-11-13): the one chosen in
*My settings*; otherwise, the browser's (`Intl.DateTimeFormat().resolvedOptions().timeZone`, which `Routes.razor` reads when
opening the circuit); otherwise, the environment's (*Time zone* field on the environment card, for what runs without a browser:
jobs, API, emails); otherwise, the platform's `DotFoundry:TimeZone`; and otherwise, UTC. Dates with time are still stored in
UTC: the time zone only decides where each period is cut. Names are IANA (`Europe/Madrid`); the offered time zones
come from the *Time Zones* virtual table (`dotfoundry.time_zone`).

## Trying it with the sample

```bash
dotnet pack tests/Fixtures/Fabrikam.Vehicles -c Release -o ./nupkgs    # fabrikam.vehicles.1.0.0.nupkg
```

## Relations between tables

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

### Relations with conditions and filters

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

### Renaming records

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
## Calculated fields

A FlowField is a calculated field that aggregates another table: it has no column; it is a subquery over that table
that travels in the same query that brings the rows of the list or card (one query, not one per row). It is shown
read-only and, like any column, it can be sorted and filtered (the subquery goes into the `ORDER BY` and the
`WHERE`). It is a `[Computed]` property declared in the table's `IComputedFields<T>` (like the
[computed fields](#computed-fields)) with typed expressions: the source table, its field and the condition that says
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
text that cannot be parsed is `DF0082`. Each part also becomes a filter of the drill-down (below), which is why the
condition only takes these forms.

**Filtering by another calculated field.** The source field of a condition can itself be a FlowField of the source table
(one level only): a task dependency filters by `FromState`, a `Lookup` of the state of the task it depends on, without
storing a boolean copy.

**FlowFilter fields (`[FlowFilterField]`).** They have no column, are not columns or card fields and only serve to filter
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

**In code queries.** `data.Query<Customer>().Where(c => c.Balance > 0).OrderBy(c => c.Balance)` is translated:
when compiling the query, `Querying/CalculatedFieldsQueries` replaces each FlowField (and each `Sql` computed field) with
its subquery. The rows `Query` returns arrive **uncalculated**; to get the values, `CalcFieldsAsync` (below). Relative
dates in a `MatchesFilter` (`t`, `-7D`) are fixed when the query is compiled for the first time: in a code query that
repeats over several days, prefer a filter with the date as a parameter.

## Search, drill-down and lookup

Three UI aids (2026-12-03, items 4.1–4.3 of the review) that come automatically from the metadata and are adjusted from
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

## Computed fields

A computed field (2026-12-03) is calculated from the row itself, like a *computed* property of a component: no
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
| `.Sum<T>(…)`, `.Count<T>(…)`… | In the same query as the row | Yes | FlowFields: aggregates over another table ([Calculated fields](#calculated-fields)) |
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
virtual table no `Sql` ones (`DF0153`). The other codes (`DF0150`–`DF0156`) are in [errors.md](errors.md#computed-fields-df0150df0159).

**Asynchronous queries.** Extensions only see the SDK, so EF Core's asynchronous operators are not available; the SDK's
are in `using DotFoundry.Linq;`: `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `FirstAsync`, `FirstOrDefaultAsync`,
`SingleOrDefaultAsync`, `CountAsync`, `AnyAsync`, `SumAsync`, `MinAsync` and `MaxAsync`, with pending changes saved first
like any `IDataContext` query. On an in-memory query (tests, virtual tables) they simply run.

## Phase 3: extensibility between extensions

What lets an extension be built on top of another without touching it (2026-10-10). The complete sample is `tests/Fixtures/Fabrikam.Vehicles`, which extends `Customer` from `tests/Fixtures/Acme.Customers`; its browser walkthrough is `tests/e2e/extensibility.mjs`. The metadata errors of this phase are `DF0050` to `DF0055`.

### Table extensions

```csharp
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>
{
    [Field("fleet_discount"), Caption("Fleet Discount %")]
    public decimal FleetDiscount { get; set; }

    [MaxLength(60), Field("fleet_manager"), Caption("Fleet Manager")]
    public string? FleetManager { get; set; }

    public override void OnValidate(string fieldName) { /* as in a table */ }
}
```

- The fields live in a **companion table** in the schema of the extending extension, with the same name as the extended
  table (`fabrikam_vehicles.customer`): one row per base row, key `system_id` equal to the base row's `SystemId`,
  cascading foreign key (deleting the customer removes its companion) and the company copied if the table is per
  company. The extended table does not change; `SchemaSynchronizer` creates the companion like any other table.
- In code, `customer.Extension<CustomerFleet>()` gives that row's extension (it is created empty if there is no companion
  row; `IsPersisted` says whether it exists in the database) and whatever is changed is saved with the base row in the same
  `SaveChanges`, also if only extension fields were touched. A row read with `IDataContext.Query<T>()` brings its
  companions with `data.LoadExtensionsAsync(row)`; those loaded by `TableService` (list, card, actions) already come with them.
- An extension field cannot have the name of a field of the table or of another extension of it (`DF0050`, also flagged
  by the analyzer against the table): prefix the fields of an extension with its own name (`FleetDiscount`), so that the
  table can add fields in a later version without breaking it. The class names of extensions, like those of every
  object, are unique in the environment too (`DF0006`; see [Physical names](data.md#physical-names)).
- An extension field is identified in filters and sorting by its **key** `Extension.Property`
  (`FieldMetadata.Key`: `CustomerFleet.FleetDiscount`); the table's own fields are still `Property`.
  `TableMetadata.AllFields` iterates over its own and those of all extensions; `FindField(key)` and `Field(PropertyInfo)`
  find any of them. An extension field is only calculated and filtered if the acting user can read the companion table.
- Rules (`DF0050`): the class derives from `TableExtension<T>` and carries `[ExtendsTable<T>]` with the same `T`;
  `T` is an installed table and not another extension; two extensions of the same table do not share a class name.
- **Relations and calculated fields** (2026-10-15): a table extension declares `[TableRelation]`, FlowFields and
  `[FlowFilterField]` like a table (its `IComputedFields<T>` can only declare FlowFields). The relation is a foreign key of
  the companion table (the violation arrives as an error on the field `Extension.Property`; deleting the referenced target
  is prevented). In a FlowField condition, `x.Field` is a field of the extension itself and `x.Base().Field` one of the
  extended table. The calculated field is evaluated over the extended row, so it has a value even if the row has no
  companion, and it is sorted, filtered and used in views like any other (`AccountSupport.OpenTickets` with `>0`). Sample
  in the helpdesk, on the CRM account:

  ```csharp
  [ExtendsTable<Account>]
  public class AccountSupport : TableExtension<Account>, IComputedFields<AccountSupport>
  {
      [MaxLength(20), Field("support_agent"), Caption("Support Agent")]
      [TableRelation<Agent>(DisplayField = nameof(Agent.Name))]
      public string? SupportAgent { get; set; }

      [Field("support_agent_email"), Caption("Agent E-Mail"), Computed]
      public string? SupportAgentEmail { get; set; }

      [Field("open_tickets"), Caption("Open Tickets"), Computed]
      public int OpenTickets { get; set; }

      public static void Computed(ComputedBuilder<AccountSupport> c)
      {
          c.Field(x => x.SupportAgentEmail).Lookup<Agent>(a => a.Email, (x, a) => a.Code == x.SupportAgent); // field of the extension
          c.Field(x => x.OpenTickets).Count<Ticket>((x, t) => t.AccountNo == x.Base().No                     // field of the extended table
              && t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed);
      }
  }
  ```
- What is not available: changing fields of the base table.

### Page extensions with layout

```csharp
[ExtendsPage<CustomerCard>]
public class CustomerCardFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddField<CustomerFleet>(f => f.FleetManager).After<Customer>(c => c.Email);   // in the anchor's group
        page.AddGroup("Fleet", g => { g.Field<CustomerFleet>(f => f.FleetDiscount).Format("N2"); g.Field<CustomerFleet>(f => f.PreferredFuel); });
    }

    [PageAction("Vehicles", Area = ActionArea.Related)]                                    // actions work the same way
    public void OpenVehicles(ActionContext<Customer> context) => context.Open<VehicleList>();
}

[ExtendsPage<CustomerList>]
public class CustomerListFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddColumn<CustomerFleet>(f => f.FleetDiscount).After<Customer>(c => c.CreditLimit).Format("N2");
        page.AddFilterField<CustomerFleet>(f => f.FleetManager);
    }
}
```

- `AddColumn` (lists, ListParts and list widgets), `AddField` (cards and FactBoxes; `InGroup("...")`, `After`/`Before` a
  field the page already shows; without an anchor, at the end of the last group), `AddGroup` (cards), `AddFilterField`,
  `AddPart` and `AddFactBox`. The field can be from the page's table or from any of its table extensions.
- The added field or column accepts the same options as on the page itself (`Control`, `Format`, `ReadOnly`,
  `Help`, `Placeholder`, `Range`, `Mask`, `Importance`, `FullWidth`, `Style`, `Style<T>(row => ...)`), validated the same
  way (`DF0040`, `DF0041`); for example `page.AddColumn<AccountSupport>(s => s.Tier).After<Account>(a => a.Type).Control(FieldControl.Badge)`.
- Extensions are merged when compiling the model, in dependency order; the resulting page is what the UI, permissions
  and actions see. `DF0051` errors: a field that is not from the table or its extensions, an anchor or group the page
  does not show, a column on a card, a repeated field, a `PageExtension<T>` of a table different from the page's.

**Anchors** (2026-11-25): an extension places elements next to any named element of the page (see
[Composite pages](#composite-pages-zones-and-named-elements)), including those of another extension already merged,
and changes their properties:

```csharp
page.AddAfter("General", c => c.Group("Support", g => g.Field<AccountSupport>(s => s.SupportTier)));
page.AddBefore("AccountContactsPart", c => c.Part<AccountTicketsPart>().Caption("Tickets").Link<Ticket>(t => t.AccountNo, a => a.No));
page.AddLast("Selected", c => c.Group("Totals", g => g.Field(o => o.Amount)).Span(4));   // inside a row, tab or zone
page.Modify("Activities", m => m.Visible(false));                                        // also Caption, Collapsed and Span
```

- `AddAfter`/`AddBefore` put the elements after or before the anchor, in its same container; `AddFirst`/`AddLast`, at the
  beginning or end of a container (row, tab, group or a zone: `PageZones.Content`, `Start`, `End`). Inside a group only
  fields go (`c.Field(...)`), and a field also serves as an anchor.
- `Modify(name, ...)` changes an element's caption, visibility, whether it starts collapsed or its `Span`; a hidden
  element is not rendered and does not appear in *Customize*.
- The earlier shortcuts still apply: `AddGroup` adds the group after the last group of the content, `AddPart` at the end
  of the content and `AddFactBox` at the end of the right panel.
- An anchor the page does not have is `DF0023`; the rest is validated as on the page itself (`DF0022`, `DF0024`, `DF0025`).

### Events between extensions

```csharp
public class CustomerEvents
{
    [EventSubscriber<Customer>(TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithVehicles(Customer customer, IDataContext data)
    {
        if (data.Query<Vehicle>().Any(v => v.CustomerNo == customer.No))
            throw new PlatformException($"Customer {customer.No} still has vehicles.");
    }

    [EventSubscriber<Customer>(TableEvent.OnAfterValidate, Field = nameof(CustomerFleet.FleetDiscount))]
    public void RequireManager(Customer customer) { /* when the value is accepted on the card */ }
}

public sealed record VehicleRetired(string Plate) : IIntegrationEvent;

public class VehicleRetiredHandler
{
    [EventSubscriber] public void OnRetired(VehicleRetired retired, IDataContext data) { /* … */ }
}
```

- **Table events** (`TableEvent`): `OnBeforeInsert/Modify/Delete` run inside `SaveChanges`, after the row's own hooks and
  before writing; `OnAfterInsert/Modify/Delete`, after writing, in the same transaction (whatever they change is saved
  too; if the "after" subscribers keep changing rows after 10 consecutive rounds, the transaction is rolled back with
  `DF0380`, so that two subscribers that trigger each other do not hang it). `OnAfterValidate` runs when the card accepts a value
  (`EntityTools.Validate` + `OnValidate` without error), with `Field` for a specific field (own or from an extension). A
  subscriber that throws rolls everything back and its message reaches the user. Subscribing to `TableEntity` listens to all tables.
- **Integration events**: a `record` that implements `IIntegrationEvent`, published with `IEventPublisher.PublishAsync`
  (injectable in actions, jobs, subscribers and services); subscribers receive it in the same transaction.
- **Signature** (`DF0052`): a public method of a concrete class (or static) that returns `void`, `Task` or `ValueTask`;
  parameters in any order: the row (the table type or a base), the event, `string` (field name in
  `OnBeforeValidate` and `OnAfterValidate`), `IDataContext`, `ICurrentUser`, `CancellationToken` and any service (own
  or from the platform). The class is instantiated through injection each time.

#### Before validating a field (`OnBeforeValidate`) and validating from code

`TableEvent.OnBeforeValidate` runs with the new value already assigned and before the table's `OnValidate`; with `Field`
it is limited to one field, like `OnAfterValidate`. The complete order when validating is: assign the value,
`OnBeforeValidate` subscribers, the table's `OnValidate`/`OnValidateAsync` and `OnAfterValidate` subscribers. If any of
them throws, the field gets its previous value back and the error appears next to it. The card, the editable list, the
API, planning, Excel and code use it:

```csharp
[EventSubscriber<Customer>(TableEvent.OnBeforeValidate, Field = nameof(Customer.CreditLimit))]
public async Task CheckLimit(Customer customer, IDataContext data)
{
    if (customer.CreditLimit > 100_000 && !await data.Query<Manager>().AnyAsync())
        throw new FieldValidationException(nameof(Customer.CreditLimit), T("Only a manager can set a limit over 100,000."));
}

// From code, the same path as the card, in the caller's transaction:
await data.ValidateAsync(customer, c => c.CreditLimit, 5000m);
```

`data.ValidateAsync(row, x => x.Field, value)` checks the value's type at compile time and first applies the field's
properties (`[MaxLength]`, `[NotBlank]`, minimums and maximums, decimals) and the user field check. Without it, assigning
the property runs nothing.

#### Action events

An extension hooks into a page action of another one, defined on the page itself or added with `[ExtendsPage]`:

```csharp
public class CustomerCardActions
{
    [EventSubscriber<CustomerCard>(nameof(CustomerCard.ToggleBlocked), ActionEvent.OnBefore)]
    public void WarnAboutVehicles(Customer customer, ActionContext<Customer> context, IDataContext data)
    {
        if (customer.Blocked) return;
        var vehicles = data.Query<Vehicle>().Count(v => v.CustomerNo == customer.No);
        if (vehicles > 0) context.Message(T("{0} vehicle(s) of {1} will be released.", vehicles, customer.Name));
    }
}
```

- The subscriber receives, in any order it wants, the same as the action (the row, `IQueryable<T>` with the selection,
  `ActionContext<T>`, `IDataContext`, `ICurrentUser`, `CancellationToken`, services) and `PageActionEvent`, with the page,
  the action name and `Handled`. A page that is not installed, an action that does not exist on it or a parameter that
  cannot be supplied is `DF0190`.
- Order in `PageActionRunner`: permission, `Enabled`/`Visible`, `OnBefore` subscribers, the action method, `OnAfter`
  subscribers and the confirmation. All in the same transaction, also from the API (`[ServiceEnabled]`); a subscriber that
  throws rolls everything back.
- An `OnBefore` that sets `e.Handled = true` **replaces the action**: its method does not run, nor do the following
  `OnBefore`s, while the `OnAfter`s do (with `Handled` set to `true`).
- Without subscribers it costs nothing: the metadata already says who listens to each action.

#### Events that can be handled (`HandledEvent`)

An integration event that inherits from `HandledEvent` carries `Handled`. The first subscriber that sets it to `true` cuts
the chain: the dispatcher does not call the following ones and the publisher checks it to skip its own work. It is a
class, not a `record struct`, so that the publisher sees what the subscribers change.

```csharp
public sealed class OnBeforeCalcDiscount : HandledEvent
{
    public required SalesLine Line { get; init; }
    public decimal Discount { get; set; }
}

var e = new OnBeforeCalcDiscount { Line = line };
await events.PublishAsync(e);
if (!e.Handled) e.Discount = StandardDiscount(line);

[EventSubscriber]
public void VipDiscount(OnBeforeCalcDiscount e)
{
    if (e.Line.CustomerGroup != "VIP") return;
    e.Discount = 15;
    e.Handled = true;
}
```

Table events and `OnBeforeValidate` have no `Handled`: there you reject by throwing.

### Installation and upgrade (`Install`/`Upgrade`)

```csharp
public sealed class FabrikamLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context) { /* starting data per company */ }

    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "FLEET-DEFAULT-DISCOUNT-2026-10";
        if (await context.HasTagAsync(tag)) return;
        /* data migration */
        await context.SetTagAsync(tag);
    }
}
```

- One class per extension (`DF0053`), with `OnInstallAsync`, `OnInstallPerCompanyAsync`, `OnUpgradeAsync` and
  `OnUpgradePerCompanyAsync`. The platform compares the assembly version with `dotfoundry.installed_extension` when the
  environment starts and when a package is installed or uninstalled: without a row, it installs (once and once per
  company); with a lower version, it upgrades (`UpgradeContext.FromVersion`). A new company receives the per-company
  installation of all extensions (`CompanyService`, provisioner). Each method runs in its own transaction with the
  company in the context (`context.Company`; null in the per-environment steps); if it throws, the package is left
  *Failed* with the reason and on retry the companies already installed are not repeated.
- To seed data, `context.Data.Add(...)` the rows you need is enough: `IDataContext.Add` assigns the `SystemId` when
  adding (previously the interceptor did it on save and two new rows collided in EF Core because of the empty alternate
  key). Queries see what was just added without saving by hand ([data access](#data-access-hooks-and-queries)); a
  table hook that depends on rows seeded earlier needs them to have been written, so `SaveChangesAsync` is called between
  one batch and the next. The Northwind sample extensions seed their data this way (see [samples](samples.md)).
- **Upgrade tags** (`dotfoundry.upgrade_tag`) mark migrations already done: a marked migration is not repeated even if
  the upgrade is retried or the version goes back.

### Services and jobs

```csharp
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}

[Job("add-daily-mileage", Caption = "Add daily mileage", Cron = "0 3 * * *", MaxAttempts = 3, RerunDelaySeconds = 300)]   // PerCompany = true by default
[JobParameter("km", Description = "Kilometres added to each vehicle in service (100 if empty).")]
public sealed class AddDailyMileageJob : IJob
{
    public Task RunAsync(JobContext context) { /* context.Data, context.Company, context.Parameter("km") */ }
}
```

- `IExtensionStartup` registers the extension's services (`Microsoft.Extensions.DependencyInjection.Abstractions`
  is the only dependency `DotFoundry.Sdk` adds). Each environment has one container per model
  (`ExtensionServiceProvider`) and each execution of extension code (action, subscriber, job, installation step)
  opens a scope in which the platform's services are also resolved: `IDataContext`, `ICurrentUser`, `IPermissions`,
  `ITenantContext`, `ICompanyContext`, `IEventPublisher`, `IJobScheduler`, `IJobQueue`, `ILogger<T>`, `TimeProvider`. Page
  actions accept those services as parameters.
- `[Job]` + `IJob` declares a job (2026-12-03: everything goes through the environment's [job queue](job-queue.md)). With
  `Cron` (five fields, UTC) installation creates a recurring entry per company (unless `PerCompany = false`) that the
  administrator can change; `TimeoutMinutes`, `MaxAttempts`, `RerunDelaySeconds` and `Category` are the entries' initial
  values, and `[JobParameter]` declares the parameters. Once: `IJobScheduler.EnqueueAsync<TJob>(parameters,
  company)` or `ScheduleAsync` with a delay; scheduling from code: `IJobQueue`. Each execution is a transaction with the
  company set; `DF0054` for an `IJob` without the attribute, a repeated name or an invalid cron, `DF0260`–`DF0262` for
  parameters, attempts and category.
- Job robustness: what is enqueued from an action or a subscriber **is enqueued on commit** of the transaction (if it is
  rolled back, nothing is enqueued) and **runs as whoever enqueued it** or set the entry to ready, with their permissions
  (if the user no longer exists, it fails with a message); installation entries run as the system. An entry **does not
  overlap** with itself (while it is in process it is not picked up again), and neither do two of the same category.
  The timeout cancels a run that drags on and leaves it failed (`DF0386`); the remaining attempts retry it.

### Calls to external services

An extension calls an outside service (payments, a calendar, a carrier) with `IOutboundHttp`, never with its own
`HttpClient` (validation rejects it). It can call any public host without declaring it (2026-12-16):

```csharp
public sealed class Charges(IOutboundHttp http)
{
    public async Task<string> CreateAsync(StripeSetup setup, decimal amount)
    {
        using var client = http.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", setup.ApiKey);   // ApiKey: [Secret] field
        var response = await client.PostAsync("https://api.stripe.com/v1/charges", …);
        …
    }
}
```

HTTPS only, no private, loopback or cloud metadata addresses (checked on every connection, redirects included; at most
five redirects, never from HTTPS to HTTP), with maximum time and size and every call in the log; what is rejected is `OutboundRequestDeniedException` (`DF0126`). See
[security](security.md#outbound-calls-from-extensions).

`IHttpClientFactory` and typed clients work too; every client still goes through that channel, whatever handler is
configured:

```csharp
public sealed class Startup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services)
        => services.AddHttpClient<CarrierClient>(c => c.BaseAddress = new Uri("https://api.example.com/"));
}
```

### .NET APIs an extension can use

Extension code uses the .NET APIs of an allow-list ([security](security.md#extension-api-allow-list)): collections,
LINQ, text, JSON and XML over streams, dates, cryptography, `Task`/`Parallel`, `Regex` (with a 2 s default timeout),
streams and `Path` text functions, among others. Files, processes, environment variables, threads, sockets, reflection
that invokes, unsafe or native code are not available; the SDK gives the alternative (`IFileStorage`,
`ActionContext.Download`, `IOutboundHttp`, the job queue). The analyzer warns about it in the editor (`DF0121`) and
`dotnet dotfoundry check` builds and checks the extension and the libraries it brings.

### Permission sets in code

```csharp
[PermissionSet("FLEET", "Fleet management")]
public sealed class FleetPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions)
    {
        permissions.AllTables(TablePermission.All).AllPages();                            // this extension's
        permissions.Table<Customer>(TablePermission.Read).Page<CustomerList>().Page<CustomerCard>();
    }
}
```

A set also grants **indirect** permissions (2026-12-03): `permissions.Indirect<CustLedgerEntry>(TablePermission.Read |
TablePermission.Insert)` only applies inside the code that declares it with `[IndirectPermission]`:

```csharp
[IndirectPermission<CustLedgerEntry>(TablePermission.Insert | TablePermission.Read)]
[PageAction("Post", Area = ActionArea.Process)]
public async Task PostAsync(ActionContext<SalesInvoice> context, IDataContext data) { … }
```

An extension's code reads and writes with the permissions of whoever is acting plus those indirect ones (actions,
subscribers, jobs and table hooks; `[IndirectPermission]` on the class applies to all its methods and on a table to its
hooks); installation and upgrade steps can do everything. Details in [security](security.md#permissions-in-code).

When the extension is installed or upgraded, the set appears on the **Permission sets** page as a **system** set (it is
not edited or deleted by hand; a new version updates it in place) and the administrator assigns it to roles.
`AllTables`/`AllPages` cover the tables (companions too) and pages of the extension itself; a table or page that does not
exist is `DF0055`. A set created by hand with the same code is not touched (a warning is left in the log).

## Wizards (`WizardPage<T>`)

A wizard (2026-12-03, item 4.5 of the review) guides the user through steps with fields and text, and nothing is written
until the last button. The state is a row of a **virtual table without a source** (`[Table("…", Type = TableType.Virtual)]`
without `TableSource`; `DF0220`): it lives in the circuit, starts with the class's C# values (and those of `OpenNew` if
it was opened from an action) and each field is validated when leaving it, as on the card (`OnValidate`, relations,
field properties).

```csharp
[Table("crm_setup_wizard", Type = TableType.Virtual), Caption("Set up CRM")]
public class CrmSetupWizardState : TableEntity
{
    [MaxLength(20), Field("account_nos"), Caption("Account Nos."), NoSeriesCode] public string? AccountNos { get; set; }
    [Field("send_email"), Caption("Send email from the CRM")] public bool SendEmail { get; set; }
    [MaxLength(20), Field("email_account"), Caption("Email Account"), EmailAccountCode] public string? EmailAccount { get; set; }
}

[Page(UsageCategory.Tasks), Caption("Set up CRM")]
public class CrmSetupWizard : WizardPage<CrmSetupWizardState>
{
    protected override void Build(WizardBuilder<CrmSetupWizardState> wizard)
    {
        wizard.Step("Welcome", s => s.Icon(Icon.Sparkles).Text("This guide sets up the CRM."));
        wizard.Step("Numbering", s =>
        {
            s.Field(x => x.AccountNos).Help("Series that numbers new accounts.");
            s.Validate(x => string.IsNullOrEmpty(x.AccountNos) ? "Choose the series for accounts." : null);
        });
        wizard.Step("Email", s => { s.Optional().When(x => x.SendEmail); s.Field(x => x.EmailAccount); });
        wizard.FinishCaption("Save setup");
    }

    protected override async Task OnOpenAsync(CrmSetupWizardState state, WizardContext context) { /* read the current setup */ }
    protected override Task OnNextAsync(string step, CrmSetupWizardState state, WizardContext context) { /* check */ }
    protected override async Task FinishAsync(CrmSetupWizardState state, WizardContext context)
    {
        var setup = await context.Data.SetupAsync<CrmSetup>();
        setup.AccountNos = state.AccountNos;
        await context.Data.SaveChangesAsync(context.CancellationToken);
        context.Message(T("The CRM is set up."));
        context.Open<CrmSetupPage>();
    }
}
```

- **Steps** (`wizard.Step(caption, ...)`), in the order they are declared; the caption is the title (translated like
  the rest of the page's texts) and the name `OnNextAsync` receives. Each step has `Text` (paragraphs), `Field` (the same
  `FieldBuilder` as the card: `Help`, `Control`, `Range`...), `Description` and `Icon` for the indicator,
  `When(state => ...)` (if it is not met, the step is not shown and Back/Next skip it), `Optional()` ("Skip" button
  without validating) and `Validate(state => message or null)` when pressing "Next".
  `wizard.Layout(WizardOrientation.Vertical)` makes the indicator vertical (by default, horizontal up to five steps) and
  `FinishCaption` changes the "Finish" text.
- **Hooks**: `OnOpenAsync` on open, `OnNextAsync(step, ...)` when pressing "Next" after `Validate` (a
  `PlatformException` keeps the user on the step with the message) and `FinishAsync` when finishing. `OnOpenAsync` and
  `OnNextAsync` run in a transaction that **is always rolled back**: they read what they need and whatever they write
  does not remain. `FinishAsync` is the only one that writes, in its own transaction: if it throws, nothing is written
  and the user stays on the last step with the error and what they entered. `WizardContext` is an `ActionContext`:
  `Message`, `Open`, `OpenNew`, `Hyperlink`, `Download` and dialogs work as in an action; without `Open` or an address,
  finishing goes back.
- **Opening**: it has an address like a list (`/set-up-crm`), appears in `Ctrl+K` with its category and an action opens
  it with `context.Open<CrmSetupWizard>()` or, with starting values, `context.OpenNew<CrmSetupWizard>(values)`. Leaving
  with something entered asks first. The page must be runnable (`IPermissions.CanRun`); what `FinishAsync` writes goes
  through the acting user's permissions like any code.
- A wizard is not public or embedded, has no `[PageAction]` or parts, and a field appears in a single step and is never
  a system or obsolete field (`DF0221`, `DF0222`).
- **Runtime**: `DotFoundry.Runtime/Pages/WizardRunner` (`OpenAsync`, `Steps`, `NextAsync`, `FinishAsync`), the same one
  the UI (`Pages/WizardView`, a `BbStepper` with its own buttons) and the tests use.

Sample: "Set up CRM" in Northwind.Crm (and the "Setup wizard" action on *CRM Setup*); tests
`WizardsAndWorksheetsTests`, walkthrough `tests/e2e/wizard.mjs`.

## Journals (`WorksheetPage<T>`)

A journal (2026-12-03, item 4.5 of the review) is a list that is always in edit mode: the lines of a **batch** are
entered cell by cell, new ones go at the end and actions receive all the lines of the batch. What "Post" does is
written by the extension: the framework provides the batch, the lines and the totals.

```csharp
[Table("time_journal_line")]
public class TimeJournalLine : TableEntity
{
    [Key, MaxLength(20), Field("batch_name"), TableRelation<TimeJournalBatch>] public string BatchName { get; set; } = "";
    [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
    [Field("date")] public DateOnly Date { get; set; }
    [Field("hours")] public decimal Hours { get; set; }
}

[Page(UsageCategory.Tasks), Caption("Time Journal")]
public class TimeJournal : WorksheetPage<TimeJournalLine>
{
    protected override void Build(WorksheetBuilder<TimeJournalLine> sheet)
    {
        sheet.Batch<TimeJournalBatch>(l => l.BatchName, createDefault: "DEFAULT");
        sheet.Column(l => l.Date);
        sheet.Column(l => l.Hours).Total();
        sheet.NewLine(l => l.Date = DateOnly.FromDateTime(DateTime.Today));
    }

    [PageAction("Post", Promoted = true, Confirm = "Post the lines of this batch as time entries?")]
    public async Task Post(ActionContext<TimeJournalLine> context)
    {
        foreach (var line in context.Batch.ToList()) { /* one time entry per line */ context.Data.Remove(line); }
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
```

- `WorksheetBuilder<T>` is a list's `ListBuilder<T>` (`Column`, `Total`, `FilterField`, `OrderBy`, `View`,
  `FactBox`...) plus:
  - `Batch<TBatch>(line => line.Batch, createDefault)`: the batch field is part of the line's key and has
    `[TableRelation<TBatch>]`, and the batch table has a single-field key (`DF0223`). At the top, next to
    "Filters", a selector with the batches; the chosen one goes in the address as a filter on its field
    (`/time-journal?BatchName=DEFAULT`), filters the lines and fills in new ones. With `createDefault`, that batch is
    created when the journal opens if the batch table is empty (if whoever opens it can insert into it).
  - `PerUser(line => line.User)`: each user sees and creates only their own lines (fixed filter `%me` on a
    `[UserCode]` field, `DF0224` if it is not one).
  - `NewLine(line => ...)`: values of a new line, after the batch and the user.
- **On open** without a batch in the address, the journal goes to the last batch that user opened in that company
  (system table `dotfoundry.worksheet_state`) or to the first one; with no batches to choose from, it says so and does
  not open.
- **Editing**: there is no "Edit list"; cells open when clicked, "New" adds an empty line at the end (moving to the
  last page) and it is inserted when leaving it, like inline insertion. The key is filled by the batch, the user, an
  `[AutoIncrement]` or an editable column (`DF0224` if a field is left unfilled). A journal does not open a card and is
  not over a virtual table or a query (`DF0224`).
- **Actions**: the lines being edited are written before running. `ActionContext<T>.Batch` is the tracked query of
  all the lines of the open batch (and of the user, with `PerUser`), whether or not there is a selection, and `BatchKey`
  the batch; outside a journal, `Batch` is empty and `BatchKey` is null. `Selected` is still the selection.
- **Runtime**: `DotFoundry.Runtime/Pages/WorksheetService` (`BatchesAsync`, `Filters`, `Prepare`, `LastBatchAsync`,
  `RememberAsync`) and `ActionTarget.Batch`/`BatchKey` of `PageActionRunner`; the UI is `ListView` in journal mode.

Sample: "Time Journal" and "Time Journal Batches" in Northwind.Projects 1.2 ("Post" creates time entries); tests
`WizardsAndWorksheetsTests`, walkthrough `tests/e2e/worksheet.mjs`.

## Diagrams (`DiagramPage<T>`)

A diagram page (2026-10-10) draws the rows of a table as nodes and the relations between them as
arrows, with [Z.Blazor.Diagrams](https://github.com/Blazor-Diagrams/Blazor.Diagrams) (MIT) as the canvas engine. It is
declared like any other page: the extension only references `DotFoundry.Sdk`, and the node is rendered with Blueprint
components (`BbItem` with icon, title, subtitle, badges and the chosen fields; a link's label is a
`BbBadge`). Everything that is shown and everything the user can do is declared in `Build` (2026-10-11): what each node
shows and with which shape, how arrows are drawn, how nodes are placed and with how much space, zoom and permissions.

```csharp
[Page(UsageCategory.Lists), Caption("Customer Network")]
public class CustomerNetworkDiagram : DiagramPage<Customer>
{
    protected override void Build(DiagramBuilder<Customer> diagram)
    {
        // The node
        diagram.Title(c => c.Name);                                   // required: the node's text
        diagram.Subtitle(c => c.No);                                  // small, below the title
        diagram.Icon(Icon.Building2);
        diagram.Badge(c => c.Status);                                 // badge in the header, with the value's [Style]
        diagram.Accent(c => c.Status);                                // stripe and icon in the color of the value's [Style]
        diagram.Field(c => c.Kind);                                   // node lines, always read-only
        diagram.Field(c => c.Balance).Format("N2");
        diagram.NodeSize(DiagramNodeSize.Medium);                     // Compact (12 rem) | Medium (16 rem) | Wide (20 rem)
        diagram.NodeShape(DiagramNodeShape.Card);                     // Card | Rounded | Plain

        // The arrows
        diagram.Links<CustomerLink>(l => l.FromNo, l => l.ToNo)       // one arrow per row of the link table
            .Label<CustomerLink, CustomerLinkKind>(l => l.Kind)       // label on the arrow
            .Style<CustomerLink, CustomerLinkKind>(l => l.Kind)       // arrow color from the value's [Style]
            .Line(DiagramLine.Orthogonal)                             // Orthogonal | Straight | Curved
            .Arrows(DiagramArrows.Forward)                            // None | Forward | Both  (Directed(false) = None)
            .Width(2)                                                 // stroke width, from 1 to 6
            .Labels(true)                                             // false: no label even if there is a Label
            .CardPage<CustomerLinkCard>();                            // double-clicking the arrow opens its card
        diagram.CardPage<CustomerCard>();                             // double-clicking the node navigates to its card
        diagram.OrderBy(c => c.No);

        // Placement and the canvas
        diagram.Arrangement(DiagramArrangement.Layered);              // Layered (by links) | Grid
        diagram.Direction(DiagramDirection.LeftToRight);              // LeftToRight | TopToBottom (an org chart)
        diagram.Spacing(betweenNodes: 56, betweenLayers: 160);        // pixels without zoom (the default values)
        diagram.Margin(64);                                           // around the whole set when fitting
        diagram.Zoom(DiagramZoom.Fit, min: 0.2, max: 2);              // Fit (fit to view, without enlarging) | Natural (100 %)
        diagram.MaxNodes(100);                                        // 200 by default, 1000 at most

        // What the user can do
        diagram.Movable();                                            // drag nodes (saved); false: fixed and no "Arrange"
        diagram.Zoomable();                                           // false: fixed zoom
        diagram.MultiSelect();                                        // false: one node at a time, no selection box
        diagram.Editable(create: true, delete: true);                 // create links by dragging and delete the selected one
        diagram.FactBox<CustomerDetailsFactBox>();
    }
}
```

- **Nodes**: the table's rows, with `Where(...)` as fixed filters and `OrderBy(...)`. At most `MaxNodes` are loaded
  (the header says how many are left out). `Key(...)` is the field links use to point to the node; if the table
  has a single business key it does not need to be declared. `Title` is required; `Subtitle`, `Badge` (as many as you
  want) and `Field` are optional. `Accent` colors the left stripe and the icon according to the value's `FieldStyle`: the
  enum member's `[Style]`, or favorable/subordinate for a boolean; the colors are the theme variables
  (primary, success, warning, danger, info), so they follow dark mode.
- **Links**: `Links<TLink>(from, to)` over a link table whose two fields have the type of the node key
  (normally they carry `[TableRelation]`), or `Parent(c => c.ParentNo)` for a tree over the table itself. `Line`,
  `Arrows`, `Width`, `Labels` and `Style` (color from the `FieldStyle` of the value of a field of the link row) decide the
  arrow's look; with nothing declared, right-angled, with a head at the target, width 2, label and the theme's muted
  color.
- **Positions**: on load, nodes are placed in layers following the arrows (`Layered`, topological order; cycles
  are cut; layers are centered on each other) or in a grid (`Grid`), in the `Direction` direction and with the `Spacing`
  separation (the size assumed for each node comes from `NodeSize` and how many lines it shows). Dragging a node
  saves its position per company in the system table `dotfoundry.diagram_layout` (diagram, node, x, y) and it is
  respected on later loads; **Arrange** forgets the saved positions and places the nodes again. **Fit** frames all
  nodes with the declared `Margin`, without enlarging beyond the natural size (`Zoom(Natural)` opens at 100 %, centered).
- **Selection and actions**: a click selects (Shift for several; the selection box by dragging over the background,
  except with `MultiSelect(false)`) and FactBoxes follow the current node; the page's `[PageAction]`s run on
  the selected nodes, as in a list. **Open** and double-click navigate to the card (back returns to the diagram).
- **Editable**: with a link table, `Editable(create: true)` and insert permission on it, the selected node shows a
  handle on its right; dragging it to another node inserts a row (the link table's `OnInsert` can reject it, for example
  a link to itself). With `Editable(delete: true)` and delete permission, **Delete link** or the Delete key deletes the
  row of the selected link. `Editable()` is both. Nodes are never deleted from the diagram: that is done from their
  card or list. `Movable(false)` keeps the nodes fixed.
- **Filters in the address** (2026-10-19): like a list, `/customer-network?No=C0001|C0002` draws only those nodes (and
  the arrows between them), added to the diagram's `Where`s. That is how the diagram of a single record is shown: an
  action opens it with `context.OpenFiltered<TDiagram>(...)` (for example, the flow of a single document).
- **Permissions**: nodes require reading the table; without read access to the link table the diagram has no arrows;
  without insert, no handle; without delete, no **Delete link**.
- **Validation** (`MetadataCompiler`): `DF0060` the title, subtitle, a badge, a field, the color field or a
  filter is not a field of the table, or there is no key to link with; `DF0061` the link table is not installed,
  its source/target fields (or the parent field) do not have the key's type, or the label or color field are not
  its fields.

It is the only non-Blueprint stylesheet the application loads: `_content/Z.Blazor.Diagrams/style.min.css` is the
canvas's structural one (positioning of layers, nodes and links, without colors or typography) and is needed for the
diagram to work; its default theme (`default.styles.css`) is not loaded. Next to its `script.min.js`,
`_content/DotFoundry.UI/js/diagrams.js` is loaded, a patch of a few lines over its size observers (it catches the error
of the .NET call when the node has already been removed, which the library lets escape to the console). Colors of
arrows, stripes and selection come from the theme variables (`--primary`, `--alert-success`, `--alert-warning`,
`--destructive`, `--alert-info`, `--muted-foreground`), so dark mode just works.

## Calendar, kanban and Gantt

Three more page types (2026-10-15, item 5 of the SaaS plan) that draw a table's rows without writing Razor, with
Blueprint components: `CalendarPage<T>` (the Scheduler), `KanbanPage<T>` (connected Sortable lists) and
`GanttPage<T>` (the Gantt). They are declared like the diagram and share the basics of `PlanningBuilder`:

| Method | What it does |
| --- | --- |
| `Title(x => x.Field)` | Required: the text of each appointment, card or task |
| `Field(...)` | Fields shown with the title (read-only, with their control; returns the `FieldBuilder`) |
| `Color(x => x.State)` | Color from the value's `FieldStyle` (the enum member's `[Style]`; for a boolean, favorable if true) |
| `Where(field, "filter")` / `Where(field, operator, value)` | Fixed filters (those in the address are added) |
| `OrderBy(...)`, `MaxRows(n)` | Order and maximum rows (200 by default, 1000 at most); they are not paged |
| `Editable(false)` | Read-only: nothing is dragged; the card still opens |
| `CardPage<TCard>()`, `FactBox<TPart>()` | The card for "Open" and double-click (by default, the table's first) and FactBoxes that follow the selection |

Dragging **saves like the card**: `PlanningService.ChangeAsync` reads the row with its version, validates each field
that changes (`OnValidate`, `OnValidateAsync` with `IDataContext` and the `OnAfterValidate` subscribers) and saves it with
`OnModify`/`OnBeforeModify`. If something rejects it, the row does not change, the view goes back to how it was and the
error is shown at the top. Permission to modify the table (without it, everything is read-only) and to run the page are
required.

### Calendar

```csharp
[Page(UsageCategory.Tasks), Caption("Booking Calendar")]
public class BookingCalendar : CalendarPage<Booking>
{
    protected override void Build(CalendarBuilder<Booking> calendar)
    {
        calendar.Start(b => b.Date, b => b.StartTime).End(b => b.EndTime);  // day and time separate; or Start(b => b.StartsAt)
        calendar.Title(b => b.CustomerName).Color(b => b.Status).Resource(b => b.ResourceCode);
        calendar.Field(b => b.ServiceName);
        calendar.Where(b => b.Status, Booking.ActiveFilter);
        calendar.View(CalendarView.Week).Hours(7, 21).Slots(15);           // Day | Week | WorkWeek | Month
        calendar.CardPage<BookingCard>();
    }
}
```

- **Start**: a `DateTime`, `DateTimeOffset` or `DateOnly` (an all-day appointment), or a `DateOnly` and a `TimeOnly` with
  `Start(day, time)`. **End**: `End(...)` of the same type (a `TimeOnly` if the time is separate; a `DateOnly` counts the
  whole day) or `Duration(x => x.Minutes)` on an `int`; with neither, a slot. Times are UTC, as the platform stores
  them.
- **Resource** (optional): one lane per resource with its filter. They come from the related table (with its
  `DisplayField`) if the field has `[TableRelation]`, from the members if it is an enum, or from the appointments' values.
- **Dragging** an appointment moves it to another time, day or resource; **stretching it** changes the end (or the
  duration). Double-click opens the Scheduler's editor with the appointment, "Open card" and, if it can be edited, title,
  times and resource; **Delete** deletes it (with delete permission). On an empty slot, the editor offers "Open new
  card": the new card with the day, time and resource set (`?Date=…&StartTime=…`); "New" in the bar opens the empty card.
- The appointments of what is visible are read (the day, the week from Monday to Sunday or the six weeks of the month).
- `DF0089`: the title, a field, the color, a filter or the resource are not fields of the table, the start is not a
  date, the end does not have the start's type or the duration is not `int`.

### Kanban

```csharp
[Page(UsageCategory.Tasks), Caption("Task Board")]
public class TaskBoard : KanbanPage<ProjectTask>
{
    protected override void Build(KanbanBuilder<ProjectTask> board)
    {
        board.Column(t => t.State).Order(t => t.BoardOrder).Limit(TaskState.Review, 5);
        board.Title(t => t.Title).Subtitle(t => t.ProjectName);
        board.Field(t => t.Assignee);
        board.Badge(t => t.Priority);                                   // badge on the right of the card
        board.Color(t => t.Priority);
        board.CardPage<TaskCard>();
    }
}
```

- **Columns**: the enum members (with their `[Caption]` and the color of their `[Style]`) or the rows of the related
  table if the field has `[TableRelation]`; `Columns(TaskState.ToDo, TaskState.Done)` chooses which ones and in what
  order. Each column reads at most `MaxRows` cards and shows the total.
- **Dropping** a card in another column validates and saves that field; `Limit(column, n)` rejects the one that would
  fill the column (the header shows `total / limit` and turns red when reached).
- **Order** (optional): an `int` field; with it, dragging within the column reorders and the target column is
  renumbered 10, 20, 30... Without it, cards follow the page's `OrderBy` and are not reordered by hand.
- Click selects (FactBoxes, page actions), double-click opens the card.
- `DF0090`: the column is not an enum and has no `[TableRelation]`, or it is calculated; a column or a limit are not
  values of the enum; the order is not `int`.

### Gantt

```csharp
[Page(UsageCategory.ReportsAndAnalysis), Caption("Project Plan")]
public class ProjectGantt : GanttPage<ProjectTask>
{
    protected override void Build(GanttBuilder<ProjectTask> gantt)
    {
        gantt.Start(t => t.StartDate).End(t => t.DueDate).Progress(t => t.PercentComplete);
        gantt.Title(t => t.Title).Color(t => t.State);
        gantt.Field(t => t.Assignee);                                   // one more column in the task list
        gantt.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo);
        gantt.Scale(GanttScale.Week).Editable(dates: true, links: true);
        gantt.CardPage<TaskCard>();
    }
}
```

- **Bars**: from `Start` to `End` (dates of the same type; a `DateOnly` end counts the whole day). With only one of the
  two, a milestone; with neither, the row is not shown. `Progress` is a percentage (0–100) in a numeric field.
- **Tree**: `Parent(x => x.Parent)` on the task key. **Dependencies**: `Links<TLink>(source, target)` over
  a link table whose fields have the key's type (`Key(...)` or the single-field business key).
- **Dragging** a bar moves it; its edges change start or end; the diamond, the progress. `Editable(dates, links)`:
  with `links`, dragging from one bar to another inserts the dependency (its `OnInsert` and subscribers can
  reject it) and a selected arrow is deleted with **Delete dependency** (with insert and delete permissions on the
  link table).
- The Gantt toolbar changes the scale (hour to year; `Scale` is the initial one: Day, Week, Month or Quarter) and
  collapses the tree; the today line and shaded weekends are enabled.
- `DF0091`: start and end are not dates of the same type, progress is not numeric, there is a parent or dependencies
  without a key to link with, or the parent or the dependency table's fields do not have the key's type.

All three have a list address (`/booking-calendar`, `/task-board`) with the filters in the query string, appear in
Ctrl+K with their usage category and accept `[PageAction]` (on the selected row), also from an `[ExtendsPage]`. There are
no swimlanes in the kanban and no recurring appointments in the calendar. Samples in Bookings, CRM and Projects;
walkthrough `tests/e2e/planning.mjs`.
