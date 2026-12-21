# Sample extensions: SaaS apps with DotFoundry

**English** · [Español](es/samples.md)

The sample extensions are published in their own repository,
[DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) (2026-12-04: three repositories, the DotFoundry
code, the samples and the extension template). There they reference the `DotFoundry.Sdk` package from NuGet, like
any extension. This repository keeps a **test copy** in `tests/Fixtures/` with references to the
`src/` projects: the core tests and the `tests/e2e` walkthroughs use them to exercise the whole framework,
and they are not published.

Five extensions, `Northwind.*`, build SaaS apps in different domains with only the SDK, to validate how far
the framework goes (2026-10-15: "the idea is to be able to create almost any kind of SaaS web app with this
framework"). They are not the teaching sample (that is still `Acme.Customers`, with `Fabrikam.Vehicles` for phase 3):
they are complete apps that build on each other, with seed data, permissions, jobs and a Role Center per profile. What
could not be done with the SDK is in [Framework gaps](#framework-gaps).

## Keeping the two copies

A framework change that forces a sample to change (an API that changes, a gap that gets covered) is made in
`tests/Fixtures/` in the same PR, and the same change goes to DotFoundry-samples when the package version
that brings it is published: there `DotFoundryVersion` is bumped in `Directory.Build.props` and the sample's files are copied (the
`.csproj` files are not copied, because there they reference the package). A new sample goes into both places. The test
copy can have more than the published one shows if a test needs it, never less.

## Project structure

Every sample follows the [extension project structure](sdk/create-extension.md#project-structure): one object per file, a
folder per object type and the type in the file name (`Tables/Account.Table.cs`, `Pages/AccountCard.Page.cs`,
`PageExtensions/AccountCardSupport.PageExt.cs`, `Widgets/OpenTicketsCue.Widget.cs`…), all in the project's root
namespace. Each one has its Spanish translation in `Translations/{assembly}.es.json`.

## How they are loaded

No sample ships with the host (2026-11-25: "I'd rather it be a sample extension, and people can install it if
they want"): a new environment only has the system extensions, and its home page is the administrator's, with technical information about the
environment. The samples, `Acme.Customers` included, are installed like any extension:

- **Pack**: in DotFoundry-samples, `dotnet build -c Release` generates the `.nupkg` of each one in
  `<sample>/bin/Release` (`GeneratePackageOnBuild`). Here, `dotnet build -c Release tests/Fixtures/Northwind.Crm` and
  then `dotnet pack -c Release --no-build tests/Fixtures/Northwind.Crm -o <folder>`; a `dotnet pack` without building
  first does not find the assembly.
- **Install**: "Upload" on the environment's *Extensions* page, wait for the package to be *Valid* and "Install". The CRM
  goes before the helpdesk and subscriptions, which depend on it; Fabrikam, after Acme. Each company gets its seed
  data when installed (accounts `NW-1000`…, tickets, projects, bookings, plans and subscriptions).
  `tests/DotFoundry.Tests/SamplePackagesTests.cs` tests it with all five.
- **Development and walkthroughs**: `tests/e2e/install-samples.mjs` (`npm run install-samples`, with the development host
  running) packs the test copies of Acme and the five Northwind ones and installs them in the default environment; it skips
  those already installed.
- **Tests**: `tests/DotFoundry.Tests/SampleExtensionsTests.cs` (model compilation and business flows against PostgreSQL)
  and the `tests/e2e/samples.mjs` walkthrough (lists, cards, parts, diagrams, a report action and the five Role
  Centers, see [`tests/e2e/README.md`](../tests/e2e/README.md)).

When two pages from different extensions have the same caption, the address has the extension in front: the CRM's contact
list is at `/northwind-crm/contacts` because `Acme.Customers` also has "Contacts".

## The five apps

| Extension | App | Depends on | Profile (Role Center) |
| --- | --- | --- | --- |
| `northwind.crm` | CRM: accounts with hierarchy, contacts, opportunities by stage (and their pipeline in kanban), activities, sales forecast | — | `NW SALES` |
| `northwind.helpdesk` | Support: tickets with SLA by tier and priority, agents, messages, SLA monitor | `northwind.crm` | `NW SUPPORT` |
| `northwind.projects` | Projects: tasks with dependencies, dependency diagram, task board, Gantt plan, timesheets, workload per person | — | `NW PROJECTS` |
| `northwind.bookings` | Bookings: resources with schedule and working days, services with duration and buffer, availability, check-in, calendar per resource | — | `NW FRONT DESK` |
| `northwind.subscriptions` | Subscriptions: shared plan catalog, seats, discounts, metered usage, recurring billing, MRR, free trials | `northwind.crm` | `NW BILLING` |

Flows between extensions that validate phase 3:

- **Opportunity won → customer → free trial**: the CRM's *Mark won* action turns the account into a customer and publishes
  the `OpportunityWon` integration event; Subscriptions listens to it and opens a trial on the cheapest plan.
- **Ticket resolved → activity in the CRM**: Helpdesk publishes `TicketResolved` and its own subscriber writes an
  `Activity` to the CRM table.
- **The account card is extended by two extensions**: Helpdesk adds the `AccountSupport` table extension (support
  tier), the *Support* group right after *General* (`AddAfter`) and the tickets part in front of the contacts one
  (`AddBefore`), and the *New ticket* action; Subscriptions, the subscriptions part and the *Start trial* action. Both prevent deleting an account with open tickets or live subscriptions
  (`OnBeforeDelete` on another extension's table).
- **Composite pages** (2026-11-25): the CRM's opportunity list puts below the table a row with the
  activities of the selected opportunity and a summary (`Content`, `Row`, `Span`) and its account's statistics in
  the left panel (`Start`); the account card has in the right panel the data of the contact chosen in its
  contacts part (`FromPart`).

## What each part of the SDK exercises

| Capability | Where |
| --- | --- |
| Composite, enum and auto-increment keys | `SlaPolicy` (tier + priority), `ResourceService`, `TaskDependency`; `Ticket`, `Booking`, `Subscription`… with `[AutoIncrement]` |
| Relations (with `OnDelete` SetNull and Cascade, self-relation, across extensions, to a shared table) | `Account.ParentNo`, `UsageRecord.SubscriptionNo`, `Ticket.AccountNo`, `Subscription.PlanCode` |
| Filtered and conditional relations, renaming records (2026-12-03) | `Opportunity.ContactNo` (only the account's contacts, `Where((x, c) => c.AccountNo == x.AccountNo)` in `ITableRelations<Opportunity>`), `Activity.RelatedNo` (account or open opportunity depending on *Related To*); the key of an account or an opportunity is changed on its card |
| Calculated fields Sum, Count, Exist, Average, Min, Max, Lookup with field filters and constants | `Account` (pipeline, won, average, last activity), `Project` (progress, hours), `Subscription` (billed, outstanding, unbilled usage) |
| Table shared between companies | `Plan` (`DataPerCompany = false`), seeded by the per-environment installation |
| `[Flags]`, badges by `[Style]`, time, stars, color, image, rich text, slider, counter, button group | `Resource.WorkingDays`, statuses of all tables, `Booking.StartTime`, `Account.Rating`, `Service` |
| List, card (Cards, FastTabs, Tabs), ListPart, FactBox, layered and hierarchical diagram | all; `AccountHierarchy` (`Parent`), `TaskDependencyDiagram` (editable links) |
| Calendar, kanban and Gantt | `BookingCalendar`, `OpportunityPipeline`, `TaskBoard` (with order and limit), `ProjectGantt` (with dependencies) |
| List totals, charts by period, compared indicators and embedded pages (2026-11-13) | opportunity list (`Total()` of amount and weighted, average probability), an account's opportunities (`ShowCount()`), *Won by month* (`GroupBy(ClosedOn, DatePeriod.Month)`), *Won this month* with `Compare()`; `AccountCard` and `AccountHierarchy` embeddable with the `embedLink` and `hierarchyLink` API actions |
| Search, drill-down and lookup (2026-12-03) | In `Acme.Customers`: `Customer` with `LookupPage = typeof(CustomerList)` (the full list for the invoice lookup) and `SalesInvoice` with `DrillDownPage = typeof(SalesInvoiceList)` (what *Balance* and *Invoice Count* open) |
| Declarative queries (2026-12-03) | In `Acme.Customers`: `CustomerSales` (non-blocked customers joined to their invoices, by year, with amount and invoice count and a date filter field), its *Customer Sales* list with drill-down to the invoices, the Role Center's *Sales by year* chart and the `acme/sales/v1.0/customerSales` API |
| Outgoing email (2026-12-03) | `CrmSetup.EmailAccount` (`[EmailAccountCode]`, *Email* group of *CRM Setup*) and the "Send welcome email" action of `AccountCard`: it queues an HTML email with the account as source in the chosen mailbox (or the default one) and records an activity |
| Dialogs and page triggers (2026-12-03) | *My Opportunities* (`IOnOpenPage`: hidden filter by salesperson and *Closed = No* by default); `OpportunityCard`: `IOnNewRecord` (salesperson and close date one month out), `IOnQueryClosePage` (asks whether to leave without an amount), "…" on the title (`AssistEdit` with `StrMenuAsync`), *Move to stage* (`StrMenuAsync<OpportunityStage>`), *Mark as won* that asks if there is no amount, and *Compact view*/*Full view* with `[PageState]` and `Visible(nameof(IsFull))` ([dialogs and triggers](dialogs-triggers.md)) |
| Wizards and journals (2026-12-03) | CRM: the *Set up CRM* wizard (`CrmSetupWizard`, virtual state `crm_setup_wizard`, steps with `Validate`, an optional one with `When`) from the "Setup wizard" action of *CRM Setup*; Projects 1.2: the *Time Journal* journal (`TimeJournal`, `time_journal_batch` batches with "DEFAULT" created on open, total hours) whose *Post* action moves the lines to timesheets and empties the batch |
| Field tooltips, page about text, lookups and modal cards from code (2026-12-20) | Projects: `[ToolTip]` on `Project.Manager`, `BudgetHours` and `HourlyRate`, `AboutText` on `ProjectCard`; *Copy tasks from…* on the project card (`LookupAsync<ProjectList, Project>` with a fixed filter) and *Project details* on the task card (`RunModalAsync<ProjectCard, Project>`) ([dialogs and triggers](dialogs-triggers.md#picking-rows-and-opening-a-card-from-code)) |
| Notifications (2026-12-20) | Projects: estimating tasks over the project's budget shows a page notice (an `OnAfterValidate` subscriber on `EstimateHours`, `Dialog.Notify`/`Recall`) with *Open project* and *Raise the budget* (`RaiseBudgetToEstimates`, an `INotificationHandler`). Helpdesk: *Assign to…* on the ticket card picks an agent and sends them a message (`INotifications`), and the SLA monitor job messages the agent of each breached ticket ([Notifications](sdk/notifications.md)) |
| Change log (2026-11-20) | `AccountCard` with `card.ChangeLog()`: the *Change Log* FactBox with the account's latest changes |
| Inline insertion (`DelayedInsert`) | activities, ticket messages, a resource's services, usage, timesheets, SLA matrix; on a card, the CRM's account card (it is numbered and inserted when the first contact is added or on leaving) |
| Page actions in every area, with confirmation, destructive, with injected services, asynchronous | e.g. *Advance stage*, *Escalate*, *Free slots today* (`IAvailability`), *Run billing now* (`IJobScheduler`), *Mark paid* |
| Table and page extensions | `AccountSupport`, `AccountCardSupport`, `AccountListSupport`, `AccountCardSubscriptions` |
| Table subscribers (before/after insert, modify, delete, validate) and integration events | `TicketEvents`, `TaskEvents`, `BookingEvents`, `SubscriptionEvents` |
| Per-environment and per-company installation, upgrade with tags | the five `*Lifecycle` classes |
| Own services (`IExtensionStartup`) and host clock (`TimeProvider`) | `IPipelineForecast`, `IWorkloadService`, `IAvailability`, `IBillingEngine` |
| Recurring and on-demand jobs | `sla-monitor`, `mark-no-shows`, `billing-run`; in Fabrikam, `add-daily-mileage` with retries (`MaxAttempts = 3`, 5 minutes) and the declared `km` parameter ([job queue](job-queue.md), 2026-12-03) |
| Filters: views, FlowField conditions, `[FlowFilterField]`, relative dates in widgets | *Open*/*Overdue* views of tasks, opportunities and tickets; `Agent.OpenTickets`; `Project.DateFilter`; "overdue" indicators with `<t` |
| Permission sets in code | ten, two per app (full and read-only or front desk) |
| Role Centers with indicators, lists, charts and links | one per profile |

## What was fixed in the framework

Small gaps that showed up while writing the apps and were fixed in the same PR:

- `IDataContext.Add` assigns the `SystemId` when adding: seeding two new rows in the same transaction clashed in EF Core
  (the `SystemId` alternate key was `Guid.Empty` in both until saving).
- Extension code receives the host's `TimeProvider` (before, always `TimeProvider.System`; tests with
  `FakeTimeProvider` did not move the clock of jobs or subscribers).
- A field or column added with `PageExtension` accepts the same options as on its own page (`Help`,
  `Placeholder`, `Range`, `Mask`, `Importance`, `FullWidth`, `Style`).
- `SecurityBootstrap` starts before the environments: on a new database, synchronizing an extension's permission sets
  failed because `dotfoundry_security` did not exist yet, and the `production` environment was not created.
- `System.Security.Cryptography.Xml` pinned to 10.0.13 in the tests (the 10.0.11 that came in transitively has
  a security advisory and restore failed).

## Framework gaps

What a typical SaaS app needs and the SDK does not provide today, with the workaround the samples use. Ordered from most to least
impact based on what was seen; choosing which ones to tackle is the maintainer's decision.

1. **Notifications** (~~outgoing email~~ covered on 2026-12-03: environment mailboxes and `IEmail`, see
   [Outgoing email](email.md); the CRM sends the welcome email). There are still no in-app notifications.
2. ~~**Public or end-customer pages.**~~ Covered (2026-10-15): `[Page(Access = PageAccess.Public)]` opens a
   card (sign-up form) or a read-only list without a session at `/{tenant}/{environment}/public/{page}`, with the
   Anonymous role and per-IP limits. Helpdesk has the "Open a ticket" form and Bookings the "Our services" catalog
   (`SourceTableView` with `Online`), each with its permission set for the role. A portal with an end-customer
   account (see my invoices) is still pending: it needs external users.
3. ~~**Reports.**~~ Covered (2026-11-13, [reports](reports.md)): `[Report]` with dataset, options, request page with
   preview, PDF and Excel, background with inbox and `[PageReport]`. The CRM has *Sales Pipeline* (options,
   grouped, totals, opened from the accounts) and *Account List* (default layouts); Subscriptions prints the invoice
   from its card and its list. Still to be done with reports: the helpdesk SLA report and the projects timesheet.
   Every sample list exports and imports Excel without declaring anything (2026-11-20, [Excel and copy company](sdk/excel-copy-company.md#excel-from-lists)).
4. **Outgoing integrations and webhooks.** Outgoing calls are covered (2026-12-03): `IOutboundHttp` (any
   public host, no declaration) and the service key in a `[Secret]` field. Incoming webhooks are missing (a notification from
   Stripe or an external calendar). Inbound access for third parties (BI, another system) is already there: API pages over
   OData v4 (2026-10-15), with a sample in `Northwind.Crm/Pages/AccountApi.Page.cs`.
5. ~~**Calendar, kanban and timeline views.**~~ Covered (2026-10-15): `CalendarPage<T>`, `KanbanPage<T>` and
   `GanttPage<T>` over Blueprint's Scheduler, Sortable and Gantt. Bookings has the bookings calendar per
   resource ("Booking Calendar"), CRM the pipeline by stage ("Sales Pipeline") and Projects the task board ("Task
   Board", with the new `BoardOrder`) and the plan with dependencies ("Project Plan", with the new `StartDate`; version
   1.1 of the sample fills them in on upgrade). No swimlanes in the kanban yet.
6. ~~**Richer calculated field filters.**~~ Covered (2026-10-15): FlowField conditions such as `t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed`
   with the full filter syntax, filters by another calculated field and `[FlowFilterField]` fields. The boolean copies
   (`is_open`, `completed`, `upcoming`, `from_completed`, `overdue`) are marked `[Obsoleted(Removed)]` and are calculated in
   memory.
7. ~~**Relative date filters in widgets and views.**~~ Covered (2026-10-15): `Where(field, "<t")` in widgets and
   diagrams and list views (`list.View`). The `flag-overdue-tasks` and `flag-overdue-opportunities` jobs no longer exist.
8. ~~**Number series.**~~ Covered (2026-10-15): `[NumberSeries]`, `INumberSeries` and the number series pages. The CRM's accounts and
   opportunities are numbered with the `NW-ACC` and `NW-OPP` series from its setup.
9. ~~**Attachments and files.**~~ Covered (2026-10-15): `card.Attachments()` (attachments FactBox per record) and
   `[Media]` fields with the bytes in the environment's storage (its database by default). Helpdesk tickets have
   attachments (card and list) and agents, a photo (`Agent.Photo`).
10. ~~**Table hooks with data access.**~~ Covered (2026-10-15): `OnInsertAsync`, `OnChange` reactions… receive an
    `IDataContext` and `GetAsync`/`FindAsync` read by key. `Booking` now calculates end time, price and confirmation in its
    hooks; availability stays in a subscriber because it uses an injected service.
11. ~~**Current user ↔ record.**~~ Covered (2026-10-15): user code (`ICurrentUser.UserCode`), `[UserCode]`
    fields and the `%me` filter. The helpdesk agent carries its user, "Assign to me" looks it up by it (and by
    email or name if no agent has it) and the ticket list has the *My tickets* view.
12. ~~**Calculated fields in table extensions.**~~ Covered (2026-10-15): a `TableExtension` declares relations and
    calculated fields. The helpdesk adds to the CRM account its support agent (relation), the agent's email and the
    open tickets (calculated), with the column and the *With open tickets* view in the account list.
13. ~~**Dynamic visibility and editing.**~~ Covered (2026-10-15): per-row `Visible`/`Editable` on fields, groups,
    parts and the page, and `Enabled`/`Visible` on actions. The opportunity card is read-only when it is
    closed, only shows *Closed On* if it is, and disables *Mark as won*.
14. ~~**Single setup card (Setup).**~~ Covered (2026-10-15): `SetupTable` and `SetupPage<T>`; the CRM has
    `CrmSetup` (`/crm-setup`) with its series and the months until a new opportunity closes.
15. ~~**Calculated values without a column.**~~ Covered (2026-10-15): page variables (`[PageVariable]` +
    `IAfterGetRecord<T>`). The opportunity list shows *Days to Close* and the card *Open Activities* without storing them.
    `PeriodPrice`, `Mrr` and `EndTime` are still stored on purpose: they are summed, filtered or checked in SQL.
16. ~~**Queries and pending changes.**~~ Covered (2026-10-15): `IDataContext` queries save what is pending
    before running; billing and *Mark paid* no longer call `SaveChangesAsync`.
17. ~~**Languages.**~~ Covered (2026-10-15): language and region per user ("My settings"), catalogs
    `Translations/{assembly}.{language}.json` with the English from the code as key, `T("…")` in messages (warning
    `DF0092`) and the `dotfoundry-translations` tool. The five samples come with their Spanish translation; see
    [Languages](languages.md).

The first five are the ones that most change the kind of app that can be built; numbers 6 to 17 are SDK improvements
that remove repeated code.
