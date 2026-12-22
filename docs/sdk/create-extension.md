# Create an extension

**English** · [Español](../es/sdk/create-extension.md)

An extension is a C# project that references only `DotFoundry.Sdk` and declares its tables, pages and logic with
attributes, base classes and interfaces. It is distributed as an ordinary `.nupkg` (`dotnet pack`), whose **package id is
the extension id** (`[assembly: Extension("acme.sales")]` ↔ `<PackageId>acme.sales</PackageId>`). This page covers creating
the project, how it is laid out and how it declares its dependencies; [Install and upgrade](install-upgrade.md) covers
getting it into an environment. For a guided first extension, follow [Getting started](../getting-started.md).

## Create the project

The short way is the `dotnet dotfoundry new` wizard (tool `tools/DotFoundry.Cli`, package `DotFoundry.Tool`):
it asks for the extension's details, shows a summary and creates it with the `dotfoundry-extension` template, which ships inside
the tool (always the same version; there is no need to install `DotFoundry.Templates`). With the packages published on
nuget.org, `dotnet tool install -g DotFoundry.Tool` and `dotnet dotfoundry new` are enough. Without a terminal, the
[DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) template repository (*Use this template* on
GitHub and `./rename.sh Contoso.Sales`) gives the same result as the template with its default values. To test with packages
built locally (before publishing a version):

```bash
for p in Sdk Metadata Data ControlPlane Runtime Security Testing; do
  dotnet pack src/DotFoundry.$p -c Release -o ./nupkgs              # the SDK and the test kit (and what it brings)
done
dotnet pack tools/DotFoundry.Cli -c Release -o ./nupkgs           # the wizard (DotFoundry.Tool.0.6.0.nupkg)
dotnet tool install -g DotFoundry.Tool --add-source ./nupkgs      # or without -g, in a dotnet-tools.json in the repository
dotnet dotfoundry new                                             # asks for everything
```

| Question | Option | Default | Rule |
| --- | --- | --- | --- |
| Project name (namespace) | `[name]`, `-n`, `--name` | — (required) | Letters, digits and `_` separated by dots: `Contoso.Sales` (`DF0340`) |
| Display name | `--display-name` | The name | `Name` of `[Extension]` |
| Extension id (package id) | `--id` | The name in lowercase | Lowercase letters and digits separated by `.`, `-` or `_`, 63 characters at most (the schema is derived from it); `dotfoundry.*` belongs to the platform (`DF0341`) |
| Publisher | `--publisher` | The first part of the name (`Contoso`) | Package `Authors` |
| Version | `--version` | `1.0.0` | `major.minor.patch` with an optional fourth number, no suffixes (`DF0342`) |
| Description | `--description` | "A DotFoundry extension." | Package `Description` and first line of the README |
| Sample tables and pages | `--sample [true\|false]`, `--no-sample` | Yes | Without them, only `App.cs`: the extension starts empty |
| Test project | `--tests [true\|false]`, `--no-tests` | Yes | `<Name>.Tests` with the [test kit](../extension-testing.md) |
| Folder | `-o`, `--output` | `./<Name>` | It cannot exist with content (`DF0343`) |
| Source of the DotFoundry packages | `--source` | Empty (nuget.org) | An existing folder or an http(s) address (`DF0345`): writes a `nuget.config` that adds it |
| Instance to publish to while developing | `--dev-url` | `https://localhost:7501` | An http(s) address (`DF0524`); the `local` target of `dotfoundry.json` |
| Sandbox to publish to | `--dev-environment` | `default/sandbox` | `organization/environment` (`DF0524`); see [Publishing to a sandbox](../developer-publish.md) |
| — | `--dotfoundry-version` | The tool's version | Version of `DotFoundry.Sdk` and `DotFoundry.Testing` that are referenced |

What comes on the command line is not asked and, if it is wrong, is an error (`error DF0342: …`, exit code 1; 2 if
the option does not exist, `DF0347`). With `--yes` or redirected input it asks nothing: whatever is missing takes its default
value and the name is required (`DF0346`). An invalid answer is asked again. The texts come out in Spanish
when the UI culture is Spanish (`LANG=es_ES.UTF-8`) and in English otherwise.

```bash
dotnet dotfoundry new Contoso.Sales --publisher "Contoso Ltd" --version 1.0.0 --no-sample --source ./nupkgs --yes
cd Contoso.Sales
dotnet build                                                    # also leaves the .nupkg in bin/Debug
dotnet test --project Contoso.Sales.Tests                       # with DOTFOUNDRY_TEST_PG, the database ones too
dotnet pack -c Release                                          # contoso.sales.1.0.0.nupkg
```

The project builds with `<DebugType>embedded</DebugType>`: the symbols travel inside the assembly, so errors in an
environment show file and line and the extension can be debugged. A package without symbols is installed with a
warning (`DF0430`). To restore exactly what an environment runs, or to record what the extension does in an environment and replay it in
VS Code, see [Debugging extensions](../debugging.md).

To create from the `dotnet new` template without the wizard (the same details are its parameters: `--id`, `--displayName`,
`--publisher`, `--extensionVersion`, `--description`, `--sample`, `--tests`, `--dotfoundryVersion`):

```bash
dotnet pack templates -c Release -o ./nupkgs                    # the template (DotFoundry.Templates.0.6.0.nupkg)
dotnet new install ./nupkgs/DotFoundry.Templates.0.6.0.nupkg
dotnet new dotfoundry-extension -n Acme.Sales                       # tables, lists, cards and their test project
cd Acme.Sales && dotnet new nugetconfig && dotnet nuget add source ../nupkgs -n local
```

While the packages are not in a feed, the `./nupkgs` folder acts as the source in the project's `nuget.config`. The
`<Name>.Tests` project uses the [test kit](../extension-testing.md): it checks the model and the package without a database and, with the
sample, installs the extension in a test PostgreSQL to use its cards and lists.

## Checking without installing

`dotnet dotfoundry check`, run in the extension's folder, builds the project and compiles
the extension's model as the platform will (the dependencies, the DLLs with `[Extension]` in the output folder) and lists
the `DF` errors with their type, without a database or host; it ends with exit code 1 if there is any. With no argument it
looks for the extension project in the current folder: the only `.csproj` there or, in a folder with several projects
(a solution), the only one in it or its subfolders that references `DotFoundry.Sdk` and not `DotFoundry.Testing`. It also
takes a folder, a `.csproj` or an already built `.dll` (`dotnet dotfoundry check Contoso.Sales`), `-c Release` to build
and check another configuration (default `Debug`) and `--no-build` to check the last build. `DF0348` means that it found
no project, the build failed, or the DLL is not an extension. It is useful in the extension's build process before
uploading the package.

Then it compares the build with the last version published on nuget.org (or the feed of `--source`, or the package of
`--baseline`) and fails if something that other extensions or API clients use is gone without a new major version, or if
a table or field would lose data (`DF0590`–`DF0597`); `--no-baseline` skips it. See
[Breaking changes between versions](breaking-changes.md). The template's `.github/workflows/check.yml` runs it on every
push and pull request.

## Publishing to a sandbox in one step

The project also has a `dotfoundry.json` with the sandbox it is published to
and the VS Code tasks for it: `dotnet dotfoundry publish` checks, packs, uploads and installs it (signing in through the
browser the first time), and F5 does the same and attaches the debugger. See
[Publishing to a sandbox from the editor](../developer-publish.md).

The wizard is tested in `CliTests`: the arguments, the rules, the questions with typed answers and the extension created
end to end with the repository's template (`--template`, an internal option for that).

## Project structure

An extension project keeps **one object per file**, in a **folder per object type**, and the type goes in the file name
before `.cs`. The template, the wizard and the sample extensions follow it; the platform does not check it
(the compiler only sees classes), but a shared layout makes any extension easy to find one's way around:

```text
Contoso.Sales/
  App.cs                               [assembly: Extension(...)] and other assembly attributes
  SalesStartup.Startup.cs              IExtensionStartup
  Tables/Customer.Table.cs
  TableExtensions/CustomerLoyalty.TableExt.cs
  Pages/CustomerList.Page.cs
  Pages/CustomerCard.Page.cs
  PageExtensions/CustomerCardLoyalty.PageExt.cs
  Enums/CustomerKind.Enum.cs
  ...
  Translations/Contoso.Sales.es.json
  Icons/loyalty-card.svg
```

| Object | Base type or attribute | Folder | File suffix |
| --- | --- | --- | --- |
| Table | `TableEntity`, `SetupTable` (also virtual tables and the options of a report or dialog) | `Tables/` | `.Table.cs` |
| Table extension | `TableExtension<T>` | `TableExtensions/` | `.TableExt.cs` |
| Page | `ListPage<T>`, `CardPage<T>`, `ListPartPage<T>`, `FactBoxPage<T>`, `ApiPage<T>`, `SetupPage<T>`, `WizardPage<T>`, `WorksheetPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>`, `DiagramPage<T>` | `Pages/` | `.Page.cs` |
| Page extension | `PageExtension<T>`, or a class with `[ExtendsPage]` that adds actions | `PageExtensions/` | `.PageExt.cs` |
| Enum | C# `enum`, `ExtensibleEnum<T>` | `Enums/` | `.Enum.cs` |
| Enum extension | `[ExtendsEnum]` | `EnumExtensions/` | `.EnumExt.cs` |
| Role Center | `RoleCenter` | `RoleCenters/` | `.RoleCenter.cs` |
| Widget | `CueWidget<T>`, `ChartWidget<T>`, `ListWidget<T>`, `LinksWidget`, `ValueWidget<T>` | `Widgets/` | `.Widget.cs` |
| Report | `ReportDefinition`, `ReportDefinition<TOptions>` | `Reports/` | `.Report.cs` |
| Usage category | `UsageCategoryDefinition` | `UsageCategories/` | `.UsageCategory.cs` |
| Query | `QueryDefinition<TRow>` | `Queries/` | `.Query.cs` |
| Query row | `QueryRow` | `Queries/` | `.QueryRow.cs` |
| Permission set | `PermissionSetDefinition` | `PermissionSets/` | `.PermissionSet.cs` |
| Integration event | `IIntegrationEvent` (a `record`) | `Events/` | `.Event.cs` |
| Event subscriber | A class with `[EventSubscriber]` methods (table, page action or integration events) | `EventSubscribers/` | `.EventSubscriber.cs` |
| Job | `IJob` | `Jobs/` | `.Job.cs` |
| Error fix | `IErrorFix` (see [Errors and protected work](protected-work-errors.md#fixes-ierrorfix)) | `ErrorFixes/` | `.ErrorFix.cs` |
| Notification handler | `INotificationHandler` (see [Notifications](notifications.md#buttons-that-run-code-inotificationhandler)) | `NotificationHandlers/` | `.NotificationHandler.cs` |
| Install and upgrade | `ExtensionLifecycle`; an upgrade step class it calls | `Lifecycle/` | `.Lifecycle.cs`, `.Upgrade.cs` |
| Interface | `interface` (a service contract, the interface of an extensible enum) | `Interfaces/` | `.Interface.cs` |
| Service and other code | A service implementation, an implementation of an enum interface, a static helper | `Services/` | `.Service.cs` |
| Startup | `IExtensionStartup` | Project root | `.Startup.cs` |
| Translations | `{Assembly}.{language}.json` | `Translations/` | `.es.json`, … |
| Icon | An SVG file (see [Icons](icons-personalization.md#icons)) | `Icons/` | `.svg` |

The file is named after its class: `CustomerCard.Page.cs` holds `CustomerCard`. Rules that go with it:

- **Folders do not change the namespace**: every class stays in the project's root namespace (`Contoso.Sales`), so
  moving a file between folders never breaks another extension or a test that uses it.
- **One object per file.** A type that only exists as part of another object's signature (the record a service
  interface returns, for example) goes in that object's file; anything that other objects use gets its own file.
- **The name says what it is**: lists end in `List`, cards in `Card`, parts in `Part`, FactBoxes in `FactBox`, API pages
  in `Api`, permission sets in `Permissions`, jobs in `Job`. A page extension is named after the page it extends plus
  what it adds (`CustomerCardFleet`).
- `App.cs` stays at the root with `[assembly: Extension]` and any other assembly attribute.

## Dependencies and versions

An extension's dependencies and versions:

```csharp
[assembly: Extension("northwind.helpdesk", Name = "Northwind Helpdesk", Dependencies = ["northwind.crm>=1.0"])]
[assembly: AssemblyVersion("1.2.0")]
```

- `ShowMyCode = false` in the same attribute hides the extension's code from the environment's symbol feed: whoever
  downloads it to build on it gets only its structure, without method bodies or symbols ([Debugging extensions](../debugging.md)).
- `Telemetry` and `TelemetryHeaders` declare the OpenTelemetry endpoint of the publisher, which receives the extension's
  telemetry once each instance's staff allow it ([Telemetry](../telemetry.md#declaring-your-endpoint)).
- Each dependency is the id of another extension and, optionally, `>=` and its minimum version, from 2 to 4 numbers (`1.2`,
  `1.2.0` and `1.2.0.0` are the same). Without a version any is valid. A malformed, repeated or self-referencing one is
  `DF0290` (also in the analyzer); a missing one or one older than the minimum, `DF0291`; a cycle, `DF0292`.
- The extension's version is that of its assembly (`AssemblyVersion`, the one the lifecycle also uses). The
  package's (`<Version>` in the `.csproj`) must match in the numbers; it can carry a prerelease suffix
  (`1.2.0-beta1`), which with equal numbers is earlier, as in NuGet.
- **No downgrades**: a package with a lower version than the installed one is *Invalid*. To go back, publish
  a new version with the previous code.
- **The same version** is accepted with a warning (WARN), to reinstall a rebuilt package without changing the number; its
  upgrade code does not run because the version does not increase.
- A new version of an extension that others depend on is validated and installed together with them: if one needs a
  higher minimum version (`ERR The installed extension '…' needs …`) or stops compiling with the new one, the package is
  *Invalid*.
- On startup, a package whose dependency is missing or older than the minimum is not loaded (it stays *Failed* with the reason)
  and the rest of the environment starts anyway.

## Trying it with a sample

The sample extensions in `tests/Fixtures` are ordinary extension projects: pack one and upload it to an environment
(see [Install and upgrade](install-upgrade.md)), or browse them in [Sample extensions](../samples.md).

```bash
dotnet pack tests/Fixtures/Fabrikam.Vehicles -c Release -o ./nupkgs    # fabrikam.vehicles.1.0.0.nupkg
```
