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

**An open-source, self-hosted .NET 10 framework for line-of-business apps: declare tables and pages in C#, get the database, the UI, permissions and an API, and ship features as installable extensions.**

It is for .NET developers who build internal tools and business software (customers, orders, tickets, projects, approvals) and are tired of rewriting the same CRUD screens, filters, permissions and multi-tenancy for every app.

<p align="center">
  <img src=".github/assets/demo.gif" alt="Opening the customer list from the Ctrl+K page search, selecting rows and editing a customer card that saves on its own" width="960">
</p>

A developer declares **tables** and **pages** as C# classes and the framework provides the rest of the stack: the PostgreSQL schema through EF Core, a UI generated with [Blazor Blueprint](https://blazorblueprintui.com/), extension installation without restarts, background jobs with Hangfire, environments and companies (multi-tenancy). There is no custom language: extensions are written in C# and query data with LINQ. It is a framework, not an ERP: the samples are customers and invoices, but what you build on it is up to you.

| Lists | Cards | Home pages |
| --- | --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset=".github/assets/list-dark.png"><img src=".github/assets/list-light.png" alt="Customer list with status badges, ratings and a details pane"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset=".github/assets/card-dark.png"><img src=".github/assets/card-light.png" alt="Customer card with field groups and a details pane"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset=".github/assets/home-dark.png"><img src=".github/assets/home-light.png" alt="Sales Manager home page with figures, a list and a chart"></picture> |

This is the code behind a list like the ones above, a table and its page:

```csharp
public class Equipment : TableEntity
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100), NotBlank]
    public string Description { get; set; } = string.Empty;

    [MinValue(0), DecimalPlaces(0, 2)]
    public decimal DailyRate { get; set; }

    public EquipmentStatus Status { get; set; } = EquipmentStatus.Available;
}

[Page(UsageCategory.Lists), Caption("Equipment")]
public class EquipmentList : ListPage<Equipment>
{
    protected override void Build(ListBuilder<Equipment> list)
    {
        list.Column(e => e.No).Width(120);
        list.Column(e => e.Description);
        list.Column(e => e.DailyRate).Format("N2");
        list.Column(e => e.Status);
        list.CardPage<EquipmentCard>();
    }
}
```

From these classes DotFoundry creates the PostgreSQL table and the list with search, filters, sorting and paging, and
checks the field rules on every save; the card a row opens (`EquipmentCard`) is one more class of the same kind. The
[Getting started](docs/getting-started.md) tutorial builds this example step by step.

Every screen above is generated from the C# table and page classes of the Acme sample extension ([DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples)); none of it is hand-written Razor. The screenshots follow your GitHub theme (light or dark).

> [!NOTE]
> **DotFoundry is 0.x and under active development.** It runs, it is tested and it is published, but until 1.0 the SDK may change between minor versions (each release's notes say what an extension has to change). **Feedback is very welcome**: what is confusing, what is missing, what you would need to use it. Open an [issue](https://github.com/Noruka/DotFoundry/issues) or a [discussion](https://github.com/Noruka/DotFoundry/discussions).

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

You need the .NET 10 SDK and Docker. The [Getting started](docs/getting-started.md) tutorial walks through all of it, from
the first table to the installed package; in short:

1. **Run a local instance** from the published image: save the `compose.yaml` of
   [step 1 of the tutorial](docs/getting-started.md#1-run-a-local-development-instance) in an empty folder, run
   `docker compose up -d`, open `http://localhost:8080` and sign in with `admin@dotfoundry.local` / `Admin12345678`.
   Then create a **Sandbox** environment named `sandbox` in the Admin center (`/admin`, *Environments*).
2. **Create an extension** with the wizard, pointing it at that instance:

   ```bash
   dotnet tool install -g DotFoundry.Tool
   dotnet dotfoundry new Contoso.Sales --dev-url http://localhost:8080   # asks for the rest
   ```

   Or use the `dotnet new` template (`dotnet new install DotFoundry.Templates`, then
   `dotnet new dotfoundry-extension -n Contoso.Sales`), or click **Use this template** on
   [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template).
3. **Publish it to the sandbox** from the extension's folder: `dotnet dotfoundry publish` checks the code, packs it,
   signs you in through the browser the first time and installs it without restarting the instance (F5 in VS Code does
   the same and attaches the debugger; see [Publishing to a sandbox](docs/developer-publish.md)).

For production, build the package with `dotnet pack -c Release` and upload the `.nupkg` on the **Extensions** page
(`Ctrl+K` → Extensions), or install it from a NuGet feed ([Extension galleries](docs/galleries.md)). For complete,
working examples, see [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples).

## Running your own instance

With Docker on a server with its own domain (Caddy obtains the certificate):

```bash
git clone https://github.com/Noruka/DotFoundry.git && cd DotFoundry
cp .env.example .env      # passwords, first administrator and domain
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
```

To skip the build, add `-f deploy/docker-compose.image.yml` (without `--build`): it runs the image that every release publishes to [`ghcr.io/noruka/dotfoundry`](https://github.com/Noruka/DotFoundry/pkgs/container/dotfoundry) and to Docker Hub as [`shiruka/dotfoundry`](https://hub.docker.com/r/shiruka/dotfoundry) (set `DOTFOUNDRY_VERSION` in `.env` to pin a release). The local instance of the [Getting started](docs/getting-started.md#1-run-a-local-development-instance) guide is only for development.

The full guide (other reverse proxies, running without Docker, backups, upgrading) is in [`docs/self-hosting.md`](docs/self-hosting.md); for Coolify, see [`docs/deployment.md`](docs/deployment.md).

## NuGet packages

| Package | Version | Purpose |
| --- | --- | --- |
| [`DotFoundry.Sdk`](https://www.nuget.org/packages/DotFoundry.Sdk) | ![](https://img.shields.io/nuget/v/DotFoundry.Sdk?label=) | The only package an extension references (includes the analyzer and its code fixes) |
| [`DotFoundry.Tool`](https://www.nuget.org/packages/DotFoundry.Tool) | ![](https://img.shields.io/nuget/v/DotFoundry.Tool?label=) | `dotnet dotfoundry`: `new` (wizard), `check` (validates an extension like the platform), `publish` (installs it in a sandbox) and `symbols` (connects a project to an environment's symbol feed) |
| [`DotFoundry.Templates`](https://www.nuget.org/packages/DotFoundry.Templates) | ![](https://img.shields.io/nuget/v/DotFoundry.Templates?label=) | The `dotnet new dotfoundry-extension` template |
| [`DotFoundry.Testing`](https://www.nuget.org/packages/DotFoundry.Testing) | ![](https://img.shields.io/nuget/v/DotFoundry.Testing?label=) | Extension test kit (with its dependencies `DotFoundry.Runtime`, `.Data`, `.Metadata`, `.ControlPlane`, `.Security`) |
| [`DotFoundry.Translations`](https://www.nuget.org/packages/DotFoundry.Translations) | ![](https://img.shields.io/nuget/v/DotFoundry.Translations?label=) | The `dotfoundry-translations` tool |

How they are published: [`docs/development.md`](docs/development.md#publishing-the-packages).

## Development

To work on DotFoundry itself you need the .NET 10 SDK and Docker (for Aspire's PostgreSQL 18):

```bash
dotnet run --project src/DotFoundry.Host.AppHost
```

The AppHost starts PostgreSQL 18 and the web host at `https://localhost:7501` (sign in with `admin@dotfoundry.local` /
`Admin12345678`). On startup the host compiles the extensions' metadata, creates any missing schemas and tables in
PostgreSQL and starts Hangfire (`/jobs`). In the web UI, `Ctrl+K` opens the page search. Running without Aspire, the
browser walkthroughs and the conventions are in [`docs/development.md`](docs/development.md).

The platform is multi-company: each organization has environments (*Production* or *Sandbox*), each environment is its
own database (`dotfoundry_env_<organization>_<environment>`) with its companies. Users pick the company in the header
and the environment in the user menu (the avatar). The first start creates the `default` organization, its `production`
environment and the `Main` company; platform administrators create, copy and delete environments in the Admin center
(`/admin`). See [`docs/environments.md`](docs/environments.md) and [`docs/admin-center.md`](docs/admin-center.md).

Tests (the database tests need a PostgreSQL with an administrator user; without the variable they are skipped):

```bash
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

In production the first administrator comes from `DOTFOUNDRY_ADMIN_EMAIL` and `DOTFOUNDRY_ADMIN_PASSWORD` (or sign-in
goes through any OIDC provider). Users, roles, permission sets and API clients are managed from the user menu or
`Ctrl+K`; see [`docs/security.md`](docs/security.md).

## Writing an extension

An extension is a project that references only `DotFoundry.Sdk`. Tables and pages are classes:

```csharp
[assembly: Extension("acme.customers", Name = "Acme Customers")]   // the extension; its schema is acme_customers

public class Customer : TableEntity, IValidations<Customer>        // table customer
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = "";

    [MaxLength(100), NotBlank]
    public string Name { get; set; } = "";

    [MinValue(0)]
    public decimal CreditLimit { get; set; } = 1000m;              // column credit_limit; default value from C#

    public static void Validations(ValidationBuilder<Customer> v)     // rules per field, checked on change and on save
        => v.RuleFor(c => c.CreditLimit).LessThanOrEqualTo(100_000m).WithMessage(T("The credit limit is too high."));
}

[Page(UsageCategory.Lists)]                                        // listed in Ctrl+K
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.Name);
        list.Column(c => c.CreditLimit).Format("N2");
        list.CardPage<CustomerCard>();
        list.Paging(PagingMode.InfiniteScroll);                    // every list is paged; this picks how
    }

    [PageAction("Raise limit", Icon = Icon.TrendingUp)]            // runs in one transaction, saved when it ends
    public void RaiseLimit(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.CreditLimit += 500;
    }
}
```

(`CustomerCard` is a `CardPage<Customer>` with its field groups; `T` comes from
`using static DotFoundry.Globalization.Translations;`.)

- Physical names in PostgreSQL are the C# names in snake_case (`CreditLimit` → `credit_limit`) and the captions are the
  names split into words ("Credit Limit"); `[Table("…")]`, `[Field("…")]` and `[Caption("…")]` are only for something
  else. Object names are unique in an environment, so give generic names a prefix of your own.
- The schema is synchronized on install; destructive changes (dropping a field, changing a type, shortening a length)
  are rejected: the path is `[Obsoleted]` plus an upgrade step ([`docs/data.md`](docs/data.md)).
- `[TableRelation<Customer>]` creates a foreign key, a searchable dropdown and a check on save; `[Computed]` fields
  declared in `IComputedFields<T>` (FlowFields) are calculated inside the query that loads the rows
  ([`docs/sdk/relations.md`](docs/sdk/relations.md), [`docs/sdk/flowfields.md`](docs/sdk/flowfields.md)).
- Each field gets the Blazor Blueprint control that matches its type, or the one chosen with `.Control(FieldControl.X)`
  ([`docs/components.md`](docs/components.md)).
- `TableEntity` adds the system fields (`SystemId`, created and modified by and at) and the hooks `OnInsert`,
  `OnModify`, `OnDelete` and their `…Async(IDataContext, …)` versions; `IValidations<T>` declares rules and change
  reactions per field. Data access is EF Core and LINQ.

Every building block, with links to its page, is in the [SDK overview](docs/sdk-overview.md).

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
| `tools/DotFoundry.Cli` | The `dotnet dotfoundry` tool (package `DotFoundry.Tool`): the `new` wizard, `check`, `publish` to a sandbox and `symbols` |

## What it includes

- **Pages generated from metadata**: lists (paged or infinite scroll, sorting and filtering in SQL, views, totals,
  personalization), cards with automatic saving, worksheets and journals, wizards, diagrams, calendars and kanban boards,
  FactBoxes and parts, Role Centers with widgets; every page has its own address ([`docs/ui.md`](docs/ui.md),
  [`docs/components.md`](docs/components.md)).
- **Installable extensions** without restarting: upload, background validation, install, upgrade steps, uninstall
  keeping data, table and page extensions, events between extensions, dependencies and versions; also from nuget.org or
  a private feed ([`docs/sdk/install-upgrade.md`](docs/sdk/install-upgrade.md), [`docs/galleries.md`](docs/galleries.md)).
- **Environments and companies**: one database per environment, sandboxes copied from production, organizations,
  members and quotas in the Admin center, optionally one container per environment
  ([`docs/environments.md`](docs/environments.md), [`docs/hosting.md`](docs/hosting.md)).
- **Security**: local users or any OIDC provider, roles and permission sets in code, API clients, extensions isolated
  in their environment and limited to an allowed API ([`docs/security.md`](docs/security.md)).
- **Integration and background work**: API pages over OData with `$batch` and webhooks, a job queue, outgoing email
  (SMTP or Microsoft Graph), reports in PDF and Excel, declarative queries, file storage in the database, on disk or
  in S3 ([`docs/api.md`](docs/api.md), [`docs/job-queue.md`](docs/job-queue.md), [`docs/reports.md`](docs/reports.md)).
- **Developer tools**: the `dotnet dotfoundry` tool, analyzers with code fixes, a test kit that drives pages without a
  browser, one-step publish to a sandbox, symbols and debug sessions ([`docs/extension-testing.md`](docs/extension-testing.md),
  [`docs/debugging.md`](docs/debugging.md)).
- **Languages**: the UI in English and Spanish, extensions translated with `dotfoundry-translations`
  ([`docs/languages.md`](docs/languages.md)).
