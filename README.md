# DotFoundry

[![CI](https://github.com/Noruka/DotFoundry/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/Noruka/DotFoundry/actions/workflows/ci.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/Noruka/DotFoundry/badge)](https://scorecard.dev/viewer/?uri=github.com/Noruka/DotFoundry)
[![Latest release](https://img.shields.io/github/v/release/Noruka/DotFoundry?label=release)](https://github.com/Noruka/DotFoundry/releases/latest)
[![DotFoundry.Sdk on NuGet](https://img.shields.io/nuget/v/DotFoundry.Sdk?label=DotFoundry.Sdk)](https://www.nuget.org/packages/DotFoundry.Sdk)
[![DotFoundry.Sdk downloads](https://img.shields.io/nuget/dt/DotFoundry.Sdk?label=downloads)](https://www.nuget.org/packages/DotFoundry.Sdk)
[![DotFoundry.Tool on NuGet](https://img.shields.io/nuget/v/DotFoundry.Tool?label=DotFoundry.Tool)](https://www.nuget.org/packages/DotFoundry.Tool)
[![DotFoundry.Tool downloads](https://img.shields.io/nuget/dt/DotFoundry.Tool?label=downloads)](https://www.nuget.org/packages/DotFoundry.Tool)
[![License: MPL-2.0](https://img.shields.io/github/license/Noruka/DotFoundry)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)

A framework for building business applications in C# and .NET 10, based on tables, pages, installable extensions, environments and companies. It is not an ERP: a developer declares **tables** and **pages** with C# attributes and the framework provides the rest of the stack (PostgreSQL schema through EF Core, a UI generated with Blazor Blueprint, extension installation, background jobs with Hangfire, multi-tenancy). There is no custom language: extensions are written in C# and query data with LINQ.

**Status:** version 0.1, under active development. Until 1.0 the SDK may change between versions; changes are announced in each release's notes.

**License:** open source under [MPL-2.0](LICENSE). You can run your own instance and use it for anything; improvements to DotFoundry's own files are published with their source (ideally as a PR here, see [CONTRIBUTING.md](CONTRIBUTING.md)), while the extensions you write with the SDK are yours and may stay private. The template and the samples are [MIT-0](templates/LICENSE).

> **Documentation:** browse it at **<https://noruka.github.io/DotFoundry/>** (guides in English and Spanish plus the API reference). New to DotFoundry? Start with [Getting started: your first extension](docs/getting-started.md) and the [SDK overview](docs/sdk-overview.md). The same pages live in [`docs/`](docs/README.md), in **English**, with a **Spanish** translation in [`docs/es/`](docs/es/README.md) kept in sync. It covers architecture, runtime, data and schema, UI, the extension SDK, environments, security, deployment and error codes. The UI itself defaults to English, with Spanish translations included.

## Repositories

| Repository | What it is |
| --- | --- |
| [DotFoundry](https://github.com/Noruka/DotFoundry) | This repository: the framework, the host and the NuGet packages |
| [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) | Sample extensions (Acme, Fabrikam and five Northwind SaaS apps) built only on the NuGet packages |
| [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) | GitHub template repository to start a new extension |

Third-party notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); to report a security issue, see [SECURITY.md](SECURITY.md). Changes between versions are in the [GitHub releases](https://github.com/Noruka/DotFoundry/releases); contributors follow [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md).

## Getting started

Create a new extension with the interactive wizard:

```bash
dotnet tool install -g DotFoundry.Tool
dotnet dotfoundry new                    # asks for name, id, publisher, version…
```

Or with the `dotnet new` template:

```bash
dotnet new install DotFoundry.Templates
dotnet new dotfoundry-extension -n Contoso.Sales
```

Or click **Use this template** on [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template). For complete, working examples, see [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples).

Build the extension with `dotnet pack -c Release` and upload the `.nupkg` on the **Extensions** page of your instance (`Ctrl+K` → Extensions): it is validated in the background and, once valid, installed without a restart.

The [Getting started](docs/getting-started.md) tutorial walks through a whole extension, from the first table to the installed package.

## Running your own instance

With Docker on a server with its own domain (Caddy obtains the certificate):

```bash
git clone https://github.com/Noruka/DotFoundry.git && cd DotFoundry
cp .env.example .env      # passwords, first administrator and domain
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
```

To skip the build, add `-f deploy/docker-compose.image.yml` (without `--build`): it runs the image that every release publishes to [`ghcr.io/noruka/dotfoundry`](https://github.com/Noruka/DotFoundry/pkgs/container/dotfoundry).

The full guide (other reverse proxies, running without Docker, backups, upgrading) is in [`docs/self-hosting.md`](docs/self-hosting.md); for Coolify, see [`docs/deployment.md`](docs/deployment.md).

## NuGet packages

| Package | Version | Purpose |
| --- | --- | --- |
| [`DotFoundry.Sdk`](https://www.nuget.org/packages/DotFoundry.Sdk) | ![](https://img.shields.io/nuget/v/DotFoundry.Sdk?label=) | The only package an extension references (includes the analyzer and its code fixes) |
| [`DotFoundry.Tool`](https://www.nuget.org/packages/DotFoundry.Tool) | ![](https://img.shields.io/nuget/v/DotFoundry.Tool?label=) | `dotnet dotfoundry new` (wizard) and `dotnet dotfoundry check` |
| [`DotFoundry.Templates`](https://www.nuget.org/packages/DotFoundry.Templates) | ![](https://img.shields.io/nuget/v/DotFoundry.Templates?label=) | The `dotnet new dotfoundry-extension` template |
| [`DotFoundry.Testing`](https://www.nuget.org/packages/DotFoundry.Testing) | ![](https://img.shields.io/nuget/v/DotFoundry.Testing?label=) | Extension test kit (with its dependencies `DotFoundry.Runtime`, `.Data`, `.Metadata`, `.ControlPlane`, `.Security`) |
| [`DotFoundry.Translations`](https://www.nuget.org/packages/DotFoundry.Translations) | ![](https://img.shields.io/nuget/v/DotFoundry.Translations?label=) | The `dotfoundry-translations` tool |

How they are published: [`docs/development.md`](docs/development.md#publishing-the-packages).

## Development

Requirements: the .NET 10 SDK and Docker (for Aspire's PostgreSQL 18).

```bash
dotnet run --project src/DotFoundry.Host.AppHost
```

The AppHost starts PostgreSQL 18 and the web host. On startup the host compiles the extensions' metadata, creates any missing schemas and tables in PostgreSQL and starts Hangfire (`/jobs`). In the web UI, `Ctrl+K` opens the page search.

The platform is multi-company: each customer has environments (*Production* or *Sandbox*), each environment is its own database (`dotfoundry_env_<customer>_<environment>`) with its companies, and users pick the company and environment from the header switcher. The first start creates the `default` customer, the `production` environment and the `Main` company; administrators create, copy and delete environments on the **Environments** page (`Ctrl+K`). See `docs/environments.md`.

Tests (the database tests need a PostgreSQL with an administrator user; without the variable they are skipped):

```bash
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

The application requires sign-in: in development, use `admin@dotfoundry.local` / `Admin12345678` (`appsettings.Development.json`); in production the first administrator comes from `DOTFOUNDRY_ADMIN_EMAIL` and `DOTFOUNDRY_ADMIN_PASSWORD`. Users, roles, permission sets and API clients are managed from the user menu or `Ctrl+K`; see `docs/security.md`.

## Writing an extension

An extension is a project that references only `DotFoundry.Sdk` (see `Acme.Customers` in [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples)):

```csharp
[assembly: Extension("acme.customers", Name = "Acme Customers")]   // the extension declaration; its schema is acme_customers

[Table("customer"), Caption("Customer")]
public class Customer : TableEntity
{
    [Key, MaxLength(20), Field("no"), Caption("No.")]
    public string No { get; set; } = "";

    [Field("credit_limit")]
    public decimal CreditLimit { get; set; } = 1000m;                  // default value: plain C#, no Init

    public override void OnValidate(string field) { /* throw FieldValidationException to reject */ }
}

[Page, Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.CreditLimit).Format("N2");
        list.CardPage<CustomerCard>();
        list.Paging(PagingMode.InfiniteScroll);                        // every list is paged; this picks how
    }
}
```

- A table is a class and its fields are its properties: the physical names in PostgreSQL are the C# names in snake_case (`CreditLimit` → `credit_limit`) and the captions the names split into words ("Credit Limit"). `[Table("…")]`, `[Field("…")]` and `[Caption("…")]` are only for something else, such as keeping the old column after renaming a property. Object names are unique in an environment, so each extension prefixes its own.
- Destructive changes (dropping a field, changing a type, shortening a length) are rejected on synchronization: the path is `[Obsoleted(ObsoleteState.Pending)]` plus an upgrade step.
- `[TableRelation<Customer>]` on a field is a relation between tables: a foreign key in PostgreSQL (also across extensions), a dropdown with paged search on the card and a check on save (see `docs/sdk/relations.md`). A `[Computed]` property declared in the table's `IComputedFields<T>`, such as `c.Field(x => x.Balance).Sum<SalesInvoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No)`, is a calculated field (FlowField): no column, just a subquery inside the query that loads the rows, read-only and sortable and filterable in SQL (see `docs/sdk/flowfields.md`).
- Each field is rendered with the Blazor Blueprint component that matches its type, or with the one requested through `.Control(FieldControl.X)` (rating stars, slider, tags, input mask, time, multi-select, color, rich text, image, styled badge, barcode, QR code…), and a card lays out its groups as cards, FastTabs or tabs (`card.Layout(...)`); see `docs/components.md`.
- `TableEntity` provides `SystemId` (UUID v7), `SystemCreatedAt/By`, `SystemModifiedAt/By` and the `OnInsert`, `OnModify`, `OnDelete` and `OnValidate` hooks (no `Init`: default values come from C#). Optimistic concurrency uses PostgreSQL's `xmin`.

## Project structure

| Project | What it does |
| --- | --- |
| `DotFoundry.Sdk` | The only thing an extension references: attributes, `TableEntity`, `ListPage<T>`, `CardPage<T>`, `RoleCenter` and the widgets (`CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget`), contracts (`ICurrentUser`, `IPermissions`) |
| `DotFoundry.Metadata` | `MetadataCompiler`: from assemblies to the immutable `MetadataModel`, with validation (codes `DF0001`…) |
| `DotFoundry.Data` | `PlatformDbContext` with a dynamic model, `SchemaSynchronizer`, the hooks interceptor |
| `DotFoundry.Runtime` | Platform registration (`AddDotFoundryPlatform`), `UnitOfWorkScope` (one transaction per action), `TableService`, `EntityTools.Validate`, Hangfire; `Extensions/` (catalog, packages, validation, hot loading); `RoleCenters/` (profiles, per-user layout, widget data, the administrator's Role Center) |
| `DotFoundry.Security` | Local users (Identity), OpenIddict token server (M2M clients with client credentials only), permission sets and roles (RBAC), the host's `IPermissions` and `ICurrentUser` |
| `DotFoundry.UI` | Shell with App Bar, Command palette (`Ctrl+K`), user menu and theme (`wwwroot/css/theme.css`, Blazor Blueprint light/dark variables; `wwwroot/css/app.css`, Tailwind utilities compiled from `tools/tailwind`); home page = the user's profile Role Center (`Pages/RoleCenters`: Dashboard Grid with edit mode, cue, list, chart and link widgets); `PageHost` with `ListView`, `CardView` and `DiagramView`; every page has a readable address (`PageRoutes`, `/customers/C0001`) and browser back navigation; account screens (`/account/...`); system screens are pages declared like any extension's |
| `DotFoundry.Reporting` | Report engines: PDF with MigraDoc (embedded Inter font) and Excel with ClosedXML. See `docs/reports.md` |
| `DotFoundry.Sdk.Analyzers`, `DotFoundry.Sdk.CodeFixes` | Analyzers (physical names, field rules, icons, the extension API allow-list…) and their code fixes |
| `DotFoundry.Host.Web`, `DotFoundry.Host.AppHost`, `DotFoundry.ServiceDefaults` | Blazor Server and Aspire |
| `tests/Fixtures/Acme.Customers` | Test copy of the DotFoundry-samples extension, installable (`dotnet pack` and the *Extensions* page): customers and sales invoices (relation and calculated fields), with their lists, cards and actions, plus widgets and the "Sales Manager" Role Center |
| `tests/Fixtures/Fabrikam.Vehicles` | Installable test extension: packed with `dotnet pack` and uploaded from the extensions page; depends on `acme.customers` (cross-extension relation) |
| `tests/Fixtures/Northwind.*` | Test copies of the five sample SaaS apps (CRM, helpdesk, projects, bookings, subscriptions) that validate the framework's scope; installed as packages, like Acme. See `docs/samples.md` |
| `templates/DotFoundry.Extension` | The `dotnet new dotfoundry-extension` template (package `DotFoundry.Templates`) |
| `tools/DotFoundry.Cli` | The `dotnet dotfoundry new` wizard (package `DotFoundry.Tool`): asks for name, id, publisher, version and the rest, and creates the extension from the template |

## What is already there

1. **Aspire skeleton and metadata core.**
2. **Generic client:** `ListView` renders a `ListPage` with Blueprint's Data Grid (always paged: pages of 10/20/50/100 or virtualized infinite scroll in batches of 50; per-column sorting and filtering in SQL; selection and "select all matching" for deletes), and `CardView` renders a `CardPage` with its field groups, validation on every change, saving with concurrency control (`xmin`) and delete. Underneath, `TableService` (one transaction per action) and `TableQuery` (filters, sorting and ranges built as expressions over the table type).
3. **Installable extensions:** a class library `.nupkg` is uploaded with "Upload" on the **Extensions** page, stored in the system table `dotfoundry.extension_package`, compiled outside the tenant by a Hangfire job (`validation` queue) that leaves a report; Install loads it into a collectible `AssemblyLoadContext`, recompiles the model, creates its tables and publishes it without a restart; Uninstall removes it from the model and keeps its data (see `docs/sdk/install-upgrade.md`).
4. **Test extension:** `tests/Fixtures/Fabrikam.Vehicles` walks the full cycle in `tests/e2e/extensions.mjs` (upload, validate, install, create a row, uninstall and reinstall keeping the data).
5. **Role Centers:** the home page is the user's profile Role Center; extensions declare widgets (`CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget`) and Role Centers with `[Profile]`, and each user moves, resizes, removes and adds widgets from "Edit layout", with their layout stored in `dotfoundry.role_center_layout`.
6. **Multi-company and environments:** a control plane (`dotfoundry_control`: customers and environments) in the `dotfoundry` database, one database per environment, companies with `DataPerCompany` (a `company_name` column in front of the key and an EF Core global filter), a company and environment switcher, and **Environments** and **Platform customers** pages to create, copy (sandbox from production) and delete environments with Hangfire jobs (see `docs/environments.md`).
7. **Cross-extension extensibility:** table extensions (`[ExtendsTable]`, a companion table keyed by `SystemId`) and page extensions with layout (`PageExtension<T>`), table and integration events between extensions (`[EventSubscriber]`, `IEventPublisher`), install and upgrade steps per environment and per company with upgrade tags (`ExtensionLifecycle`), custom services through dependency injection (`IExtensionStartup`), Hangfire jobs declared with `[Job]` and permission sets in code (`[PermissionSet]`).
8. **Diagrams:** a `DiagramPage<T>` page type with Z.Blazor.Diagrams, configurable from the SDK.
9. **URL navigation, autosave and inline editing:** a readable address per page, cards without a Save button, cell-by-cell "Edit list", inline insertion (`DelayedInsert`) and `[AutoIncrement]` fields (see `docs/ui.md`).
10. **Sample SaaS extensions:** five Northwind apps built only with the SDK (see `docs/samples.md`).
11. **System screens as pages:** extensions, companies, environments, platform customers, background jobs, users, roles, permission sets, API clients and "My settings" are pages declared over virtual tables (`TableSource<T>`), listed under "Administration" in `Ctrl+K`.
12. **Reports:** `[Report]` with a dataset, options, PDF and Excel layouts written in C#, a request page with preview, download, background runs with a *Report Inbox*, and `[PageReport]` on pages, with their own permissions (see `docs/reports.md`).
