# Extension testing (`DotFoundry.Testing`)

**English** · [Español](es/extension-testing.md)

The testing kit lets whoever writes an extension test it the way a person would use it, without a browser and without copying
the host startup: it installs the extension on a real platform (PostgreSQL, schema, lifecycle, permissions,
events and jobs), opens its pages by their metadata, fills in fields with the same validation as the web, runs actions and
checks what was saved. It is item 5.3 of the base system review (2026-11-13).

It is published as the `DotFoundry.Testing` NuGet package, with the same version as the SDK (`DotFoundry.Sdk`). It depends on
the platform packages (`DotFoundry.Runtime`, `DotFoundry.Data`, `DotFoundry.Metadata`, `DotFoundry.ControlPlane`,
`DotFoundry.Security`), which only reach the test project: the extension still references only
`DotFoundry.Sdk`. The core does not depend on a test framework; the xUnit v3 adapters (`IAsyncLifetime` for the
environment, `Assert.Skip` without a database) are in the same package.

## Getting started

The template creates the test project next to the extension (`dotnet dotfoundry new`, which asks about it, or
`dotnet new dotfoundry-extension -n Acme.Sales`; with `--tests false` it does not create it). By hand, it is an xUnit v3 project that references `DotFoundry.Testing` and the extension:

```xml
<PackageReference Include="DotFoundry.Testing" Version="0.6.0" />
<PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.10.1" />
<PackageReference Include="xunit.v3" Version="4.0.4" />
<PackageReference Include="xunit.runner.visualstudio" Version="4.0.2" />
<ProjectReference Include="..\Acme.Sales.csproj" />
```

With the .NET 10 SDK, `dotnet test` needs the new testing platform in `global.json`
(`{ "test": { "runner": "Microsoft.Testing.Platform" } }`, which the template already includes) and runs with
`dotnet test --project Acme.Sales.Tests`.

Tests with a database need the `DOTFOUNDRY_TEST_PG` variable with a PostgreSQL connection that can create
databases (`Host=localhost;Username=postgres;Password=postgres`). Without it those tests **are skipped** with `DF0300` and the
rest (model and package) run anyway. There is no other way to provide the database (2026-11-13): no containers
and no in-memory database.

## Without a database: model and package

```csharp
var model = DotFoundryAssert.CompilesWithoutErrors(typeof(Item).Assembly);          // DF0301 with the DF errors
DotFoundryAssert.PackageIsValid(DotFoundryPackages.Built("acme.sales"));                 // the "Extensions" validation
```

- `CompilesWithoutErrors(extension, dependencies…)` compiles the model like the platform (`MetadataCompiler`) and returns
  the `MetadataModel` to keep checking what it declares (tables, pages, permissions, jobs, Role Centers).
- `PackageIsValid(path | bytes, installed…)` runs the `.nupkg` through `ExtensionValidator`, just like when uploading it: format,
  package id, assemblies and model together with the platform and the extensions it depends on.
- `DotFoundryPackages.Built(id)` looks for the most recent `.nupkg` of the id in a `bin/<configuration>` folder above the
  tests folder. The template's extension has `GeneratePackageOnBuild` (except during `dotnet pack`), so
  building is enough.

## The test environment

A class derived from `DotFoundryTestEnvironment` declares what is installed; xUnit creates it once per test class
(`IClassFixture<T>`) and drops it at the end:

```csharp
public sealed class SalesEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options) => options
        .AddExtension<Customer>()                 // dependencies first, in order
        .AddExtension<SalesOrder>()
        .AddCompany("Main")                       // the first one is the sessions' company; with none, "Main"
        .AddCompany("Second")
        .UseClock(new FakeTimeProvider(start))    // TimeProvider of the platform and the extensions
        .ReplaceService<IShippingRates, FixedRates>();   // an IExtensionStartup service replaced
}

public class SalesOrderTests(SalesEnvironment env) : IClassFixture<SalesEnvironment> { … }
```

On startup, the environment checks the dependencies (`DF0302`) and the model (`DF0301`) before touching the database, creates a
`dotfoundry_test_<guid>` database on the `DOTFOUNDRY_TEST_PG` server as the control plane, starts the platform with the same
services as the host (`AddDotFoundryTestPlatform`), creates the default environment with its companies and runs the lifecycle
(`Install`/`Upgrade`, per environment and per company) and the permission set synchronization. At the end it drops
all the databases it created.

Other options: `UseConnectionString` (instead of the variable), `ReplaceService<TService>(instance)` and
`ConfigurePlatform(services => …)` to replace a platform service. What the environment exposes: `Model`,
`Runtime`, `Services`, `Clock`, `DefaultCompany`, `DatabaseName`, `Jobs`, `IsAvailable` and `SkipIfUnavailable()`.

Each test class has its own database, so classes run in parallel without stepping on each other. Within a class the
tests share data: use different keys in each test or call `ResetAsync()`, which empties the tables of the
installed extensions and runs their installation again (the seed data is back).

## Sessions: who acts and in which company

```csharp
await using var admin = env.Admin;                                         // ADMIN user, no limits
await using var clerk = env.Session("CLERK", permissionSets: "SALES-CLERK");   // only what that set grants
await using var other = env.Session(company: "Second");
```

A session is a user (`TestUser`: its code is the one of `%me` and `[UserCode]`, and its id is stable per code) with their
effective permissions, in a company. Without sets, or with `SUPER`, it can do everything; with sets, `IPermissions` and the
actions (`[PageAction(Permission = …)]`) are checked as on the web. An unknown set fails when creating the session.

Data without pages, always in a `UnitOfWorkScope` like an action and with the extension code in its
`ExtensionExecution` (its services and its user):

| Method | What it does |
| --- | --- |
| `InsertAsync(row)` / `InsertAsync(rows)` | Inserts through `TableService` (hooks, field rules, number series, permissions) and returns the saved row |
| `ListAsync<T>(condition)`, `FindAsync<T>(condition)`, `GetAsync<T>(systemId)` | Reads without tracking, with the session's permissions and company; `GetAsync` fails with `DF0309` |
| `RunAsync(data => …)` | A piece of code with `IDataContext`, like an extension's, that is committed at the end |
| `PublishAsync(event)` | Publishes an integration event (`IIntegrationEvent`) and waits for its subscribers |
| `RunJobAsync<TJob>(parameters)` | Runs a job as Hangfire would, in the session's company if the job is per company |

The jobs that the code enqueues or schedules with `IJobScheduler` do not go to Hangfire: they stay in `env.Jobs.Scheduled`
(`ScheduledJob`: type, parameters, company, delay) to check them and, if desired, run them with `RunJobAsync`.
`IJobQueue` does write real entries to the test environment's [job queue](job-queue.md) (there is no
dispatcher: they are read with `Data` and the job is run with `RunJobAsync`).

The [change log](sdk/change-log.md) is captured as in the platform, but without the background service
that writes it: before checking it, `IChangeLog.FlushAsync()` (or read it with `HistoryAsync` after calling that).

## Pages

Pages are opened by their type, as on the web, and used through their metadata (`TestPage<TPage>`). The UI is
not needed: the card is the same `CardSession` from `DotFoundry.Runtime` that `CardView` uses (2026-11-13), so
saving behaves the same.

### Card

```csharp
var card = await session.OpenNewAsync<SalesOrderCard>();
await card.SetAsync((SalesOrder o) => o.No, "SO-1");          // full key: the row is inserted, as on the web
await card.SetAsync((SalesOrder o) => o.CustomerNo, "C001");   // validated on "leaving the field" and left pending
Assert.True(card.IsDirty);
await Assert.ThrowsAsync<FieldValidationException>(() => card.SetAsync((SalesOrder o) => o.Discount, 120m));
await card.CloseAsync();                                       // writes what is pending, like leaving the page
```

- `OpenCardAsync<TPage>(row | systemId)` opens a row; `OpenNewAsync<TPage>(values)` a new card with initial
  values (like the ones it inherits from a part).
- `SetAsync(field, value)` (by expression or by name, also `"Extension.Property"` for a table extension
  field) does what the web editor does: it checks that the field is on the page and visible (`DF0304`), that it can be
  edited (`DF0305`) and that the session can save (`DF0307`); it validates with `EventDispatcher.ValidateAsync` (field
  properties, the table's and the page's validation rules, subscribers) and, if rejected, the error stays in `FieldErrors` and is thrown. A new row is
  inserted when its key is complete, except with `DelayedInsert`, which waits for `CloseAsync`.
- `Get(field)`, `Record`/`RecordAs<T>()`, `IsNew`, `IsDirty`, `Error`, `FieldErrors`, `IsReadOnly` (the page's `Editable`
  for the row) and `Field(field)` (`TestField`: metadata, `IsVisible`, `IsEditable` according to the rules on the saved
  row).
- `CloseAsync()` writes what is pending and throws the error if it could not; `ReloadAsync()` writes and reads again;
  `DeleteAsync()` deletes the row.
- `PartAsync<TPart>()` opens a linked part (writing the header first, as when moving to the lines) with the fixed
  filter of its link.

### List

```csharp
var list = await session.OpenListAsync<CustomerList>("Blocked=No", "Name=A*");   // filters with the filter syntax
Assert.All(list.RowsAs<Customer>(), c => Assert.False(c.Blocked));
await list.Select((Customer c) => c.No == "C001").InvokeAsync("Block");
```

`Rows`/`RowsAs<T>()` are the rows with the page's filters (`SourceTableView`, link) and the test's filters
(`FilterAsync`, up to `MaxRows` = 1000, with the page variables calculated); `Select(condition)`, `SelectAll()`
(all those matching the filters, including the ones not read) and `ClearSelection()` set the selection for actions.

### Actions

`InvokeAsync(name, options, file)` runs an action like the button: it has to exist and be visible and enabled
for the row or the selection (`DF0306`) and the session has to be allowed to run it (`DF0307`). On the card, what is pending is
written first (a new row with `DelayedInsert` and a complete key is inserted) and the row is reread afterwards; on the list, it is reread. If the action asks for options (its dialog), they are filled in with
`options: o => ((RejectOptions)o).Reason = "…"`; without them it fails with `DF0308`. `ActionAsync(name)` returns, without
running it, how the action bar would render it (`TestAction`: `IsAllowed`, `IsVisible`, `IsEnabled`).

The result (`TestActionResult`) has what the action left: `Messages`, `Dialogs` (`Show`), `Opens` (the pages it
asked to open), `Download` and `Link`. `OpenAsync<TPage>()` opens the page the action asked for as the UI would (the
card of a row, a new card with its values or a list with its filters).

`InvokeFailingAsync(name, options, file)` runs an action that is expected to fail and returns its errors (`UserError`:
message, record, field and actions); with errors collected, all of them. The page is read again, as after any run, and if
the action succeeds the test fails with `DF0562` ([Errors and protected work](sdk/protected-work-errors.md)):

```csharp
var errors = await journal.InvokeFailingAsync("Post");
Assert.Equal(["ProjectCode", "Hours"], errors.Select(e => e.Field));
```

### Page triggers and questions

Opening a page runs its `IOnOpenPage` (on a list, its hidden filters stay fixed and the default ones apply if the
test gives no others); `OpenNewAsync` runs `IOnNewRecord`. `card.AssistEditAsync(field)` presses the field's "…" and validates
what the method leaves; `LeaveAsync()` leaves as with *Back* and returns what `IOnQueryClosePage` says.

The code's questions (`ConfirmAsync`, `StrMenuAsync`) take the answers from `session.Answer(...)` in order: `true` or
`false`; for a menu, the position, the option text, an enum value or `null` (cancel). `session.Asked`
has the questions asked. Without answers the session has no user in front of it and asking fails with `DF0204`, as in the
API ([dialogs and triggers](dialogs-triggers.md)).

```csharp
session.Answer(false);
await card.InvokeAsync("MarkWon");             // the action asks and, with "No", does nothing
Assert.Contains("Mark it as won anyway?", session.Asked.Single());
```

A lookup (`LookupAsync`, `LookupManyAsync`) takes the row the user picks, a `List` of rows (an array would count as one
answer per row) or `null` (cancel); the action receives them read again in its own unit of work. A modal card
(`RunModalAsync`) takes `true` (*OK*) or `false` (*Cancel*); the test kit does not edit the card in between. `Asked`
records "Select {table}" for a lookup and the page caption for a modal card.

```csharp
session.Answer(sourceProject);
var result = await card.InvokeAsync(nameof(ProjectCard.CopyTasks));
Assert.Equal("2 tasks copied from Source.", result.Messages.Single());
```

A lookup over a temporary table (`LookupAsync(temporary)`) takes the same answers: the temporary row itself, a `List`
of them or `null`; the action receives its own instances back. A progress window (`OpenProgress`) is recorded in
`session.Progress` with its title, total, last step and text, but only once the session has a user in front of it
(`session.Answer()` with no answers is enough): without one, as in a job, nothing is shown. The action's end closes it.
See [Temporary tables](sdk/temporary-tables.md) and [Progress windows](sdk/progress-windows.md).

```csharp
session.Answer();
await list.InvokeAsync("PostAll");
var window = Assert.Single(session.Progress);
Assert.Equal(("Posting sales", 2, 2), (window.Title, window.Total, window.Current));
```

### Notifications

The page notices shown during the session are in `session.Notifications`, in order: a notice with the same id replaces
the one before and `Recall` removes it; `ClearNotifications()` empties the list. `session.RunNotificationActionAsync(notice,
caption)` presses a button that runs a handler, in its own unit of work as in the UI; a caption the notice does not have,
or a button that opens a record or a page, fails with `DF0306`. `session.InboxAsync(userCode)` returns a user's inbox,
newest first, as `TestInboxMessage` (number, message, detail, company, record, page, sender and whether it was read).
The test environment has no user directory unless the test adds one with `ConfigurePlatform`, so any user code is
accepted. See [Notifications](sdk/notifications.md).

```csharp
await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 15);
var notice = Assert.Single(session.Notifications);
await session.RunNotificationActionAsync(notice, "Raise the budget");
Assert.Equal(25, (await session.FindAsync<Project>(p => p.Code == "NT-BUD"))!.BudgetHours);
```

## Telemetry

`env.Telemetry` keeps every telemetry event sent during the test, oldest first: the extension's own (`ITelemetry<T>`) and
the platform's `DFT` signals (a slow action, an unexpected error, a failed job...), each as a `TestTelemetryEvent` with its
id, message, severity, the extension it is attributed to and its dimensions. `WithId(id)` filters them and `Clear()`
forgets them. Nothing is sent to a publisher. See [Telemetry](telemetry.md).

```csharp
await card.InvokeAsync(nameof(SalesOrderCard.Post));
Assert.Equal("12", Assert.Single(env.Telemetry.WithId("SALES-0001")).Dimensions["lines"]);
```

## What it does not simulate

- Action confirmations (`Confirm`) are taken as accepted.
- Editing in the list ("Edit list") and new lines in a list with `DelayedInsert` have no equivalent: they are
  tested with the card, with `InsertAsync` or with the Playwright walkthrough.
- The extension is loaded in the test's assembly context, not in a collectible `AssemblyLoadContext` as when
  installing a package; package validation (`PackageIsValid`) does do it like the platform.
- What only exists in the UI (visual layout, Blueprint controls) is tested with the Playwright
  walkthroughs ([development](development.md#browser-walkthroughs)).

## Errors

The kit's errors carry the codes `DF0300`–`DF0309` (`DotFoundryTestException.Code`); the table is in
[errors.md](errors.md#test-kit-df0300df0309). `InvokeFailingAsync` on an action that succeeds is `DF0562`
([errors.md](errors.md#collected-errors-df0560df0569)).

## Examples in the repository

- `templates/DotFoundry.Extension/Acme.Template.Tests`: what the template creates (model, package, card, list and a
  calculated field).
- `tests/DotFoundry.Tests/TestingKitTests.cs`: the kit on Acme and Fabrikam (per-company lifecycle, subscribers from
  another extension, replaced services, permissions, jobs and events) and on an extension compiled in the test
  (`Visible`/`Editable` per row, `DelayedInsert`, actions with options, `ResetAsync`).
