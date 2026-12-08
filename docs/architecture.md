# Architecture

**English** · [Español](es/architecture.md)

DotFoundry is a .NET 10 framework to build business applications fast: extensions are written in C#,
a runtime on ASP.NET Core runs them, the UI is Blazor Interactive Server with Blazor Blueprint, and customers,
environments and companies are managed by its own control plane. It is a framework to build applications, not an ERP: the content (customers,
sales, tickets…) comes from the extensions.

## Name and brand

Decisions (2026-11-25), when moving from WebKit/NetPlatform to DotFoundry. That same day the name was first
NetForja and then NetForge; NetForge was dropped because NuGet already has another .NET product with that name (`NetForge.*`
packages and the `dotnet netforge` command). The `DotFoundry.*` packages were free:

- **DotFoundry** is the product name and the code prefix: `DotFoundry.*` projects and namespaces. The extension SDK
  is `DotFoundry.Sdk` (formerly `WebKit.Abstractions`), with `DotFoundry.Sdk.Analyzers` and `DotFoundry.Sdk.CodeFixes`;
  the system pages and tables live in the `dotfoundry.platform` extension (formerly `webkit.system`).
- Error codes move from `WK` (and `NF`, the NetForge prefix) to `DF` (*DotFoundry*) with the same number ([errors](errors.md)).
- Configuration `DotFoundry:*` (`DotFoundry__*` in variables) and `DOTFOUNDRY_*`; databases and schemas `dotfoundry`,
  `dotfoundry_control`, `dotfoundry_security` and `dotfoundry_env_*`. No compatibility with the old names: production
  starts from scratch ([deployment](deployment.md)).
- Whoever builds their app with DotFoundry puts their name and icon in the header and in the browser tab with `DotFoundry:Branding`
  ([UI](ui.md#theme-and-branding)), and platform staff can change them and the theme colors in the Admin center
  ([Branding](ui.md#branding-from-the-admin-center)); "Made with DotFoundry" stays in the footer.
- The extension wizard is the `DotFoundry.Tool` tool, with the `dotnet dotfoundry new` command, and the template
  is `dotfoundry-extension`. `dotnet foundry` was dropped because "Foundry" is already used by other products and packages.
- The default theme is *Ember* (in English, like the rest of the names) with the Inter font.
- The Hub event type `netplatform.environment` and the "NetPlatform Environment" template, which live
  in the Hub, are kept.

## Ideas that guide the design

Decisions (2026-10-10) that explain the shape of everything else:

- **No language of its own.** Extensions are written in C# and query with EF Core and LINQ. There is no separate
  record API (no `SetRange`, `FindSet` or `Init`); only `Validate`, `TestField`, the `OnInsert`, `OnModify`,
  `OnDelete`, `OnValidate` hooks of `TableEntity` (also in an asynchronous version with data access) and `Get` as
  `IDataContext.GetAsync` (2026-10-15).
- **Metadata through attributes.** Tables, fields and pages are declared with attributes and base classes; the
  [metadata compiler](runtime.md#metadata) turns them into an immutable model.
- **Identity by physical name.** A table or a field is identified by its name in PostgreSQL (`[Table("customer")]`,
  `[Field("credit_limit")]`), not by numeric ids. An extension is identified by its id (`acme.customers`) and its schema.
- **No hand-written migrations.** The [schema synchronizer](data.md#schema-synchronization) applies
  additions and rejects destructive changes; destructive changes go through `[Obsoleted]` and an upgrade step.
- **One transaction per action**: every UI event handler, every action and every job opens its
  [`UnitOfWorkScope`](runtime.md#unit-of-work).
- **UI generated from metadata**, never a Razor page per entity, and **only Blazor Blueprint components**
  ([UI](ui.md#interface-rules)).
- **Hot-installable extensions** as `.nupkg`, each one in its own collectible `AssemblyLoadContext`.
- **Multi-company**: organizations with environments (one database each) and companies inside them, managed in the Admin center (`/admin`).

## Solution projects

```mermaid
graph TD
    Abstractions[DotFoundry.Sdk]
    Metadata[DotFoundry.Metadata] --> Abstractions
    ControlPlane[DotFoundry.ControlPlane] --> Abstractions
    Data[DotFoundry.Data] --> Metadata
    Runtime[DotFoundry.Runtime] --> Data
    Runtime --> ControlPlane
    Security[DotFoundry.Security] --> Runtime
    Testing[DotFoundry.Testing] --> Security
    UI[DotFoundry.UI] --> Runtime
    UI --> Security
    HostWeb[DotFoundry.Host.Web] --> UI
    Reporting[DotFoundry.Reporting] --> Runtime
    HostWeb --> Reporting
    HostWeb --> ServiceDefaults[DotFoundry.ServiceDefaults]
    Tests[tests/DotFoundry.Tests] --> Acme[tests/Fixtures/Acme.Customers]
    AppHost[DotFoundry.Host.AppHost] --> HostWeb
    Acme --> Abstractions
    Fabrikam[tests/Fixtures/Fabrikam.Vehicles] --> Abstractions
    Fabrikam --> Acme
    Analyzers[DotFoundry.Sdk.Analyzers + CodeFixes] -. analyzer .-> Acme
    Analyzers -. analyzer .-> Fabrikam
    Tests --> Northwind[tests/Fixtures/Northwind.*]
    Northwind --> Abstractions
```

| Project | Responsibility | Key packages |
| --- | --- | --- |
| `DotFoundry.Sdk` | The SDK: the only thing an extension references. Attributes (`[Table]`, `[Field]`, `[Page]`, `[PageAction]`, `[TableRelation]`, `[FlowField]`…), `TableEntity`, `TableExtension<T>`, pages (`ListPage<T>`, `CardPage<T>`, `DiagramPage<T>`…), widgets and Role Centers, events, jobs, lifecycle, contracts (`IDataContext`, `ICurrentUser`, `IPermissions`), translations (`Globalization/Translations`, `build/DotFoundry.Sdk.targets`). No EF Core, Blueprint or runtime. | `Microsoft.Extensions.DependencyInjection.Abstractions` |
| `DotFoundry.Metadata` | `MetadataCompiler` (from assemblies to `MetadataModel`), validation with the [`DF`](errors.md) codes, `FieldControls`, `Identifiers`. | — |
| `DotFoundry.Data` | `PlatformDbContext` with a dynamic model, `SchemaSynchronizer`, `EntityHooksInterceptor`, generic queries (`Querying/`: `TableQuery`, `ListQuery`, `FlowFields`, `TableAggregates`). | EF Core, Npgsql |
| `DotFoundry.ControlPlane` | Control plane model (`customer`, `environment`, `dotfoundry_control` schema), declared as one more extension. | — |
| `DotFoundry.Runtime` | Platform registration (`AddDotFoundryPlatform`), `UnitOfWorkScope`, `TableService`, actions, events, extensions (catalog, packages, validation, loading), environments and companies, Role Centers, diagrams, files (`Storage`), OData API (`Api`), reports (`Reports`: dataset reading, inbox, job), Hangfire. | Hangfire (PostgreSQL), AWSSDK.S3, Microsoft.OData.Core and .Edm |
| `DotFoundry.Security` | Identity, OpenIddict, permission sets and roles, the real `IPermissions` and `ICurrentUser`. It is also the `dotfoundry.security` system extension (its screens are pages declared over virtual tables, loaded in every environment by `PlatformOptions.SystemExtensions`). See [security](security.md). | Identity EF Core, OpenIddict |
| `DotFoundry.Hub` | Optional integration with Dynasoft Hub (2026-11-24): licenser, sign-in with shadow users, Hub tokens in the API, notifications and usage events. It is the only project that references the `Dynasoft.Hub.Sdk.*` SDK; the host builds it unless `-p:DotFoundryHub=false` is passed and it only acts with `DotFoundry__Identity__Mode=Hub`. See [licensing](licensing.md). | Dynasoft Hub SDK (`packages/hub`) |
| `DotFoundry.Reporting` | Report engines (`IReportRenderer`): PDF with MigraDoc and the embedded Inter font, Excel with ClosedXML; `AddDotFoundryReporting()`. Separate so that the runtime does not depend on them. See [reports](reports.md). | PDFsharp-MigraDoc 6.2.4 (6.5 moved to AGPL), ClosedXML |
| `DotFoundry.Testing` | Test kit for extensions (`DotFoundry.Testing` NuGet package): environment with PostgreSQL, sessions with a user and permissions, UI-less pages over `CardSession`, actions, jobs and events, `DotFoundryAssert` for the model and the package, codes `DF0300`–`DF0309`. See [extension testing](extension-testing.md). | xunit.v3.extensibility.core, xunit.v3.assert |
| `DotFoundry.UI` | Razor library: shell, routes, `PageHost`, list, card, diagrams, Role Center, system screens. See [UI](ui.md). | Blazor Blueprint 4.1, Z.Blazor.Diagrams |
| `DotFoundry.Host.Web` | The host: `Program.cs` composes platform, security and UI. It only ships the system parts: the samples are installed as packages. | — |
| `DotFoundry.Host.AppHost`, `DotFoundry.ServiceDefaults` | Orchestration with .NET Aspire (PostgreSQL 18 + host) and defaults (OpenTelemetry, `/alive`, `/health`). | Aspire, OpenTelemetry |
| `DotFoundry.Sdk.Analyzers`, `DotFoundry.Sdk.CodeFixes` | Roslyn analyzer for extension developers (physical names, auto-increment fields, `DelayedInsert`, untranslated messages `DF0092`) with automatic fixes. | Roslyn |
| `tests/Fixtures/Acme.Customers` | Test copy of the sample from [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples): installable extension (`dotnet pack` and the *Extensions* page): customers, invoices, contacts, comments, actions, widgets, Role Center, diagram. | — |
| `tests/Fixtures/Fabrikam.Vehicles` | Installable test extension that extends Acme (phase 3). | — |
| `tests/Fixtures/Northwind.*` | Test copy of the five sample SaaS app extensions (CRM, support, projects, bookings, subscriptions) that validate the framework's scope; they are installed as packages, like Acme. See [samples](samples.md). | — |
| `tools/DotFoundry.Translations` | SDK tool `dotfoundry-translations` (`dotnet tool`): generates and checks an extension's translation files. See [languages](languages.md). | — |
| `tools/DotFoundry.Cli` | SDK wizard `dotnet dotfoundry new` (`dotnet tool`, `DotFoundry.Tool` package): asks for the details of a new extension and creates it with the template, which it carries inside. See [Create an extension](extensions.md#create-an-extension). Also `check` (compiles an extension's model) `symbols` (connects a project to an environment's symbol feed) and `debug` (prints or replays a debug snapshot), see [debugging.md](debugging.md). | — |
| `tools/vscode-dotfoundry` | VS Code extension that replays debug snapshots and attaches to live sandbox sessions through `dotnet dotfoundry debug --dap`. See [debugging.md](debugging.md). | VS Code debug API |
| `templates/` | `dotnet new dotfoundry-extension` template (`DotFoundry.Templates` package). | — |
| `tests/DotFoundry.Tests`, `tests/e2e` | xunit tests and Playwright walkthroughs. See [development](development.md). | xunit v3, Playwright |

Versions are pinned in `Directory.Packages.props` (central package management). `DotFoundry.Sdk`, `DotFoundry.Metadata`,
`DotFoundry.Data`, `DotFoundry.ControlPlane`, `DotFoundry.Runtime`, `DotFoundry.Security` and `DotFoundry.Testing` are packed as NuGet with
the same version, `DotFoundryVersion` from `Directory.Build.props` (2026-11-13): an extension references only the SDK,
and its test project only the kit, which brings the rest.

## Host startup

`src/DotFoundry.Host.Web/Program.cs`, in this order:

1. `AddServiceDefaults()`: OpenTelemetry, health checks and service discovery.
2. `AddDotFoundryPlatform(...)`: registers the runtime (`DotFoundry.Runtime/PlatformServiceCollectionExtensions.cs`) with the
   extensions compiled with the host (`platform.Extensions.Add(...)`; the DotFoundry host compiles none: since
   2026-11-25 the samples are installed as packages), Hangfire with its queues and the startup service
   `EnvironmentsOnStartup`.
3. `AddDotFoundrySecurity()`: replaces the default services the runtime registers with `TryAdd` (`ICurrentUser`,
   `IPermissions`, `IPageActionAuthorizer`, `IAdminCenterAccess`, `IPermissionSetSync`) with the security ones.
4. `AddDotFoundryUi()`: UI services and Blazor Blueprint.
5. Middleware and endpoints: security, antiforgery, static files, `/session/select`, Hangfire dashboard `/jobs` (only
   `Administrator`) and the Razor components in interactive server mode.

On startup, the hosted services, in this order:

- `SecurityBootstrap` applies the `dotfoundry_security` migrations, ensures `SUPER` and `Administrator` exist and creates the first
  administrator if the environment variables provide one. `AddDotFoundrySecurity` registers it first of all hosted
  services even though it is called after `AddDotFoundryPlatform`: environment startup synchronizes the extensions'
  permission sets (`[PermissionSet]`), and on a new database the security schema has to exist already.
- `EnvironmentsOnStartup` synchronizes the control plane schema, ensures each active environment's database role
  ([security](security.md#environment-isolation)), loads the active environments (each
  `EnvironmentRuntime` compiles its model, synchronizes its schema, loads its installed packages and reconciles the
  extensions' lifecycle) and, if there are none, creates `default`/`production`/`Main`. A destructive schema change stops
  startup with the details.
- With [container per environment](hosting.md) the same image starts in one of two roles: the main instance (all of the
  above, plus `UseDotFoundryEnvironmentGateway` before the environment address, which forwards container environments
  with YARP) or an environment's container (`DotFoundry__Hosting__Environment`), which loads only that environment, keeps
  its Hangfire jobs in its database and skips what belongs to the main instance (default environment, security
  migrations, licensing and quota jobs).

## Path of a request

Opening `/customers` in the browser:

1. `App.razor` reads the `dotfoundry-environment` and `dotfoundry-company` cookies; `Routes.razor` uses them to set the
   circuit's session (`EnvironmentAccessor`) before rendering anything. Every page requires a session (`AuthorizeRouteView`).
2. `Pages/PageHost` is the catch-all route `/{*Path}`: `PageRoutes.Resolve` translates the address to a page of the
   environment's `MetadataModel` (and, on a card, the key to a row). It checks with `IPermissions` that it can be run.
3. `ListView` requests rows from `TableService` according to the Data Grid state (`GridRequests` → `ListQuery`).
4. `TableService` checks the read permission, creates a `PlatformDbContext` with the environment's factory
   (`EnvironmentDbContextFactory`: environment database, company filter) and builds the query with `TableQuery`
   and `FlowFields` (filters, ordering, range and calculated fields in a single SQL query).
5. When editing on the card, `FieldEditor` validates (`EntityTools.Validate` → `OnValidate` and subscribers) and `CardView`
   saves when leaving the field: `TableService.SaveAsync` opens a `UnitOfWorkScope`, `EntityHooksInterceptor` runs
   `OnInsert`/`OnModify`, fills in the system columns and publishes the table events inside the transaction, and the
   `xmin` version detects concurrency.

## Where state lives

| State | Where |
| --- | --- |
| Environment metadata model | `IMetadataModelProvider` of the `EnvironmentRuntime` (swapped atomically on install) |
| Loaded extensions | `ExtensionCatalog` per environment, one `AssemblyLoadContext` per package |
| User session (environment, company) | Cookies + `EnvironmentAccessor` (scoped, one per circuit) |
| Business data | Environment database (`dotfoundry_env_<customer>_<environment>`), one schema per extension |
| Customers, environments, users, permissions, Hangfire | `dotfoundry` database (control plane) |
| UI state per circuit | `ListStates`, `PagePanes` (scoped) |

## More detail

- [Runtime](runtime.md), [Data and schema](data.md), [UI](ui.md).
- [Environments and companies](environments.md), [Security](security.md), [Deployment](deployment.md).
- The original design document is *Technical architecture* in the Claude project; what is in the code and here prevails.
