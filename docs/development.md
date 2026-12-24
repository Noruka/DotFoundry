# Development and testing

**English** · [Español](es/development.md)

How to build, run and test the repository, the code conventions, and how to keep this documentation up to date.

## Requirements

- .NET 10 SDK (Blazor Blueprint 4.1 requires `net10.0`).
- PostgreSQL 18: with Docker, Aspire starts it; without Docker, a local one.
- Node 22 only to rebuild Tailwind (`tools/tailwind`) and for the Playwright walkthroughs (`tests/e2e`).

In a Claude Code cloud session, `.claude/hooks/session-start.sh` installs the SDK, restores `DotFoundry.slnx`,
starts a local PostgreSQL on port 5432 (data in `/tmp/dotfoundry-pg`) and exports `DOTFOUNDRY_TEST_PG`. Outside the cloud it
does nothing.

## Running

With Aspire (PostgreSQL 18 in Docker + web host):

```bash
dotnet run --project src/DotFoundry.Host.AppHost
```

Without Aspire, against a local PostgreSQL (the connection string is in `src/DotFoundry.Host.Web/appsettings.Development.json`; run it
from the host folder, because the content directory matters):

```bash
cd src/DotFoundry.Host.Web
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="https://localhost:7501;http://localhost:5501" dotnet run
```

Sign in with `admin@dotfoundry.local` / `Admin12345678`. Without Aspire, the `dotfoundry` database has to exist before starting (Hangfire
opens it when it registers); the first start creates the schemas in it and then the
`dotfoundry_env_default_production` environment with the `Main` company, without extensions: the home page is the administrator's, with
technical information about the environment. The sample extensions (Acme and the Northwind ones) are installed as packages from the
*Extensions* page; `tests/e2e/install-samples.mjs` packs and installs all of them (see [samples](samples.md)).

## Unit and integration tests

```bash
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

- xunit v3. Without `DOTFOUNDRY_TEST_PG`, the tests that need a database are skipped. The S3 store is tested against a
  compatible service if `DOTFOUNDRY_TEST_S3` is set (for example `http://localhost:5055` with `moto_server -p 5055` from
  `pip install "moto[server]"`, or a MinIO); without it, it is skipped. The database store (`DatabaseFileStorageTests`) and the local disk store are always tested; the test kit keeps the local disk.
- Code that reads text typed by users or administrators (the filter syntax, wildcards, date formulas, private network
  entries) also has property-based tests with FsCheck (`PropertyTests`): generated input, biased towards each syntax's
  own characters, is either accepted or rejected with its documented error, never with another exception. A new parser
  gets its property there.
- A class with a database implements `IClassFixture<PostgresFixture>` and uses **its own extension id per test**
  (each id is a schema). `PostgresFixture` drops the databases it creates at the end.
- `Support/PlatformServices` builds the service container like the host with `AddDotFoundryTestPlatform` from the
  [testing kit](extension-testing.md) (the same registration that an extension's tests use);
  `TestingKitTests` tests the kit itself; `Support/DynamicAssembly` and `TestPackages`
  compile extensions and packages in memory; `Support/DenyTables` simulates permissions.
- The `Northwind.*` sample extensions are referenced: `SampleExtensionsTests` compiles their model and runs through their
  business flows (see [samples](samples.md)); `SamplePackagesTests` also installs them as packages with their
  assembly already loaded in the process, as happens in the host.
- The `Fabrikam.Vehicles` sample is not referenced from the test project: its test package is called
  `Fabrikam.Vehicles.Pkg` so it does not clash with the real assembly.
- If `dotnet test` reports that no test ran, run the assembly directly:
  `dotnet tests/DotFoundry.Tests/bin/Debug/net10.0/DotFoundry.Tests.dll`.

The whole suite in one process can take more than 10 GB of memory. On a smaller machine, run it in parts with
`-class "DotFoundry.Tests.EmailTests"` (repeatable) on the assembly.

There is one test class per area (`MetadataCompilerTests`, `SchemaSynchronizerTests`, `TableServiceTests`,
`PageActionTests`, `RelationsAndFlowFieldsTests`, `ExtensibilityTests`, `EnvironmentsTests`, `SecurityTests`,
`DiagramTests`, `AutoIncrementAndDelayedInsertTests`, `SampleExtensionsTests`, `AnalyzerTests`…).

## Browser walkthroughs

`tests/e2e` has Playwright scripts that sign in to the development host and do what a person would do; they fail on
any console error or 4xx/5xx response and leave screenshots in `OUT` (`out/` by default). All of them sign in with
`signin.mjs`. What each one covers, what seed data it needs and in what order they run is in
[`tests/e2e/README.md`](../tests/e2e/README.md).

```bash
cd tests/e2e && npm install && OUT=out npm run smoke
```

Seed data through `psql` goes into the default environment's database (`dotfoundry_env_default_production`) with
`company_name = 'Main'`. After touching screens, run the area's walkthrough against the development host.

## Conventions

The full rules are in [`CLAUDE.md`](../CLAUDE.md). The main ones:

- Everything in the repository in English (code, comments, messages, tests, scripts, workflows, commits and PRs) except `docs/es/`, the Spanish translation of the documentation; UI texts are written in English with their translation in `Translations/*.es.json`.
- An extension only references `DotFoundry.Sdk`: whatever it needs is declared there as an attribute, base class or interface.
- Physical names in snake_case; no numeric ids; no hand-written migrations; no record API apart from EF Core.
- `UnitOfWorkScope` around every action, never one `DbContext` per circuit.
- UI only with Blazor Blueprint components ([ui.md](ui.md#interface-rules)).
- `.editorconfig` holds the formatting and the analyzer rules the build enforces in `src` and `tools` (unused usings, fields
  and assignments, a cancellation token not passed on, regular expressions not generated at build time…). Warnings are
  errors, so a violation fails the build; `dotnet format` fixes most of them.
- A large class is split into partial files by subject (`MetadataCompiler.Pages.cs`, `ListView.Editing.cs`).
- Every package with its version in `Directory.Packages.props`. After updating Blazor Blueprint, `IconTests` fails if its
  Lucide icons changed and writes the new `Icon.g.cs` next to the test assembly: copy it to `src/DotFoundry.Sdk/Pages/`
  (a removed icon is a breaking change for extensions; see [Icons](sdk/icons-personalization.md#icons)).
- A new error code goes in `MetadataErrorCodes`, in the analyzer if it applies, and in [errors.md](errors.md).

## Workflow

- CI on GitHub (2026-12-04, when the code was opened): every PR and every push to `master` builds, runs the tests and packs (see "Repository quality and security"). Tests are still run locally before pushing; the `tests/e2e` walkthroughs do not run in CI.
- Large developments go in **a single PR** against `master`.
- Release notes (2026-12-04): there is no changelog to edit in pull requests; each GitHub release generates its notes
  from the merged PRs, grouped by label (`.github/release.yml`). The PR title is the line in the notes, so it is a clear
  English summary for whoever upgrades ("Add …", "Fix …"), and each PR gets one category label: `breaking-change` (the
  description says what an extension or instance has to change), `security`, `enhancement`, `bug`, `documentation`,
  `dependencies`, or `ignore-for-release` for version bumps. `.github/workflows/pr-labels.yml` labels a new PR from a branch
  of this repository that has none from its title or its files (only docs: `documentation`; "Fix…": `bug`; "Add…", "Support…", "Allow…", "Show…",
  "Let…": `enhancement`); PRs from forks are labeled by a maintainer; check the labels before releasing. `CHANGELOG.md` is frozen at 0.1.1.
- Deployment is not automatic on merge: the project's instance is redeployed on Coolify when needed
  ([deployment.md](deployment.md)); each self-hosted instance is updated by hand ([self-hosting.md](self-hosting.md)).
- Outside contributions: [CONTRIBUTING.md](../CONTRIBUTING.md); security issues, [SECURITY.md](../SECURITY.md).

## Publishing the packages

License and metadata (2026-12-03: open source under MPL-2.0). The repository code is MPL-2.0 (`LICENSE`);
`templates/` and `tests/Fixtures/` are MIT-0 (their own `LICENSE`), like the DotFoundry-samples and DotFoundry-extension-template repositories, so that what the template generates or what is copied from a sample
belongs to whoever uses it. Third-party notices are in `THIRD-PARTY-NOTICES.md`: a new dependency is added there with its
license, and one that changes license when upgraded stays on the last compatible version (like PDFsharp-MigraDoc 6.2.x).

What is published on NuGet, all with the `DotFoundryVersion` version from `Directory.Build.props`:

| Package | Project |
| --- | --- |
| `DotFoundry.Sdk` (with the analyzer and the code fixes in `analyzers/dotnet/cs`) | `src/DotFoundry.Sdk` |
| `DotFoundry.Metadata`, `DotFoundry.Data`, `DotFoundry.ControlPlane`, `DotFoundry.Runtime`, `DotFoundry.Security` | `src/…`, dependencies of the testing kit |
| `DotFoundry.Testing` | `src/DotFoundry.Testing` |
| `DotFoundry.Templates` | `templates/DotFoundry.Templates.csproj` |
| `DotFoundry.Tool` | `tools/DotFoundry.Cli` |
| `DotFoundry.Translations` | `tools/DotFoundry.Translations` |

By default no project is packed (`IsPackable=false` in `Directory.Build.props`); a project that wants it asks for it in its
`.csproj`. The common metadata (authors, copyright, license, repository, Source Link, icon `packaging/icon.png`,
tags) is set by `Directory.Build.targets` on every package whose id starts with `DotFoundry.`; there is no separate
`.snupkg`, because every assembly carries its PDB embedded (`Directory.Build.props`). The
README of each one is `packaging/readmes/<id>.md`: a new package needs its own or `dotnet pack` fails. The samples
carry MIT-0 and the repository. The `.csproj` only sets `PackageId`, `Description` and `IsPackable`.

### Three repositories (2026-12-04)

| Repository | Content | Reference to DotFoundry |
| --- | --- | --- |
| [DotFoundry](https://github.com/Noruka/DotFoundry) | The framework (`src/`), the tools, the `dotnet new` template, the tests and a test copy of the samples in `tests/Fixtures/` (see [samples](samples.md)). Publishes the packages. | Projects |
| [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) | The sample extensions (`Acme.Customers`, `Fabrikam.Vehicles`, `Northwind.*`), MIT-0. | `DotFoundry.Sdk` package at the `DotFoundryVersion` version from its `Directory.Build.props` |
| [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) | GitHub template repository (*Use this template*): the output of `dotnet new dotfoundry-extension -n MyCompany.MyExtension` plus `rename.sh`, MIT-0. | `DotFoundry.Sdk` and `DotFoundry.Testing` packages |

The template lives here (`templates/`), because it ships in the `DotFoundry.Templates` package and inside `DotFoundry.Tool`;
the template repository is regenerated from it when a version that changes it is released (see below). The three
repositories started without history: the earlier development history is not published.

### Releasing a version

The `.github/workflows/publish.yml` workflow publishes it when a `v<version>` tag is pushed (PRs and pushes to `master`
go through `ci.yml`). It checks that the tag matches `DotFoundryVersion`,
runs the tests against a PostgreSQL 18 service, packs in release mode (`-p:DotFoundryRelease=true`, which
enables Source Link's deterministic build), pushes the packages to nuget.org (the platform first; `--skip-duplicate`
lets the workflow be rerun) and creates the GitHub release with the `.nupkg` files attached and generated notes (*prerelease* if the
version contains a hyphen); if the release was already created by hand on GitHub, it only attaches the packages to it. Rerunning the
workflow uses the tag's code: if it fails because of something fixed on `master`, the tag has to be moved (delete it
and recreate it on the fixed `master`) or another version published.

1. Bump `DotFoundryVersion` in `Directory.Build.props` and the `defaultValue` of `dotfoundryVersion` in
   `templates/DotFoundry.Extension/.template.config/template.json` (packing the template fails if they do not match), in a PR.
   Label this PR `ignore-for-release`. Check that the PRs merged since the last version have their category label.
2. Once merged, create the release on GitHub (*Releases → Draft a new release*, new tag `v0.2.0` on `master`,
   *Generate release notes*, edit the notes if needed and publish), or just tag `master`:
   `git tag v0.2.0 && git push origin v0.2.0`. Either way `publish.yml` runs and the release has the generated notes.
3. When the packages are on nuget.org (a few minutes after pushing them), in DotFoundry-samples bump `DotFoundryVersion`
   and copy the changes from `tests/Fixtures/`; in DotFoundry-extension-template, if the template changed, regenerate it with
   `dotnet new dotfoundry-extension -n MyCompany.MyExtension -p MyCompany` and keep `README.md` (its header), `rename.sh`,
   `LICENSE` and the repository's own files in `.github/` (the generated `.github/workflows/check.yml` goes next to them).

To check the packages locally before tagging, pack like the workflow:

```bash
for p in src/DotFoundry.Sdk src/DotFoundry.Metadata src/DotFoundry.Data src/DotFoundry.ControlPlane \
         src/DotFoundry.Runtime src/DotFoundry.Security src/DotFoundry.Testing \
         templates/DotFoundry.Templates.csproj tools/DotFoundry.Cli tools/DotFoundry.Translations; do
  dotnet pack "$p" -c Release -o artifacts -p:DotFoundryRelease=true
done
```

and build DotFoundry-samples and a new extension from the template against them with
`dotnet build -p:RestoreAdditionalProjectSources=<path>/artifacts` (with their tests: the analyzer flags a physical name that is not
snake_case with `DF0003`). Note: a package restored this way stays in the NuGet cache (`~/.nuget/packages/dotfoundry.*`)
with that version; delete it before testing the published one.

### Trusted Publishing on nuget.org

The workflow uses no stored API key: it requests an OIDC token from GitHub (`permissions: id-token: write`) and the
`NuGet/login` action exchanges it on nuget.org for a temporary key (one hour) that is only valid for that push. What has to be
configured once, outside the repository:

1. On nuget.org, user menu → **Trusted Publishing** → new policy: package owner = the nuget.org account
   that publishes, repository `Noruka` / `DotFoundry`, workflow `publish.yml` (the file name, without path),
   no environment. With a private repository, the policy is active for only 7 days: the first successful login makes it
   permanent; if it expires, it is reactivated from the same page.
2. On GitHub, the repository's *Settings → Secrets and variables → Actions*: secret `NUGET_USER` with the name of that
   nuget.org account (not the email).
3. If the repository is renamed or the workflow file changes, the policy is edited on nuget.org or the login fails.

The `DotFoundry.*` ids are reserved on nuget.org as a prefix of the publishing account (*ID prefix reservation*): it is requested by
email to account@nuget.org with the account name and the `DotFoundry.` prefix. That way no third party publishes packages with
that prefix, and ours show the verified mark.

### Container image

The `image` job of `publish.yml` builds the `Dockerfile` and pushes it to `ghcr.io/noruka/dotfoundry` with the version tag and,
for stable versions, `latest` (self-hosting with `deploy/docker-compose.image.yml`, see [self-hosting.md](self-hosting.md#using-the-published-image)).
The package on GitHub must be public (*Packages → dotfoundry → Package settings → Change visibility*) so it is pulled without signing in.

It can also push the same tags to Docker Hub. Once, outside the repository:

1. On Docker Hub, create the repository (public, for example `<user>/dotfoundry`) and an access token with
   *Read & Write* scope (*Account settings → Personal access tokens*).
2. On GitHub, *Settings → Secrets and variables → Actions*: secrets `DOCKERHUB_USERNAME` (the Docker Hub user) and
   `DOCKERHUB_TOKEN` (the token), and the variable `DOCKERHUB_IMAGE` with the repository (`<user>/dotfoundry`).

Without the `DOCKERHUB_IMAGE` variable the job only pushes to GitHub. The provenance attestation is attached to the GitHub image.

## Repository quality and security

Open-source repository practices (2026-12-04, reviewed against the GitHub community standards and OpenSSF
Scorecard):

| What | Where | Notes |
| --- | --- | --- |
| CI | `.github/workflows/ci.yml` | On every PR and push to `master`: builds `DotFoundry.Host.Web` and the Aspire AppHost, runs `tests/DotFoundry.Tests` against a PostgreSQL 18 service and packs the same as `publish.yml`. A package with a known security advisory breaks the build (`TreatWarningsAsErrors`), in the AppHost too. The *Build and test* check is required in the `master` ruleset. |
| Publishing | `.github/workflows/publish.yml` | See "Releasing a version". Besides pushing the packages, it signs their provenance (`actions/attest-build-provenance`): `gh attestation verify DotFoundry.Sdk.0.2.0.nupkg --repo Noruka/DotFoundry` checks that it came from this repository and from which commit. The same signed provenance is attached to the release as `DotFoundry.<version>.intoto.jsonl`, to verify without the attestations API (`gh attestation verify <package> --bundle DotFoundry.<version>.intoto.jsonl --repo Noruka/DotFoundry`). |
| Documentation site | `.github/workflows/docs.yml` | On every PR that touches the docs, the SDK or the test kit: builds the site with DocFX and fails on any broken link or anchor. On every push to `master`: publishes it to GitHub Pages. See "Documentation site". |
| Scorecard | `.github/workflows/scorecard.yml` | Every push to `master` and every Monday; results in the *Security* tab and in the README badge. Checks that stay low on purpose: *Code-Review* and the approvals part of *Branch-Protection* (one maintainer, PRs merged without a second approval), *Maintained* (repository younger than 90 days) and *Contributors*. *Signed-Releases* counts the `.intoto.jsonl` file of the last five releases; *Fuzzing* is met by the FsCheck property tests. |
| Dependencies | `.github/dependabot.yml` | Weekly PRs for NuGet (grouped by family), actions and Docker. It does not propose new major versions of the `Microsoft.*` and `Npgsql*` packages or of the images (.NET 11, PostgreSQL 19): moving to a new major is a planned migration. PDFsharp-MigraDoc stays on 6.2.x (6.5 is AGPL), Z.Blazor.Diagrams skips 3.0.5 (the .NET 10 SDK ignores its static files; the host's build fails if they are missing) and the pinned `System.Security.Cryptography.*` and `Microsoft.Bcl.Cryptography` packages belong to the OpenIddict group, which sets their minimum version. When an advisory hits a transitive package, pin the fixed version in `Directory.Packages.props` with a comment naming the package that pulls it in and the advisory, and reference it from the project that fails restore (`Microsoft.Bcl.Cryptography` in `DotFoundry.Security`, `Microsoft.Extensions.Validation` in the tests). The `Dockerfile` base images are pinned by digest and Dependabot proposes the new one every week. |
| Actions | all workflows | Pinned by SHA with the version in a comment (Dependabot updates them); read-only permissions by default and write permissions only in the job that needs them; `persist-credentials: false` on checkout; no secret interpolated inside a `run`. |
| Community | `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `SECURITY.md`, `.github/ISSUE_TEMPLATE/`, `.github/pull_request_template.md`, `.github/CODEOWNERS` | Vulnerabilities through GitHub private reporting; questions in Discussions. |
| Changes per version | `.github/release.yml`, `.github/workflows/pr-labels.yml` | The notes of each GitHub release are generated from the merged PRs, grouped by label (see "Workflow"). `CHANGELOG.md` keeps only 0.1.0 and 0.1.1. |

The DotFoundry-samples and DotFoundry-extension-template repositories have their own `ci.yml` (they build and test against
the published package) and their `dependabot.yml`. In the template repository, all of `.github/` is copied to the repositories
created with *Use this template*, so it only holds what is also useful to a new extension; when regenerating it
(see "Releasing a version"), keep `.github/`.

## Keeping the documentation up to date

Rule (2026-10-12): **every PR that changes behavior, architecture, the SDK, the schema,
configuration or the UI updates the documentation in the same PR.** A PR without documentation changes has to be able to
justify that it does not need them (an internal fix that changes nothing visible and no API).

Which document each change touches:

| Change | Document |
| --- | --- |
| New attribute, base class, builder or contract in `DotFoundry.Sdk` | The page of its feature in `docs/sdk/` (guide with example; a new feature gets its own page, linked from [sdk-overview.md](sdk-overview.md) and both `toc.yml`) and, if it is a control or layout, [components.md](components.md) |
| New project, dependency between projects or startup step | [architecture.md](architecture.md) |
| Metadata compiler, `TableService`, queries, actions, events, jobs, queues, extension installation, replaceable services | [runtime.md](runtime.md) |
| System columns, system tables, synchronizer rules, physical names, keys | [data.md](data.md) |
| Screens, navigation, action bar, panels, theme, Blueprint rules | [ui.md](ui.md) |
| Environments, companies, control plane | [environments.md](environments.md) |
| Container per environment, providers, tiers; organization quotas and plans | [hosting.md](hosting.md), [quotas.md](quotas.md) |
| Admin center, organizations and their members, roles per organization or environment | [admin-center.md](admin-center.md) |
| Authentication, permissions, API clients | [security.md](security.md) |
| NuGet extension galleries, SDK compatibility, updates | [galleries.md](galleries.md) |
| Symbols in packages, the symbol feed, `dotnet dotfoundry symbols`, debug sessions, instrumentation, snapshots, `dotnet dotfoundry debug`, `tools/vscode-dotfoundry` | [debugging.md](debugging.md) |
| `dotnet dotfoundry publish`, the `_dev` endpoints, developer tokens and their approval screen, `dotfoundry.json` and the template's `.vscode` files | [developer-publish.md](developer-publish.md) |
| `dotnet dotfoundry check` against a previous version (`ModelCompatibility`, `BaselineCheck`), the compatibility lines of package validation and the template's `.github/workflows/check.yml` | [sdk/breaking-changes.md](sdk/breaking-changes.md) |
| Environment variables, Dockerfile, compose, production startup | [deployment.md](deployment.md) |
| New UI texts or user messages (with their translation in `Translations/*.es.json`), languages or regions | [languages.md](languages.md) |
| Reports: SDK, PDF and Excel engines, request page, inbox | [reports.md](reports.md) |
| Declarative queries: SDK, translation to SQL, drill-down | [queries.md](queries.md) |
| How API pages answer a client: addresses, query options, writes, actions, `$batch`, webhooks, status codes | [api.md](api.md) and [sdk/api-pages.md](sdk/api-pages.md) |
| Outgoing email: mailboxes, connectors, outbox, `IEmail` | [email.md](email.md) |
| File stores, `FileStoreHandler`, file migrations, the private network allow-list | [file-storage.md](file-storage.md) |
| Job queue: entries, scheduling, dispatcher, log, `IJobQueue` | [job-queue.md](job-queue.md) |
| Telemetry: `ITelemetry<T>`, the `DFT` signals, publisher endpoints and their consent | [telemetry.md](telemetry.md) |
| The MCP server: its addresses, the tools generated from API pages, their results and errors | [mcp.md](mcp.md) |
| Questions to the user, page triggers, page state, AssistEdit | [dialogs-triggers.md](dialogs-triggers.md) |
| New `DF` code or new range | [errors.md](errors.md) |
| How to build, test or walk through in the browser | this document and [`tests/e2e/README.md`](../tests/e2e/README.md) |
| New NuGet package, license, third-party dependency | "Publishing the packages" in this document, `packaging/readmes/` and `THIRD-PARTY-NOTICES.md` |
| How a self-hosted instance is set up or updated (compose, proxy, backups) | [self-hosting.md](self-hosting.md) |
| Testing kit for extensions (`DotFoundry.Testing`) | [extension-testing.md](extension-testing.md) |
| Decision that changes a rule | `CLAUDE.md`, with a date, and the area's document |
| Roadmap milestone | [`README.md`](../README.md) |
| Change that breaks the SDK or something an instance user notices | The PR title and description (they become the release notes) and the `breaking-change` label |
| New sample extension, or a gap in the sample list that the framework now covers | [samples.md](samples.md) |

Languages (2026-12-04): the documentation is written in English in `docs/` and in Spanish in `docs/es/`, in the same PR.
Both trees have the same file names and the same headings in the same order (anchors differ, the structure does not), and
each page starts with a link to its twin under the title. A new document is created in both languages and linked from
both indexes; a change to one page is made in its twin too. Error codes go in `errors.md` and `es/errors.md`.

Style: full sentences, dated decisions (ISO dates in English, "2026-12-04"; "4/12/2026" in Spanish), type and file names in
backticks exactly as they are in the code, and links between documents instead of repeating. If a document stops being
true, the old part is fixed or deleted; no "it used to be like this" notes are added unless they explain a decision.
A new document is linked from the index [docs/README.md](README.md) and from the site's sidebar, `docs/toc.yml`.

## Documentation site

The documentation is also published as a website (2026-12-16) at <https://noruka.github.io/DotFoundry/>, built with
[DocFX](https://dotnet.github.io/docfx/) from the same Markdown files, so there is only one copy of each page:

- **Guide** and **Guía (español)**: `docs/*.md` and `docs/es/*.md`, with the sidebars in `docs/toc.yml` and
  `docs/es/toc.yml` (same groups, same order).
- **API reference**: generated from the XML comments of `DotFoundry.Sdk` and `DotFoundry.Testing`, so the `///` comments
  of every public type in those two packages are user documentation. It is read from the built assemblies
  (`src/DotFoundry.Testing/bin/Release/net10.0`).
- The home page and the navigation bar are in `docs/site/` (`index.md`, `toc.yml`, `api/index.md`); the configuration is
  `docfx.json` at the root and the tool version is pinned in `.config/dotnet-tools.json`.
- **Look**: DocFX's `modern` template plus `docs/site/template/public/main.css`, which gives the site the Ember theme
  (the colors of `src/DotFoundry.UI/wwwroot/css/theme.css` converted to sRGB, light and dark) and the Inter font; the logo
  and favicon are the app's `src/DotFoundry.UI/wwwroot/favicon/favicon.svg`. A change to the theme colors updates that file too.

To preview it locally:

```bash
dotnet build src/DotFoundry.Testing -c Release
dotnet tool restore
dotnet docfx docfx.json --serve          # http://localhost:8080; add --warningsAsErrors to check links like CI
```

Links between pages stay relative (`sdk/tables.md#declare-a-table`), as on GitHub; the build resolves them and
fails on a missing page or anchor. A new page in `docs/` goes in both `toc.yml` files as well as both indexes.
`.github/workflows/docs.yml` publishes the site on every push to `master`; it needs **Settings → Pages → Source: GitHub
Actions** in the repository, set once.

### README screenshots

The animation and the screenshots at the top of the README live in `.github/assets/` (left out of the container image by
`.dockerignore` and copied to the site as resources by `docfx.json`). Each screenshot has a `-light` and a `-dark` file;
the README shows the one that matches the reader's GitHub theme with `<picture>`. They are taken from the development
host with the Acme sample installed and demo customers (`example.com` addresses) in the `Main` company, at 1440×860 for
the screenshots and 1280×760 for the animation, recorded with Playwright and converted to GIF with `ffmpeg` (10 fps, 960
px wide, under 4 MB). Retake them when the look of lists, cards or home pages changes noticeably.
