# Parts, FactBoxes and composite pages

**English** · [Español](../es/sdk/parts.md)

A page can place other pages inside it:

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
  text box with the filter syntax (see [Filters](lists.md#filters)).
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

## Composite pages: zones and named elements

The layout of a list or a card is a **tree of named elements** spread over three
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
