# Breaking changes between versions

**English** · [Español](../es/sdk/breaking-changes.md)

Other extensions build on yours: they add fields to its tables and things to its pages, subscribe to its events and call
its public classes, and API clients read and write its API pages. A new version that removes or changes something they
use breaks them: an extension that depends on it can no longer be installed with it, and a client gets errors.
`dotnet dotfoundry check` compares every build with the last published version and lists what would break, before the
package is published; the platform checks it again when an installed version is updated.

## Checking against the previous version

```bash
dotnet dotfoundry check                                   # compares with the last version on nuget.org
dotnet dotfoundry check --source https://pkgs.example.com/v3/index.json
dotnet dotfoundry check --baseline 1.4.0                  # a version in the source
dotnet dotfoundry check --baseline ../packages/contoso.sales.1.4.0.nupkg
dotnet dotfoundry check --no-baseline                     # only the model and the APIs
```

After building and compiling the model ([Checking without installing](create-extension.md#checking-without-installing)),
the check looks for the previous version of the extension: the highest stable version in the source that is not higher
than the one being built (a prerelease like `1.5.0-beta` is never a baseline). It downloads that package, compiles its
model with the same dependencies and compares both:

| Option | What it does |
| --- | --- |
| `--source <url or folder>` | Where the published versions are: a NuGet v3 feed or a folder of `.nupkg` files (`DF0345` if it is neither). Default: nuget.org |
| `--baseline <version>` | Compares with that version of the source instead of the highest one |
| `--baseline <file.nupkg>` | Compares with that package, wherever it comes from (for a feed that needs credentials, download the package first) |
| `--no-baseline` | Compares with nothing |

```text
Contoso.Sales.dll: the model compiles without errors (12 tables, 20 pages).
error DF0593 (Contoso.Sales.CustomerCard/Shipping): Page 'CustomerCard' no longer has the element 'Shipping': page extensions in other extensions may place things next to it or change it. Keep it, or give what replaces it that name with .Name("Shipping").
error DF0596: 1 change(s) above break extensions or clients that use version 1.4.0: raise the version to 2.0.0 so they know, or keep what they use.
Contoso.Sales.dll: compared with contoso.sales 1.4.0: 1 breaking change(s).
```

The check ends with exit code 1 when there are errors. When the source has no version up to the one being built (the
first version of the extension), there is nothing to compare and it says so. When the source cannot be read, or the
previous version no longer compiles with this version of the platform, it writes the warning `DF0597` and compares
nothing; with `--baseline` that is an error, because the comparison was asked for.

## What breaks

The comparison looks at the extension's own objects; what it adds to other extensions' tables and pages is checked
against those extensions when they change.

| Change | Code | With a new major version |
| --- | --- | --- |
| A table or a stored field disappears (also by renaming its class or property when it declares no `[Table]`/`[Field]` name), changes its type (except an integer that grows: `short` → `int` → `long`), gets shorter, stops accepting no value, becomes required or stops being stored; the primary key or `DataPerCompany` change; a table or field goes to `[Obsoleted(Removed)]` without having been `[Obsoleted(Pending)]` in a published version | `DF0590` | Still an error |
| A value of the extension's own enum disappears without having been `[Obsoleted]`, or changes its ordinal (always an error: the stored rows would show another value) | `DF0591` | Warning |
| An integration event (`IIntegrationEvent`) disappears, or one of its properties disappears or changes its type | `DF0592` | Warning |
| A page disappears, or one of its named elements (group, part, row, tab), the fields of its groups, its columns or its actions: they are the anchors page extensions use | `DF0593` | Warning |
| An API page disappears (by route and entity set), or one of its properties or actions; a property changes its type or becomes read-only; insert, modify or delete is turned off | `DF0594` | Warning |
| A public type or member disappears or changes its signature (a protected one too, if the type can be derived from) | `DF0595` | Warning |

Adding anything does not break: new tables, fields, values, pages, elements, actions, properties, types and members,
longer fields, an integer that grows, a field that stops being required. Adding a parameter to a public method, even an
optional one, changes its signature: add an overload instead.

## Versions

Extensions follow semantic versioning. A change that breaks what other extensions or clients use needs a new major
version (`1.4.0` → `2.0.0`), or a new minor one before 1.0 (`0.3.2` → `0.4.0`): that is how whoever builds on it or
installs it knows that something they use may be gone ([Dependencies and versions](create-extension.md#dependencies-and-versions)).
With it, `DF0591`–`DF0595` are warnings; without it, they are errors and `DF0596` says which version to use.

`DF0590` is an error with any version: a new major version announces the change, but does not move the data. The data
goes through the obsolescence path below.

## Removing a table or a field

```csharp
// Version 1.5.0: still exists, the UI hides it and an upgrade step moves its data.
[Obsoleted(ObsoleteState.Pending)] public string Fax { get; set; } = "";

// Version 1.6.0, or later: its column is dropped on install.
[Obsoleted(ObsoleteState.Removed)] public string Fax { get; set; } = "";

// A later version: the declaration can go.
```

`Pending` in a published version gives the extensions that use the field one version to stop doing so; `check` refuses
going straight to `Removed` (`DF0590`). Renaming a class or a property without a declared name changes the physical name,
so it is a removal too: declare the old name with `[Table("…")]`/`[Field("…")]` instead
([Physical names](../data.md#physical-names)).

## When an installed version is updated

On validation of a package that updates an installed extension ([Install and upgrade](install-upgrade.md#installing-a-package)),
the installed extensions that depend on it are reloaded against the new version and the model is compiled with all of
them. What they use must still be there: what their code calls (`DF0122`), the anchors of their page extensions, the
fields of their table extensions. Each error names the dependent that breaks and leaves the package *Invalid*:

```text
ERR The installed extension 'contoso.fleet' depends on it and would break: DF0051 'CustomerCardFleet' places 'FleetSize' next to 'Shipping', which CustomerCard does not show.
```

The report also lists, as `WARN`, what the update changes against the installed version that could break extensions or
clients that are not installed in that environment (`DF0590`–`DF0596`). They do not stop the install: `check` reports
them as errors before the package is published.

## In continuous integration

The extension template brings `.github/workflows/check.yml`: on every push and pull request it installs the
`DotFoundry.Tool` of the template's version, runs `dotnet dotfoundry check -c Release` against nuget.org and the tests against a
PostgreSQL service. For a private feed, add `--source <feed>` to the check.
