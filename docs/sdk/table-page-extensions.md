# Extending other extensions

**English** · [Español](../es/sdk/table-page-extensions.md)

An extension can be built on top of another without touching it: it adds fields to the other's tables, places them
on its pages, adds actions and reacts to its events ([Events](events.md)). The other extension is declared as a
dependency (`Dependencies` in `[assembly: Extension]`, [Create an extension](create-extension.md#dependencies-and-versions))
and referenced by the project with `PrivateAssets="all"`. The complete sample is `tests/Fixtures/Fabrikam.Vehicles`, which extends `Customer` from `tests/Fixtures/Acme.Customers`; its browser walkthrough is `tests/e2e/extensibility.mjs`. Its metadata errors are `DF0050` to `DF0055`.

## Table extensions

```csharp
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>, IValidations<CustomerFleet>
{
    [Field("fleet_discount"), Caption("Fleet Discount %")]
    public decimal FleetDiscount { get; set; }

    [MaxLength(60), Field("fleet_manager"), Caption("Fleet Manager")]
    public string? FleetManager { get; set; }

    public static void Validations(ValidationBuilder<CustomerFleet> v)
    {
        v.RuleFor(x => x.FleetDiscount).InclusiveBetween(0m, 50m);          // as in a table
        v.Base<Customer>().RuleFor(c => c.Email).NotEmpty();                 // adds a rule to a field of the table
    }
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
  object, are unique in the environment too (`DF0006`; see [Physical names](../data.md#physical-names)).
- An extension field is identified in filters and sorting by its **key** `Extension.Property`
  (`FieldMetadata.Key`: `CustomerFleet.FleetDiscount`); the table's own fields are still `Property`.
  `TableMetadata.AllFields` iterates over its own and those of all extensions; `FindField(key)` and `Field(PropertyInfo)`
  find any of them. An extension field is only calculated and filtered if the acting user can read the companion table.
- Rules (`DF0050`): the class derives from `TableExtension<T>` and carries `[ExtendsTable<T>]` with the same `T`;
  `T` is an installed table and not another extension; two extensions of the same table do not share a class name.
- **Relations and calculated fields**: a table extension declares `[TableRelation]`, FlowFields and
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

## Page extensions with layout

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
  `Help`, `ToolTip`, `Placeholder`, `Range`, `Mask`, `Importance`, `FullWidth`, `Style`, `Style<T>(row => ...)`), validated the same
  way (`DF0040`, `DF0041`); for example `page.AddColumn<AccountSupport>(s => s.Tier).After<Account>(a => a.Type).Control(FieldControl.Badge)`.
- Extensions are merged when compiling the model, in dependency order; the resulting page is what the UI, permissions
  and actions see. `DF0051` errors: a field that is not from the table or its extensions, an anchor or group the page
  does not show, a column on a card, a repeated field, a `PageExtension<T>` of a table different from the page's, `First()`
  together with `After`/`Before`.
- `First()` puts the added column or field at the start instead of the end: `page.AddColumn<CustomerFleet>(f => f.FleetDiscount).First()`
  is the first column of the list; on a card, the first field of its group (`InGroup`, or the first group).

**Anchors**: an extension places elements next to any named element of the page (see
[Composite pages](parts.md#composite-pages-zones-and-named-elements)), including those of another extension already merged,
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
- A list's columns are anchors too, by their name (the property name, or `.Name("…")`): `AddAfter("CreditLimit", c => c.Field(x => x.Email))`
  adds a column after that one, and `AddFirst`/`AddLast` with the table's name (`PageZones.Repeater`, unless the page
  gave it another) put it at the start or end of the columns.
- An anchor the page does not have is `DF0023`; the rest is validated as on the page itself (`DF0022`, `DF0024`, `DF0025`).

**Moving and changing what the page already has**:

```csharp
page.Move("Statistics").After("General");                                      // a group, part, row, tabs or tab
page.Move<Customer>(c => c.Phone).Before<Customer>(c => c.Email);              // a field, also into another group
page.MoveFirst(PageZones.Repeater, "Balance", "CreditLimit");                  // columns at the start of the list
page.MoveLast("Communication", "Phone", "Email");                              // several, in that order
page.Modify<Customer>(c => c.CreditLimit, m => m.ReadOnly().Importance(Importance.Promoted).Width(140).Help("Approved by finance"));
page.Modify("Balance", m => m.Visible(false));                                 // also a list column
```

- `Move(name)` or `Move<T>(x => x.Field)` followed by `After`, `Before`, `First` or `Last` moves one element;
  `MoveAfter`, `MoveBefore`, `MoveFirst` and `MoveLast` move several by name, keeping their order. The element keeps its
  name, so it is still an anchor and personalization keeps it. Moves are applied after the elements the extension adds
  and before its `Modify`.
- An element goes next to another element or into a container (a zone, a row, tabs or a tab); a field, next to another
  field or into a group; a column, next to another column or to the start or end of the table.
- `Modify` selects the element by name or, for a field or a column, by property (`Modify<T>(x => x.Field, …)`). Besides
  `Caption`, `Visible`, `Collapsed` and `Span`, a field or column takes `ReadOnly` (or `ReadOnly(false)` to make it
  editable again; the table's rules and permissions still apply), `Importance`, `Width`, `Help` and `ToolTip`.
- A list column hidden with `Visible(false)` disappears from the page (list, Excel export, *Customize*), but extensions
  merged after it can still use it as an anchor.
- `DF0027`: a `Move` that does not say where, that moves the same element twice, next to or into itself, or a field
  between a group and the list's columns. `DF0028`: `ReadOnly`, `Importance`, `Width`, `Help` or `ToolTip` on something that is not
  a field. A place that does not fit is `DF0024`, as when adding.
