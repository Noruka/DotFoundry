# DotFoundry: notes for working on the code

These are the rules that are easy to break without noticing. The design and every subsystem are described in `docs/`
(index in `docs/README.md`, in English; Spanish translation in `docs/es/`); read the document of the area you touch
before changing it. Decisions recorded with a date in `docs/` are the project's architecture decisions: if a change
contradicts one, say so explicitly.

## Language and style

- Everything in the repository is in English: identifiers, comments, error and log messages, tests, scripts, workflows,
  commit messages and pull requests. Comments explain why, never what the code already says; no dates, history or
  plan references in comments.
- The documentation is bilingual: English in `docs/` (the reference) and Spanish in `docs/es/`, with the same file names,
  the same headings in the same order and a language link under each title. Both are written in the same pull request.
- UI texts are written in English (the English text is the key) and every new one gets its Spanish translation in
  `Translations/*.es.json` (`docs/languages.md`). In Razor, every text goes through `@T("…")`.
- No mention of other business platforms or their languages in code, docs, UI or commits: describe the behaviour itself.
  SDK names such as FlowField, FactBox or RoleCenter are kept as they are.
- No personal names, domains, emails or instance data in the repository; examples use `example.com`.

## Documentation

- **Every change updates the documentation in the same pull request, in both languages**: the document of the area
  that changes in `docs/` and its twin in `docs/es/` (the "Keeping the documentation up to date" table in
  `docs/development.md` says which), `docs/errors.md` and `docs/es/errors.md` for a new `DF` code, and both indexes and both `toc.yml` (the site's sidebars) for a
  new document. A page in one language without its twin is not finished. A pull request without doc changes must be
  able to justify that nothing visible and no API changed.
- The docs are also published as a website (`docfx.json`, `.github/workflows/docs.yml`, `docs/development.md`,
  "Documentation site"), whose build fails on a broken link or anchor. Its API reference comes from the `///` comments of
  `DotFoundry.Sdk` and `DotFoundry.Testing`: write them for extension developers.
- Before opening the pull request, re-read what you changed in `docs/` and `docs/es/` against the code and against each
  other (both languages say the same thing): the docs describe `master`, not the history.
- There is no changelog to edit: the release notes are generated from the merged pull requests (`.github/release.yml`).
  The pull request title is the line in the notes, so it is a clear English summary for whoever upgrades ("Add …",
  "Fix …"), and the pull request gets one category label: `breaking-change` (the description says what an extension or
  instance has to change), `security`, `enhancement`, `bug`, `documentation` or `dependencies`; `ignore-for-release` for
  release bumps.

## Architecture rules

- An extension references only `DotFoundry.Sdk`. No EF Core, Blueprint or runtime types in that library: whatever an
  extension needs is declared there as an attribute, base class or interface.
- Tables and fields are identified by their physical PostgreSQL name: the C# name in snake_case unless
  `[Table("…")]`/`[Field("…")]` gives another. No numeric ids and no hidden id: renaming the physical name (also by
  renaming a class or property without a declared name) needs an upgrade step that moves the data. Object class names
  are unique in an environment whatever the namespace, and table extension fields cannot reuse a field name of the table.
- No hand-written migrations: `SchemaSynchronizer` applies additions and widenings and rejects destructive changes. A
  destructive change goes through `[Obsoleted]` plus an upgrade step. (The security schema is the exception: classic EF
  migrations in `DotFoundry.Security/Model/Migrations`.)
- No separate record API: data access is EF Core and LINQ, plus `Validate`, `TestField`, the `TableEntity` save hooks
  (`OnInsert`/`OnModify`/`OnDelete` and their `…Async(IDataContext, …)` versions) and the per-field rules and change
  reactions of `IValidations<T>`. No `Init`: defaults come from C#.
- Transactions: a `UnitOfWorkScope` around every action (Blazor event handler, OData request, job) with its own
  `DbContext` from `IDbContextFactory`, never one `DbContext` per circuit. No exception: save and commit on close;
  exception: rollback and the error reaches the UI. Queries from `IDataContext` see pending changes; do not call
  `SaveChangesAsync` between a change and its query.
- Extension code always runs inside an `ExtensionExecution`; use `FieldMetadata.Key`, `field.GetValue(entity)` and
  `Page.Table.Field(…)`, never `Property.Name`/`Property.GetValue` directly (table extension fields are `Class.Property`).
- The UI is generated from metadata (`PageHost`): never a Razor page per entity, and system screens are ordinary
  extension pages over virtual tables, never hand-written Razor.
- Every table is per company unless `[Table(…, DataPerCompany = false)]`.
- Every package version is pinned in `Directory.Packages.props`. PDFsharp-MigraDoc stays on 6.2.x (6.5 is AGPL). A new
  dependency goes into `THIRD-PARTY-NOTICES.md` with its license.

## UI rules

- Only Blazor Blueprint components (`Bb*`), used as their documentation says (check the Blueprint docs before using one).
  No custom HTML or CSS apart from the theme: text with `BbTypography*`, lists with `BbItem*`, button bars with
  `BbButtonGroup`; the only bare elements allowed are layout containers (`<div class="flex …">`, `<main>`, `<footer>`).
  Accepted exceptions: the Z.Blazor.Diagrams stylesheet, the PDF preview `iframe` and the inline SVG of extension icons
  (`Shared/AppIcon`).
- Icons: in SDK code and pages always a constant (`Icon.Check`, an extension's `ExtensionIcons.X`), never text; in the
  UI, an icon that comes from metadata is drawn with `AppIcon` (it also draws extension icons), fixed ones with `LucideIcon`.
- Tailwind utilities are written without prefix; `tools/tailwind` (`npm install` once, `npm run build`) regenerates
  `src/DotFoundry.UI/wwwroot/css/app.css`, which is committed (the Docker image has no Node). `bb:` classes are the
  library's own and are not used in app markup.
- Colors come from `src/DotFoundry.UI/wwwroot/css/theme.css` (OKLCH variables, light and dark). To change the look,
  change the variables, not the components.
- Every page has its own readable URL under the environment prefix (`/{tenant}/{environment}/…`, `PageRoutes`); opening
  anything navigates (`PageNavigation`), filters go in the query string. No side menu: Ctrl+K lists pages with a usage
  category.
- Action bar: `Shared/ActionBar` with `Shared/ActionGroup` sections (`Position` 10 filters, 20 New, 30 selection, 40/41
  page actions, 50 Back), hidden with `Visible="false"`, never `@if`; flat `Ghost`/`Small` buttons in one row that must
  fit at 1280 px; icons with tooltips on the right (`Trailing`).
- Saving is automatic (no Save button); lists are read-only until "Edit list"; every data grid is paginated or virtualized
  (never a full table load); full width everywhere (no `max-w-*`).

## Error codes

- Codes are `DFxxxx`. Compiler codes are the same in `MetadataErrorCodes` and in the analyzer (and
  `AnalyzerReleases.Unshipped.md`); runtime codes live in their area's `…Errors` class. Every code is listed in
  `docs/errors.md`.
- Each area owns a range of ten; a new code takes the next free one in its area's range, and a new area takes the next
  free range (the taken ranges are in `docs/errors.md`).

## Tests

- `DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests`.
  A test class with a database implements `IClassFixture<PostgresFixture>` and uses its own extension id per test (each
  id is a schema). In a Claude Code cloud session, `.claude/hooks/session-start.sh` installs .NET 10 and starts a local
  PostgreSQL.
- Extension projects (the template, the samples) keep one object per file in a folder per object type with the type in
  the file name (`Tables/Customer.Table.cs`, `Pages/CustomerCard.Page.cs`); the table is in `docs/sdk/create-extension.md`,
  "Project structure".
- The sample extensions live here only as a test copy in `tests/Fixtures/` (project references, not published); a change
  to a sample goes there in the pull request and to the DotFoundry-samples repository when the version is released.
- Browser walkthroughs: `tests/e2e` (Playwright, see its README). Run `install-samples.mjs` first (the host ships no
  samples) and the walkthroughs of the screens you touched against the development host.
- The Aspire AppHost references the web host by path (`AddDotnetProject`), not with a `ProjectReference`; CI builds both.
- Blazor Blueprint's XML docs are available offline in
  `~/.nuget/packages/blazorblueprint.components/<version>/lib/net10.0/BlazorBlueprint.Components.xml`.

## Repositories, CI and releases

- Three repositories: this one (framework, tools, `dotnet new` template, tests), DotFoundry-samples and
  DotFoundry-extension-template (regenerated from `templates/`). See `docs/development.md`, "Three repositories".
- CI (`.github/workflows/ci.yml`) builds, tests and packs every pull request and push to `master`. Actions are pinned by
  SHA with the version in a comment; workflows get read-only permissions by default.
- `publish.yml` publishes to nuget.org when a `v*` tag matching `DotFoundryVersion` (`Directory.Build.props`) is pushed,
  with Trusted Publishing; the template's `dotfoundryVersion` must match too.
- Licenses: MPL-2.0 for the repository, MIT-0 for `templates/` and `tests/Fixtures/`.

## Agent skills

### Issue tracker

Issues are Markdown files in `.scratch/<feature>/` inside the repository. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default labels (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`), written in the
`Status:` line of each issue. See `docs/agents/triage-labels.md`.

### Domain docs

A single context: `GLOSSARY.md` and `docs/adr/` at the root, plus `docs/`. See `docs/agents/domain.md`.
