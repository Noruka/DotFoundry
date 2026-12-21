# SDK overview

**English** · [Español](es/sdk-overview.md)

`DotFoundry.Sdk` is the only package an extension references. Everything an extension can declare (tables, pages,
actions, reports, jobs, permission sets…) is an attribute, a base class or an interface in that package, and everything
it can call at run time (data, the current user, dialogs, email, jobs…) is a contract the platform implements. This page
is a map of the SDK: each section says what a building block is for, shows the smallest useful example and links to the
page that covers it in depth. To build something step by step, follow [Getting started](getting-started.md); for every
member of every type, see the [API reference](https://noruka.github.io/DotFoundry/api/index.html).

## SDK pages

Each feature of the SDK has its own page, with what it is for, a minimal example, its options and the error codes that go with it:

| Area | Page | What it covers |
| --- | --- | --- |
| Extension project | [Create an extension](sdk/create-extension.md) | Project, wizard, layout, dependencies and versions |
|  | [Install and upgrade](sdk/install-upgrade.md) | Upload, validation, install, uninstall; install and upgrade code |
|  | [Breaking changes between versions](sdk/breaking-changes.md) | `check` against the last published version, what breaks, versions, removing a table or a field |
| Data | [Tables](sdk/tables.md) | `TableEntity`, `[Table]` options, keys, setup tables, number series, auto-increment |
|  | [Fields and validation](sdk/fields.md) | Field types, names, rules (`[MaxLength]`, `[NotBlank]`…), `TestField`, user fields |
|  | [Validation rules](sdk/validations.md) | Per-field rules and change reactions (`IValidations`, `RuleFor`, `OnChange`), page rules, `CheckAsync` |
|  | [Extensible enums](sdk/enums.md) | `ExtensibleEnum<T>`, values added by other extensions, behavior per value |
|  | [Relations between tables](sdk/relations.md) | `[TableRelation<T>]`, conditional relations with LINQ, renaming records |
|  | [Calculated fields (FlowFields)](sdk/flowfields.md) | Sums, counts and lookups over another table, FlowFilters |
|  | [Computed fields](sdk/computed-fields.md) | Values calculated from the row, in SQL or in memory |
|  | [Data access](sdk/data-access.md) | `IDataContext`, LINQ, table hooks, previous values, locks, commits |
|  | [Attachments and media fields](sdk/files.md) | Attachments, `[Media]` fields, preview, `IFileStorage` |
|  | [Change log](sdk/change-log.md) | What is logged, excluding tables and fields, reading the history |
|  | [Virtual and metadata tables](sdk/virtual-tables.md) | `TableSource<T>`, metadata tables, page inspection |
|  | [Temporary tables](sdk/temporary-tables.md) | `TemporaryTable<T>`: rows in memory, keys, LINQ, picking from them in a dialog |
| Pages | [Pages: addresses, navigation and saving](sdk/pages.md) | Page types, `[Page]` options, addresses, saving, inline insertion |
|  | [Lists: filters, views, totals and search](sdk/lists.md) | Filter syntax, views, totals, search, drill-down and lookup |
|  | [Parts, FactBoxes and composite pages](sdk/parts.md) | `ListPartPage`, `FactBoxPage`, filter pane, zones and named elements |
|  | [Dynamic pages: Visible, Editable and variables](sdk/dynamic-pages.md) | `Visible`, `Editable`, page variables, page triggers |
|  | [Actions](sdk/actions.md) | `[PageAction]`, scope, transaction, permissions, keyboard shortcuts, actions that ask for data |
|  | [Progress windows](sdk/progress-windows.md) | `OpenProgress`: steps, text and *Cancel* during a long process |
|  | [Role Centers and widgets](sdk/role-centers.md) | Cues, charts, lists, links and value widgets; profiles; periods |
|  | [Wizards and journals](sdk/wizards-journals.md) | `WizardPage<T>`, `WorksheetPage<T>` |
|  | [Diagrams, calendar, kanban and Gantt](sdk/diagrams-planning.md) | `DiagramPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>` |
|  | [Public and embedded pages](sdk/public-embedded-pages.md) | Pages without a session; pages inside another application |
|  | [Icons, usage categories and personalization](sdk/icons-personalization.md) | `Icon.X`, extension icons, usage categories, personalization, favorites |
| Logic and integration | [Events](sdk/events.md) | Table events, `OnBeforeValidate`, action events, integration events, `HandledEvent`, isolated subscribers |
|  | [Errors and protected work](sdk/protected-work-errors.md) | `UserError` with record, field and fixes, collecting errors, `TryRunAsync`, `NoCommit` |
|  | [Notifications](sdk/notifications.md) | Page notices with buttons (`Notify`, `INotificationHandler`), messages to a user's inbox (`INotifications`) |
|  | [Extending other extensions](sdk/table-page-extensions.md) | `TableExtension<T>`, `PageExtension<T>`, anchors |
|  | [API pages](sdk/api-pages.md) | `ApiPage<T>`: publishing a table over OData v4 |
|  | [Services and background jobs](sdk/services-jobs.md) | `IExtensionStartup`, injected services, `[Job]` and `IJob` |
|  | [External calls and allowed .NET APIs](sdk/http-and-apis.md) | `IOutboundHttp`, typed clients, the .NET allow-list |
|  | [Permission sets in code](sdk/permissions.md) | `[PermissionSet]`, indirect permissions |
|  | [Excel and copy company](sdk/excel-copy-company.md) | Export and import lists, `IExcelExport`, copy company |

Other guides for extension developers: [Controls and layouts](components.md), [Dialogs and page triggers](dialogs-triggers.md), [Queries](queries.md), [Reports](reports.md), [Outgoing email](email.md), [File storage](file-storage.md), [Job queue](job-queue.md), [Languages and regional formats](languages.md), [Extension testing](extension-testing.md), [Publishing to a sandbox](developer-publish.md), [Debugging extensions](debugging.md), [Telemetry](telemetry.md), [Calling API pages](api.md), [MCP server](mcp.md) and [Error codes](errors.md).

## How an extension works

- **Declarative model.** At startup and on every install, the platform's metadata compiler reads the extension's
  assembly and builds a model of its tables, pages, actions and the rest. Mistakes are reported as `DFxxxx` codes, also
  by the Roslyn analyzer inside `DotFoundry.Sdk` while you type ([Error codes](errors.md)).
- **Physical names.** Tables and fields are identified by their PostgreSQL names, never by numbers: the C# names in
  snake_case (`CreditLimit` → `credit_limit`), or another one given with `[Table("…")]`/`[Field("…")]`. Each extension
  has its own schema, derived from its id, and object class names are unique in an environment, so each extension
  prefixes its own ([Physical names](data.md#physical-names)).
- **Schema without migrations.** The platform creates and widens tables, columns, indexes and foreign keys when the
  extension is installed. Destructive changes are refused and go through `[Obsoleted]` and an upgrade step
  ([Data and schema](data.md)).
- **Generated UI.** Pages describe their content; the platform renders them with Blazor Blueprint, with the action bar,
  filters, search, paging, automatic saving and an address per page. Extensions never write Razor or CSS
  ([UI](ui.md)).
- **One transaction per operation.** Every action, API request, job or event handler runs in a unit of work: it commits
  when it ends without an exception and rolls back otherwise ([Runtime](runtime.md)).
- **Trusted code with limits.** Extension code runs in its own `AssemblyLoadContext`, with the permissions of the user
  who is acting, and the validator refuses APIs outside an allow-list ([Security](security.md)).
- **Typed attributes.** An attribute that names another type takes it as a generic argument, so the C# compiler checks
  it: `[ExtendsTable<Customer>]`, `[TableRelation<Customer>]`, `[EventSubscriber<Customer>(TableEvent.OnAfterInsert)]`,
  `[ExtendsPage<CustomerCard>]`, `[PageReport<CustomerStatement>]`, `[Page<FleetCategory>]`,
  `[Report<FleetCategory>("vehicle-usage")]`, `[NumberSeries<CrmSetup>(nameof(CrmSetup.AccountNos))]`,
  `[IndirectPermission<Ledger>(TablePermission.Insert)]`, `[ExtendsEnum<ShipmentMethod>]`, `[Implements<IShipping>]` and
  `[Implementation<DroneShipping>]`. Only named properties that hold a type keep `typeof` (`DrillDownPage`, `LookupPage`,
  `Default`, `UnknownValue`), because C# has no generic properties.

| Namespace | What it holds |
| --- | --- |
| `DotFoundry.Extensions` | Extension identity, dependencies, install and upgrade, startup services, current user, company and environment |
| `DotFoundry.Tables` | Tables, fields and their rules, relations, calculated and computed fields, enums, setup tables, number series, data access |
| `DotFoundry.Pages` | Lists, cards, parts, FactBoxes, API pages, wizards, journals, planning boards, diagrams, Role Centers, widgets, actions and page triggers |
| `DotFoundry.Events` | Table events, action events and integration events between extensions |
| `DotFoundry.Queries` | Declarative queries with joins, grouping and totals |
| `DotFoundry.Reports` | Reports with a dataset and PDF and Excel layouts |
| `DotFoundry.Jobs` | Background jobs and the job queue |
| `DotFoundry.Security` | Permission sets, indirect permissions, permission checks and the user directory |
| `DotFoundry.Dialogs` | Questions to the user in the middle of the code, lookups and modal cards, page notices |
| `DotFoundry.Notifications` | Page notices with buttons and messages to a user's inbox |
| `DotFoundry.Email` | Outgoing email through the environment's mailboxes |
| `DotFoundry.Files` | File storage and Excel export |
| `DotFoundry.Telemetry` | The extension's own telemetry events (`ITelemetry<T>`) |
| `DotFoundry.Http` | Outbound HTTP to any public host |
| `DotFoundry.Globalization` | `T("…")` and translation catalogs |
| `DotFoundry.Linq` | Async LINQ operators over the platform's queries |
| `DotFoundry.Metadata` | The environment's model as metadata tables: tables, fields, pages, actions, enums, reports, queries, permission sets and extensions |

## Extension identity and lifecycle

```csharp
[assembly: Extension("contoso.rentals", Name = "Contoso Rentals", Dependencies = ["contoso.crm>=1.0"])]

public sealed class RentalsLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context) { /* seed data per company */ }
    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context) { /* migrate data, once per tag */ }
}

public sealed class RentalsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IPricing, Pricing>();
}
```

- The id in `[assembly: Extension]` is the NuGet package id; the version is the assembly version.
- `ExtensionLifecycle` runs install and upgrade steps once per environment and once per company; upgrade tags make data
  migrations run only once ([Installation and upgrade](sdk/install-upgrade.md#install-and-upgrade-code)).
- `IExtensionStartup` registers the extension's services. Actions, event subscribers, jobs and lifecycle steps receive
  them, and the platform's (`IDataContext`, `ICurrentUser`, `ICompanyContext`, `IEventPublisher`, `IJobScheduler`,
  `ILogger<T>`, `ITelemetry<T>`, `TimeProvider`…), by injection ([Services and jobs](sdk/services-jobs.md)).
- Dependencies and their minimum versions are checked on install
  ([Dependencies and versions](sdk/create-extension.md#dependencies-and-versions)).

## Tables and fields

```csharp
public class Equipment : TableEntity, IValidations<Equipment>
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100), NotBlank]
    public string Description { get; set; } = string.Empty;

    [MinValue(0), DecimalPlaces(0, 2)]
    public decimal DailyRate { get; set; }

    public static void Validations(ValidationBuilder<Equipment> v)
        => v.RuleFor(x => x.DailyRate).LessThanOrEqualTo(10_000m);   // rules and reactions per field
}
```

- A table inherits from `TableEntity`; its public properties are its fields, captioned with the name split into words
  unless `[Caption]` says otherwise ("Daily Rate"). The .NET type picks the column type and the
  default control. Tables are per company unless `DataPerCompany = false`.
- **Field rules**: `[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]`, `[Secret]`
  (encrypted), `[Index]`/`[Unique]` ([Field properties](sdk/fields.md#field-properties)).
- **Hooks**: `OnInsert`, `OnModify`, `OnDelete`, `OnRename` and their `…Async(IDataContext, …)` versions;
  `TestField` and `FieldValidationException` for errors ([Data access](sdk/data-access.md)).
- **Validation rules** per field and reactions when a field changes, on the table, its extensions and its pages
  (`IValidations<T>`, `RuleFor`, `OnChange`, [Validation rules](sdk/validations.md)).
- **Auto-increment keys** with `[AutoIncrement]` ([Auto-increment fields](sdk/tables.md#auto-increment-fields-autoincrement)).
- **Setup tables** (`SetupTable`, one row per company) and **number series** (`[NumberSeries]`, `INumberSeries`)
  ([Setup and number series](sdk/tables.md#setup-and-number-series)).
- **Files**: `[Media]` fields and attachments on any row, stored in the environment's database, a folder, S3 or a store
  an extension adds with `FileStoreHandler<TSettings>` ([Files](sdk/files.md),
  [File storage](file-storage.md)).
- **Change log**: every change is recorded unless the table or field has `[NoChangeLog]`
  ([Change log](sdk/change-log.md)).
- **Virtual tables** (`TableType.Virtual`) with a `TableSource<T>` that reads from anywhere
  ([Virtual tables and sources](sdk/virtual-tables.md#virtual-tables-and-sources)).
- **Removing things**: `[Obsoleted]` marks a field or table on its way out ([Data and schema](data.md)).

## Relations, calculated and computed fields

```csharp
[TableRelation<Equipment>(DisplayField = nameof(Equipment.Description))]
public string EquipmentNo { get; set; } = string.Empty;

[Computed]
public decimal Revenue { get; private set; }             // with IComputedFields<T>: c.Field(x => x.Revenue).Sum<Rental>(r => r.Amount, (x, r) => r.EquipmentNo == x.No)

[Computed, Caption("Available Credit")]
public decimal AvailableCredit { get; private set; }     // with IComputedFields<T>: c.Field(x => x.AvailableCredit).Sql(x => x.CreditLimit - x.Balance)
```

- `[TableRelation]` creates a foreign key, a searchable dropdown and drill-down; it can point to any field, and
  `ITableRelations<T>` declares filtered or conditional relations with typed expressions; renaming a key updates the rows
  that point to it
  ([Relations between tables](sdk/relations.md)).
- FlowFields (`Sum`, `Count`, `Average`, `Min`, `Max`, `Exist`, `Lookup` in `IComputedFields<T>`) are calculated in SQL in the same query that
  reads the rows ([Calculated fields](sdk/flowfields.md)).
- `[Computed]` fields are C# expressions translated to SQL, or values calculated in memory, sync or async
  ([Computed fields](sdk/computed-fields.md)).
- Search, drill-down and lookup work on every list and relation
  ([Search, drill-down and lookup](sdk/lists.md#search-drill-down-and-lookup)).

## Enums

A C# `enum` works as a field type; `[Style]` colors its values and `[Flags]` enums become multi-selects. When other
extensions must be able to add values, use `ExtensibleEnum<T>`, optionally with an interface each value implements
([Extensible enums](sdk/enums.md)).

## Data access

```csharp
public async Task CloseAsync(IDataContext data, CancellationToken ct)
{
    var open = await data.Query<Rental>().Where(r => !r.Returned && r.StartDate < cutoff).ToListAsync(ct);
    foreach (var rental in open)
        rental.Returned = true;
}   // saved and committed when the operation ends
```

- `IDataContext` is EF Core and LINQ: `Query<T>()`, `GetAsync`, `FindAsync`, `Add`, `Remove`, `SetupAsync<T>()`, and
  `Query<TRow>()` for declarative queries. There is no separate record API; `ToListAsync` and the other async operators
  come from `DotFoundry.Linq`.
- Queries see changes that are not saved yet. Locks (`LockTable`, `QueryLocking`) and committing midway are in
  [Locks and committing midway](sdk/data-access.md#locks-and-committing-midway).
- Work that may fail without failing its caller runs with `TryRunAsync`, and an action can report every error at once
  with buttons to fix them ([Errors and protected work](sdk/protected-work-errors.md)).
- Reads and writes are checked against the acting user's permissions.
- The environment's model (its tables, fields, pages, actions, enums, reports, queries, permission sets and extensions)
  is read the same way, from the metadata tables of `DotFoundry.Metadata`: `data.Query<ExtensionInformation>()`. See
  [Metadata tables](sdk/virtual-tables.md#metadata-tables).

## Pages

| Page | Base class | For |
| --- | --- | --- |
| List | `ListPage<T>` | Browsing, filtering and acting on many rows |
| Card | `CardPage<T>` | One row with groups, tabs and parts |
| List part | `ListPartPage<T>` | Lines inside a card or a list (document lines, related rows) |
| FactBox | `FactBoxPage<T>` | A summary next to a list or card |
| Setup | `SetupPage<T>` | The single row of a setup table |
| API | `ApiPage<T>` | An OData v4 endpoint ([API pages](sdk/api-pages.md)) |
| Wizard | `WizardPage<T>` | A guided sequence of steps ([Wizards](sdk/wizards-journals.md#wizards-wizardpaget)) |
| Journal | `WorksheetPage<T>` | Lines that are entered, checked and posted together ([Journals](sdk/wizards-journals.md#journals-worksheetpaget)) |
| Calendar, kanban, Gantt | `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>` | Planning views over dates and states ([Calendar, kanban and Gantt](sdk/diagrams-planning.md#calendar-kanban-and-gantt)) |
| Diagram | `DiagramPage<T>` | Nodes and links ([Diagrams](sdk/diagrams-planning.md#diagrams-diagrampaget)) |

```csharp
[Page(UsageCategory.Lists), Caption("Equipment")]
public class EquipmentList : ListPage<Equipment>
{
    protected override void Build(ListBuilder<Equipment> list)
    {
        list.Column(e => e.No).Width(120);
        list.Column(e => e.DailyRate).Format("N2");
        list.CardPage<EquipmentCard>();
        list.Start(s => s.Part<EquipmentStatsFactBox>().Link<Equipment>(x => x.No, e => e.No));
    }
}
```

- `[Page(UsageCategory.…)]` puts the page in the `Ctrl+K` search; pages without a category are opened from others. An
  extension can also declare its own search groups and use `[Page<FleetCategory>]`
  ([Extension usage categories](sdk/icons-personalization.md#usage-categories)).
- Cards have groups, tabs, rows of parts and FactBoxes; lists have columns, filters, views, totals and paging
  ([Parts, FactBoxes and filter pane](sdk/parts.md), [Filters](sdk/lists.md#filters)).
- `.Control(FieldControl.…)` picks another Blazor Blueprint control for a field: currency, slider, rating, color,
  rich text, Markdown, image and more ([Controls and layouts](components.md)).
- Fields and actions can be visible or editable per row, and pages can keep variables per row
  ([Dynamic pages](sdk/dynamic-pages.md)).
- Page triggers (`IOnOpenPage`, `IOnNewRecord`, `IOnQueryClosePage`) react when a page opens, a row is created or the
  page closes ([Dialogs and page triggers](dialogs-triggers.md)).
- Pages can be public or embedded in another site ([Public pages](sdk/public-embedded-pages.md#public-pages),
  [Embedded pages](sdk/public-embedded-pages.md#embedded-pages)).

## Actions

```csharp
[PageAction("Retire", Icon = Icon.Archive, Promoted = true, Confirm = "Retire {count} item(s)?")]
public void Retire(IQueryable<Equipment> selected)
{
    foreach (var equipment in selected)
        equipment.Status = EquipmentStatus.Retired;
}
```

- A `[PageAction]` method runs in its own transaction and receives what it declares: the row, the selection, an
  `ActionContext<T>`, `IDataContext` or any service.
- `ActionContext` shows messages, asks questions (`ConfirmAsync`, `StrMenuAsync`), lets the user pick rows or review a
  record (`LookupAsync`, `RunModalAsync`), opens pages (filtered or new),
  downloads files and opens links. Actions can ask for data in a dialog
  ([Actions on pages](sdk/actions.md), [Actions that ask for data](sdk/actions.md#actions-that-ask-for-data)).
- `Area` places the action (process, navigation, reports or related); `Enabled` and `Visible` can depend on the page or the
  row; `Permission` requires a table permission.
- With `[ServiceEnabled]`, an action is also a bound action in the OData API.

## Role Centers and widgets

```csharp
[Caption("Rented now")]
public class RentedNowCue : CueWidget<Rental>
{
    protected override void Build(CueBuilder<Rental> cue) => cue.Where(r => r.Returned, FilterOperator.IsFalse).Icon(Icon.Truck);
}

[Profile("RENTALS", Caption = "Rentals clerk"), Caption("Rentals")]
public class RentalsRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter) { /* place cues, charts, lists and links */ }
}
```

A Role Center is the home page of a profile. It is made of widgets: cues (`CueWidget<T>`), charts (`ChartWidget<T>`),
summary lists (`ListWidget<T>`), values (`ValueWidget<T>`) and links (`LinksWidget`), with periods and comparisons
([Role Centers and widgets](sdk/role-centers.md)).

## Extending other extensions

```csharp
[ExtendsTable<Customer>]
public class CustomerLoyalty : TableExtension<Customer>
{
    [Field("loyalty_points"), Caption("Loyalty Points")]
    public int LoyaltyPoints { get; set; }
}

[ExtendsPage<CustomerCard>]
public class CustomerCardLoyalty : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
        => page.AddField<CustomerLoyalty>(l => l.LoyaltyPoints).After<Customer>(c => c.Email);
}
```

- **Table extensions** add fields in a companion table of the extending extension; the original table does not change
  ([Table extensions](sdk/table-page-extensions.md#table-extensions)).
- **Page extensions** add fields, columns, groups, parts and actions to another extension's pages
  ([Page extensions with layout](sdk/table-page-extensions.md#page-extensions-with-layout)).
- **Enum extensions** (`[ExtendsEnum]`) add values to an `ExtensibleEnum<T>`.

## Events

```csharp
public class RentalEvents
{
    [EventSubscriber<Equipment>(TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithRentals(Equipment equipment, IDataContext data)
    {
        if (data.Query<Rental>().Any(r => r.EquipmentNo == equipment.No))
            throw new PlatformException(T("Equipment {0} has rentals.", equipment.No));
    }
}

public sealed record EquipmentRetired(string No) : IIntegrationEvent;   // published with IEventPublisher.PublishAsync
```

- **Table events** (`OnBefore/AfterInsert`, `Modify`, `Delete`, `OnBefore/AfterValidate`) let any extension react to
  any table, in the same transaction.
- **Action events** run before and after another page's action; **handled events** let a subscriber replace the default
  behaviour.
- **Integration events** are records an extension publishes for others to subscribe to
  ([Events between extensions](sdk/events.md)).

## Background work

```csharp
[Job("close-overdue-rentals", Caption = "Close overdue rentals", Cron = "0 3 * * *", MaxAttempts = 3)]
public sealed class CloseOverdueRentalsJob : IJob
{
    public Task RunAsync(JobContext context) { /* context.Data, context.Company, context.Parameter("…") */ }
}
```

- `[Job]` + `IJob` declares a job; with `Cron`, installing the extension creates a recurring job queue entry per company
  that administrators can reschedule. `IJobScheduler` enqueues one-off runs and `IJobQueue` manages entries from code
  ([Job queue](job-queue.md)).
- Jobs enqueued from an action are enqueued when its transaction commits and run with the permissions of the user who
  enqueued them.

## Queries, reports and exports

- **Queries** (`QueryDefinition<TRow>`): joins, grouped columns, totals, filter fields and ordering in a single SQL
  statement. A query can be a read-only list with drill-down, feed widgets, be published in the API and be read from
  code with `IDataContext.Query<TRow>()` ([Queries](queries.md)).
- **Reports** (`ReportDefinition<TOptions>`): a dataset of nested data items, a request page with filters and options,
  a PDF layout and an Excel layout written in C#, run in the background with results in an inbox
  ([Reports](reports.md)).
- **Excel**: every list exports to Excel, and `IExcelExport` exports a table's rows to a workbook from code
  ([Excel from lists](sdk/excel-copy-company.md#excel-from-lists)).

## Integration

- **OData v4 API**: `ApiPage<T>` publishes an entity set with fields, nested parts and bound actions; `$batch` and
  change subscriptions (webhooks) are included. API clients authenticate with OAuth client credentials
  ([API pages](sdk/api-pages.md)).
- **Outbound HTTP**: `IOutboundHttp` or `IHttpClientFactory` give an extension clients that call any public host over
  HTTPS, with no declaration ([Calls to external services](sdk/http-and-apis.md#calls-to-external-services)).
- **Email**: `IEmail` sends through a mailbox (SMTP or Microsoft Graph) chosen in a setup field with
  `[EmailAccountCode]`; messages go through an outbox with retries ([Outgoing email](email.md)).

## Security

```csharp
[PermissionSet("RENTALS", "Contoso Rentals: full access")]
public sealed class RentalsPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}
```

- Permission sets declared in code become system sets that administrators assign to roles
  ([Permission sets in code](sdk/permissions.md)).
- `[IndirectPermission]` lets a specific action, subscriber or job do more than the user could do directly, such as
  posting entries the user cannot edit by hand.
- `IPermissions` checks permissions from code; `ICurrentUser` says who is acting; `[UserCode]` fields and `%me` filter
  by the current user ([Security](security.md)).

## Translations

UI texts are written in English. Captions, enum values, actions and every `T("…")` message are collected by
`dotfoundry-translations` into `Translations/{Assembly}.{language}.json`, which is embedded in the assembly
([Languages and regional formats](languages.md)).

## Tools and testing

| Tool | Package | What it does |
| --- | --- | --- |
| `dotnet dotfoundry new` | `DotFoundry.Tool` | Creates an extension project (wizard over the template) |
| `dotnet new dotfoundry-extension` | `DotFoundry.Templates` | The same template, without the wizard |
| `dotnet dotfoundry check` | `DotFoundry.Tool` | Compiles the model and checks allowed APIs, without a host |
| `dotnet dotfoundry symbols`, `debug` | `DotFoundry.Tool` | Symbol packages and replay of debug sessions in VS Code ([Debugging extensions](debugging.md)) |
| `dotfoundry-translations` | `DotFoundry.Translations` | Collects the texts to translate |
| `DotFoundryTestEnvironment`, `DotFoundryAssert` | `DotFoundry.Testing` | Tests against a real platform without a browser ([Extension testing](extension-testing.md)) |

The [sample extensions](samples.md) show all of this in complete apps.
