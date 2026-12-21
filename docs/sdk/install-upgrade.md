# Install and upgrade

**English** · [Español](../es/sdk/install-upgrade.md)

A package goes through the same cycle in every environment: it is uploaded (or downloaded from a gallery), validated,
installed and, later, replaced by a newer version or uninstalled. The extension takes part in that cycle with an
`ExtensionLifecycle` class that seeds data on install and migrates it on upgrade.

## Installing a package

A package reaches the environment in two ways: uploaded by hand, as follows, or downloaded from a NuGet gallery (nuget.org or a
private feed) from **Extension gallery**, which also shows versions and updates; see
[Extension galleries](../galleries.md). What is downloaded enters step 2 of this same cycle and, if validation finds it
valid, is installed automatically.

1. `Ctrl+K` → **Extensions** (page `ExtensionPackageList`, address `extensions`) and **Upload**, which asks for the `.nupkg`
   (up to 32 MB).
2. It is stored in the tenant's `dotfoundry.extension_package` table and a Hangfire job (`validation` queue) validates it:
   package format, an assembly with `[assembly: Extension]`, id equal to the package's, reference to
   `DotFoundry.Sdk`, installed dependencies and metadata that compiles together with what is already installed (`DF0001`...).
   A package cannot use an id starting with `dotfoundry.` nor carry an assembly with a reserved name (`System.*`,
   `Microsoft.*`, `DotFoundry.*`, a library the host provides): reference the NuGet package instead of copying its DLL
   (`DF0121`). Packages are uploaded in an environment, never in the Admin center (`DF0128`).
   If the only APIs outside the allow-list are in libraries the package brings, it waits in *Needs consent*: platform
   staff read the report and click **Consent to libraries** for that version (`DF0410`, see
   [security](../security.md#libraries-the-package-brings-consent)).
   The list re-reads itself while the package is being validated; the report stays on the row ("Reports" → "Validation report").
   A package compiled against a `DotFoundry.Sdk` newer than the platform's (it uses an attribute, a class or
   a member that does not exist here) ends up *Invalid* with the missing type: the platform must be updated before
   installing it. Any other unexpected validator failure also leaves the package *Invalid* with the reason, never in
   *Validating*.
   The report also says which version it replaces and whether its dependencies are present (see
   [Dependencies and versions](create-extension.md#dependencies-and-versions)) and what will change in the database on install: the tables, columns,
   indexes and keys that will be created, warnings about what is dropped because it is `[Obsoleted(Removed)]` and, as an error, a
   destructive change (see [Schema plan](../data.md#schema-plan)). For an update, an installed extension that depends on
   it and would break is named in the error, and what the update removes or changes that other extensions or API clients
   may use appears as warnings (see [Breaking changes between versions](breaking-changes.md#when-an-installed-version-is-updated)).
   Nothing is applied until **Install** is clicked.
3. **Install**: it is loaded in its own `AssemblyLoadContext` (sharing `DotFoundry.Sdk` with the host), the
   `MetadataModel` is recompiled, its schemas and tables are created (additions only; a destructive change leaves it *Failed* with the
   reason) and the pages appear in `Ctrl+K` without restarting; anyone with a page open sees a notice with "Reload" to
   switch to the new model (the previous one keeps serving what was already running for two minutes). Only platform
   staff (`Administrator`) upload, validate, install or uninstall packages (`DF0120`), and validation rejects code
   that uses forbidden APIs (`DF0121`) or calls something that does not exist (`DF0122`): see
   [security](../security.md#extensions-trusted-code). In production, an update first copies the
   environment's database ([environments](../environments.md#recycle-bin-and-backups)). A new version of the same extension replaces the
   installed one; its data is kept and the extensions that depend on it are reloaded against the new one.
4. **Uninstall** removes the extension from the model and leaves its tables with their data. If another installed extension depends on it, it is
   rejected with the name of that other one; **Uninstall with dependents** (with confirmation) removes both, also with their
   data intact. On startup, the platform loads the packages in the *Installed* state.

## Install and upgrade code

```csharp
public sealed class FabrikamLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context) { /* starting data per company */ }

    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "FLEET-DEFAULT-DISCOUNT-2026-10";
        if (await context.HasTagAsync(tag)) return;
        /* data migration */
        await context.SetTagAsync(tag);
    }
}
```

- One class per extension (`DF0053`), with `OnInstallAsync`, `OnInstallPerCompanyAsync`, `OnUpgradeAsync` and
  `OnUpgradePerCompanyAsync`. The platform compares the assembly version with `dotfoundry.installed_extension` when the
  environment starts and when a package is installed or uninstalled: without a row, it installs (once and once per
  company); with a lower version, it upgrades (`UpgradeContext.FromVersion`). A new company receives the per-company
  installation of all extensions (`CompanyService`, provisioner). Each method runs in its own transaction with the
  company in the context (`context.Company`; null in the per-environment steps); if it throws, the package is left
  *Failed* with the reason and on retry the companies already installed are not repeated.
- To seed data, `context.Data.Add(...)` the rows you need is enough: `IDataContext.Add` assigns the `SystemId` when
  adding (previously the interceptor did it on save and two new rows collided in EF Core because of the empty alternate
  key). Queries see what was just added without saving by hand ([data access](data-access.md)); a
  table hook that depends on rows seeded earlier needs them to have been written, so `SaveChangesAsync` is called between
  one batch and the next. The Northwind sample extensions seed their data this way (see [samples](../samples.md)).
- **Upgrade tags** (`dotfoundry.upgrade_tag`) mark migrations already done: a marked migration is not repeated even if
  the upgrade is retried or the version goes back.
