# Acme.Template

EXTENSION_DESCRIPTION

<!--#if (sample) -->
It declares tables (`Tables/Item.Table.cs`, `Tables/ItemCategory.Table.cs`) and pages (`Pages/ItemList.Page.cs`,
`Pages/ItemCard.Page.cs`…) with C# attributes; the platform creates the schema and renders the list and the card.
`Item.CategoryCode` is a relation (`[TableRelation]`: a foreign key and a dropdown with search) and
`ItemCategory.ItemCount` is a FlowField (`[Computed]` + `Count<Item>(…)` in `IComputedFields<T>`: a subquery, no column). The
`[PageAction]` methods of a page are its actions: they appear in the action bar (promoted) or in their area's menu, run
in their own transaction and receive the selection or the row.
<!--#else -->
The extension starts empty: `App.cs` declares its identity. Tables (classes with `[Table]` that inherit from
`TableEntity`) and pages (`ListPage<T>`, `CardPage<T>`…) are declared with C# attributes, and the platform creates the
schema and renders the list and the card. The guide is in the DotFoundry documentation, "Installable extensions".
<!--#endif -->

## Project structure

One object per file, in a folder per object type, and the type in the file name: `Tables/Item.Table.cs`,
`Pages/ItemCard.Page.cs`. Add new objects the same way:

| Object | Folder | File |
| --- | --- | --- |
| Table (`TableEntity`, `SetupTable`) | `Tables/` | `Item.Table.cs` |
| Table extension (`TableExtension<T>`) | `TableExtensions/` | `CustomerLoyalty.TableExt.cs` |
| Page (list, card, part, FactBox, API, wizard…) | `Pages/` | `ItemCard.Page.cs` |
| Page extension (`PageExtension<T>`, `[ExtendsPage]`) | `PageExtensions/` | `CustomerCardLoyalty.PageExt.cs` |
| Enum (C# `enum`, `ExtensibleEnum<T>`) | `Enums/` | `ItemType.Enum.cs` |
| Enum extension (`[ExtendsEnum]`) | `EnumExtensions/` | `LoyaltyItemType.EnumExt.cs` |
| Role Center | `RoleCenters/` | `WarehouseRoleCenter.RoleCenter.cs` |
| Widget (cue, chart, list, links) | `Widgets/` | `ItemsCue.Widget.cs` |
| Report | `Reports/` | `PriceListReport.Report.cs` |
| Query and its row | `Queries/` | `ItemSales.Query.cs`, `ItemSalesRow.QueryRow.cs` |
| Permission set | `PermissionSets/` | `ItemsPermissions.PermissionSet.cs` |
| Integration event | `Events/` | `ItemBlocked.Event.cs` |
| Event subscriber | `EventSubscribers/` | `ItemEvents.EventSubscriber.cs` |
| Job | `Jobs/` | `RecalculatePricesJob.Job.cs` |
| Error fix (`IErrorFix`) | `ErrorFixes/` | `UnblockItem.ErrorFix.cs` |
| Notification handler (`INotificationHandler`) | `NotificationHandlers/` | `RaiseCreditLimit.NotificationHandler.cs` |
| Install and upgrade (`ExtensionLifecycle`) | `Lifecycle/` | `ItemsLifecycle.Lifecycle.cs` |
| Interface | `Interfaces/` | `IPricing.Interface.cs` |
| Service or other code | `Services/` | `Pricing.Service.cs` |
| Startup (`IExtensionStartup`) | root | `ItemsStartup.Startup.cs` |
| Translations | `Translations/` | `Acme.Template.es.json` |

Folders do not change the namespace: every class stays in the project's root namespace. The full convention is in the
DotFoundry documentation, "Installable extensions", "Project structure".

```bash
dotnet pack -c Release          # produces bin/Release/acme.template.EXTENSION_VERSION.nupkg
```

`dotnet build` also leaves the package in `bin/Debug`, which is the one the tests check.

While developing, publish to the sandbox of `dotfoundry.json` in one step: it checks, packs, uploads and installs the
extension (the first time, the browser opens to sign in and allow it). In VS Code, F5 does the same and attaches the
debugger; in Rider or Visual Studio, run the **DotFoundry: publish** profile.

```bash
dotnet dotfoundry publish        # or Ctrl+Shift+B / F5 in VS Code
```

For other environments, upload the `.nupkg` on the **Extensions** page (`Ctrl+K` → Extensions) of your DotFoundry environment: it is validated
in the background and, if valid, installed without a restart.

## Tests

`Acme.Template.Tests` (unless you created the project with `--tests false`) tests the extension with the
`DotFoundry.Testing` kit and xUnit v3. `ModelTests` needs nothing: it checks that the model compiles without `DF`
errors and that the `.nupkg` passes the same validation as on **Extensions**.
<!--#if (sample) -->
`ItemTests` installs the extension on a real platform, with a fresh database per test class in the PostgreSQL given by
`DOTFOUNDRY_TEST_PG` (a connection that can create databases), and uses the pages the way a person would: it opens the
card, fills in fields (each one is validated on leaving it, as in the web UI), runs list actions and checks what was
saved.
<!--#else -->
Database tests (a class that inherits from `DotFoundryTestEnvironment`, on the PostgreSQL given by `DOTFOUNDRY_TEST_PG`)
can be added once the extension has tables and pages.
<!--#endif -->

```bash
export DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres"
dotnet test --project Acme.Template.Tests
```

Without `DOTFOUNDRY_TEST_PG`, the database tests are skipped (`DF0300`) and the model tests still run. The full guide
to the kit (sessions with a user and permissions, clock, replaced services, jobs, events and the codes
`DF0300`–`DF0309`) is in the DotFoundry documentation, "Extension testing".

## Continuous integration

`.github/workflows/check.yml` runs on every push and pull request: it installs the DotFoundry tool, runs
`dotnet dotfoundry check -c Release` and the tests against a PostgreSQL service. The check compiles the model like the
platform, checks the APIs the extension uses and compares it with the last version published on nuget.org: removing
or changing something that other extensions or API clients use fails unless the major version goes up, and a table or
field that would lose data fails always. Before the first version is published there is nothing to compare; for a private
feed, add `--source <feed URL>` to the check. The DotFoundry documentation, "Breaking changes between versions", has the
details.

## Translations

Texts are written in English, and that English text is the translation key: captions of tables, fields, pages and
actions, page groups and tooltips, and messages. Each language is a file `Translations/{Assembly}.{language}.json`
(here `Translations/Acme.Template.es.json`), a flat object `{ "English text": "translation" }`; the `DotFoundry.Sdk`
package embeds it in the assembly without touching the `.csproj`. Anything missing is shown in English.

Captions and page texts are translated automatically from the metadata. Messages (exceptions, action notifications)
go through `T("…", args)` with `using static DotFoundry.Globalization.Translations;`, using `{0}` placeholders instead
of string interpolation: `T("Item {0} is blocked.", item.No)`.

The SDK tool `dotfoundry-translations` (a dotnet tool, package `DotFoundry.Translations`) creates or updates the file
from the compiled assembly and the `T` calls, keeping existing translations; with `--check` it writes nothing and fails
if any text is left untranslated:

```bash
dotnet build
dotfoundry-translations . --lang es           # adds new texts with an empty value
dotfoundry-translations . --lang es --check   # for the build or the tests
```
