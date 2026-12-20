# DotFoundry technical documentation

**English** · [Español](es/README.md)

Entry point to the repository's technical documentation. DotFoundry is a framework to build business applications
fast in C# and .NET 10 (it is a platform, not an ERP): a developer declares tables and pages with C# attributes in an extension, and the
platform provides the rest (PostgreSQL 18 schema with EF Core, Blazor Blueprint UI, hot installation of extensions,
Hangfire jobs, environments and companies, security).

All documentation is in English, with a Spanish translation in [`docs/es/`](es/README.md) kept in sync; code and names are in English. Decisions are dated.
The same pages, plus an API reference generated from the code, are published as a website at
<https://noruka.github.io/DotFoundry/> (see [Documentation site](development.md#documentation-site)).

## Where to start

| If you want to… | Read |
| --- | --- |
| Build your first extension step by step | [Getting started](getting-started.md) |
| See everything the SDK offers on one page | [SDK overview](sdk-overview.md) and the [API reference](https://noruka.github.io/DotFoundry/api/index.html) |
| Understand how the pieces fit together | [Architecture](architecture.md) |
| Write an extension (tables, pages, actions, events…) | The SDK pages in [`sdk/`](sdk-overview.md), one per feature, and [Controls and layouts](components.md) |
| Know what happens inside the server in each operation | [Runtime](runtime.md) |
| Know how everything is stored in PostgreSQL | [Data and schema](data.md) |
| Work on the UI | [UI](ui.md) |
| Work with environments and companies | [Environments and companies](environments.md) |
| Manage environments, organizations, members and API clients | [Admin center](admin-center.md) |
| Users, permissions, API clients | [Security](security.md) |
| Self-host (Docker with Caddy, another proxy, no Docker), backups and updates | [Self-hosting](self-hosting.md) |
| Deploy on Coolify and see all environment variables | [Deployment](deployment.md) |
| Run environments in their own container (Docker) and limit organizations with plans | [Container per environment](hosting.md) and [Organization quotas](quotas.md) |
| Install extensions from nuget.org or a private feed (Azure DevOps) | [Extension galleries](galleries.md) |
| Publish an extension to a sandbox in one step from the command line or with F5 in VS Code | [Publishing to a sandbox from the editor](developer-publish.md) |
| Restore what an environment runs and debug an extension (symbols, symbol feed, debug sessions, VS Code replay) | [Debugging extensions](debugging.md) |
| Send telemetry from an extension, see the platform's signals and allow a publisher to receive them | [Telemetry](telemetry.md) |
| Understand a `DFxxxx` error | [Error codes](errors.md) |
| Build, test, contribute and publish the NuGet packages | [Development and testing](development.md) and [CONTRIBUTING.md](../CONTRIBUTING.md) |
| Write a report (dataset, PDF, Excel, inbox) | [Reports](reports.md) |
| Call an API page from an integration (token, reading, writing, actions, `$batch`, webhooks, errors) | [Calling API pages](api.md) |
| Connect an agent to an environment's data (MCP tools generated from the API pages) | [MCP server](mcp.md) |
| Declare a query (joins, totals, grouping) and use it in lists, widgets, API and code | [Queries](queries.md) |
| Send email from an extension and configure the mailboxes (SMTP, Microsoft Graph) | [Outgoing email](email.md) |
| Choose where files are stored, add a file store from an extension and move files between stores | [File storage](file-storage.md) |
| Schedule jobs, retries and categories, and view their log | [Job queue](job-queue.md) |
| Ask the user in the middle of the code, react when a page opens, is created or closes, a field's "…" button | [Dialogs and page triggers](dialogs-triggers.md) |
| Test an extension (cards, lists, actions, permissions, jobs) without a browser | [Extension testing](extension-testing.md) |
| Translate the UI and extensions | [Languages and regional formats](languages.md) |
| See complete SaaS apps built with the SDK and what it is missing | [Sample extensions](samples.md) |

## Document map

- **[getting-started.md](getting-started.md)**: tutorial that builds a small extension (tables, list and card, relation,
  FlowFields, validation, actions, permissions, translations, tests) and installs it in an instance.
- **[sdk-overview.md](sdk-overview.md)**: map of the SDK by building block, with a minimal example of each and links to
  the SDK pages.
- **[architecture.md](architecture.md)**: overview, solution projects and their dependencies, host startup,
  path of a request and design principles.
- **[runtime.md](runtime.md)**: metadata compiler and `MetadataModel`, `UnitOfWorkScope`, `TableService` and queries,
  actions, events, extension lifecycle, catalog and hot installation, Hangfire jobs and queues.
- **[data.md](data.md)**: `PlatformDbContext`, physical names, system columns, `SchemaSynchronizer` (what it applies and
  what it rejects), relations and foreign keys, companies, auto-increment fields, system tables and databases.
- **[ui.md](ui.md)**: shell, addresses and navigation, `PageHost`, list, card, action bar, panels,
  Role Center, diagrams, theme and Tailwind build, Blueprint usage rules.
- **[sdk/](sdk-overview.md)**: one page per SDK feature for extension developers: creating and installing an
  extension and its breaking changes between versions; tables, fields, enums, relations, FlowFields, computed fields, data access, attachments, change log, virtual
  and metadata tables; pages, lists, parts, dynamic pages, actions, Role Centers, wizards and journals, diagrams and
  planning views, public and embedded pages, icons and personalization; events, errors and protected work, notifications, extending other extensions, API pages,
  services and jobs, external calls, permission sets, Excel and copy company. The [SDK overview](sdk-overview.md) lists
  them all.
- **[api.md](api.md)**: consumer guide for API pages: API clients and tokens, addresses, `$metadata`, reading with
  `$filter`/`$select`/`$expand`/paging, writing with ETags, deep insert, bound actions, `$batch`, webhooks and errors.
- **[mcp.md](mcp.md)**: the MCP server of each environment: connecting an agent with an API client, the tools generated
  from the API pages, what each caller sees, results and errors, and how calls go through the API.
- **[queries.md](queries.md)**: declarative queries (`QueryDefinition<TRow>`): joins, grouped columns and totals,
  filter fields, ordering and `Top` in a single SQL statement; read-only list with drill-down, widgets, API and code.
- **[email.md](email.md)**: outgoing email: SMTP and Microsoft Graph mailboxes, outbox with retries, `IEmail`
  and `[EmailAccountCode]` for extensions, events, permissions and host options.
- **[file-storage.md](file-storage.md)**: file stores (database, folder, S3 and those extensions add with
  `FileStoreHandler`), choosing them in the Admin center, the migration that moves files between stores and the
  deprecated `Storage__*` variables.
- **[job-queue.md](job-queue.md)**: the environment's job queue: entries with scheduling (days, window,
  cron, time zone), parameters, attempts, categories, log, `IJobQueue`, events and the dispatcher.
- **[dialogs-triggers.md](dialogs-triggers.md)**: questions to the user in the middle of the code (`IUserDialogs`, `Dialog`), the
  page triggers (`IOnOpenPage`, `IOnNewRecord`, `IOnQueryClosePage`, `AssistEdit`), page state
  (`[PageState]`) and per-method `Visible`/`Editable` conditions.
- **[reports.md](reports.md)**: reports: dataset, options, PDF (MigraDoc) and Excel (ClosedXML) layouts
  in C#, request page with preview, background runs with an inbox, `[PageReport]`, `IReportRunner` and permissions.
- **[components.md](components.md)**: Blazor Blueprint field controls and card layouts, and the library inventory.
- **[environments.md](environments.md)**: control plane, one database per environment, session, `DataPerCompany`, company and environment pages.
- **[admin-center.md](admin-center.md)**: the Admin center at `/admin` (super administrator,
  technician, owner), its pages, roles per organization and per environment, the owners' default SUPER and
  local and external members.
- **[galleries.md](galleries.md)**: NuGet extension galleries (nuget.org and private ones with encrypted credentials), the
  environment gallery with versions and SDK compatibility, installation and updates.
- **[debugging.md](debugging.md)**: symbols (PDB) in extension packages, the symbol feed of each environment,
  `dotnet dotfoundry symbols`, debug sessions with their snapshots and the replay in VS Code (`dotnet dotfoundry debug`), and live
  debugging in sandboxes.
- **[developer-publish.md](developer-publish.md)**: `dotnet dotfoundry publish` (check, pack, upload and install in a
  sandbox), the browser sign-in and developer tokens, `dotfoundry.json` and F5 in VS Code.
- **[telemetry.md](telemetry.md)**: telemetry per extension: `ITelemetry<T>`, the platform's `DFT` signals, the
  instance's OpenTelemetry pipeline and the publisher endpoint that staff allow in the Admin center.
- **[hosting.md](hosting.md)**: optional container per environment: main instance and environment containers, YARP
  routing, the Docker provider, tiers, sleeping and waking, and moving environments.
- **[quotas.md](quotas.md)**: optional organization quotas: plans, environment counts, storage with grace period and
  read-only, tiers and requests per minute.
- **[security.md](security.md)**: Identity, OpenIddict (M2M only), RBAC in the style of *permission sets*, where it is enforced.
- **[self-hosting.md](self-hosting.md)**: self-hosting an instance with Docker Compose and Caddy (or with another proxy, or
  without Docker), what to back up, how to update and what the MPL-2.0 license requires.
- **[deployment.md](deployment.md)**: Docker Compose on Coolify and the environment variables table.
- **[errors.md](errors.md)**: catalog of `DF` codes from the metadata compiler and the analyzer.
- **[samples.md](samples.md)**: the five Northwind sample extensions (CRM, support, projects, bookings,
  subscriptions), published in DotFoundry-samples and copied into `tests/Fixtures/` for the tests, which part of the SDK each one exercises and the list of framework gaps to decide the next steps.
- **[languages.md](languages.md)**: language and region per user, translation catalogs, what is translated automatically, `T("…")`,
  the `DF0092` warning and the `dotfoundry-translations` tool.
- **[extension-testing.md](extension-testing.md)**: the `DotFoundry.Testing` kit for extension developers: environment
  with PostgreSQL, sessions with a user and permissions, cards and lists without a UI, actions, jobs, events and the codes
  `DF0300`–`DF0309`.
- **[development.md](development.md)**: local environment, xunit tests and Playwright walkthroughs, conventions, the three repositories, how to
  publish the NuGet packages (tag-triggered workflow with Trusted Publishing) and how to maintain this documentation.
- **[agents/](agents/domain.md)**: configuration of the agent skills (issues in `.scratch/`, triage labels, glossary and ADRs).

Other documents outside `docs/`: [`README.md`](../README.md) (introduction and roadmap),
[`LICENSE`](../LICENSE) (MPL-2.0), [`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md),
[`CONTRIBUTING.md`](../CONTRIBUTING.md), [`SECURITY.md`](../SECURITY.md),
[`CLAUDE.md`](../CLAUDE.md) (rules for anyone working on the code, including Claude sessions),
[`tests/e2e/README.md`](../tests/e2e/README.md) (browser walkthroughs) and
[`templates/DotFoundry.Extension/README.md`](../templates/DotFoundry.Extension/README.md) (extension template).

## Maintenance

The documentation is updated **in the same PR** as the change it describes (2026-10-12). The rule and the list of
which document each type of change touches are in [development.md](development.md#keeping-the-documentation-up-to-date) and in `CLAUDE.md`.
