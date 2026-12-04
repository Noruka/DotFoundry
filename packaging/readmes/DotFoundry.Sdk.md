# DotFoundry.Sdk

The only package a [DotFoundry](https://github.com/Noruka/DotFoundry) extension references. DotFoundry is the .NET 10 framework for building business apps with tables, pages and installable extensions. The SDK contains attributes (`[Table]`, `[Field]`, `[Page]`, `[TableRelation]`, `[FlowField]`…), base classes (`TableEntity`, `ListPage<T>`, `CardPage<T>`, `RoleCenter`, widgets, reports, API pages) and contracts (`IDataContext`, `ICurrentUser`, `IPermissions`…).

The package also includes the Roslyn analyzer (`DF0001`…) with one-click code fixes, and the MSBuild targets that embed the translations from `Translations/*.json`.

## Getting started

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new
```

Or manually:

```bash
dotnet new install DotFoundry.Templates
dotnet new dotfoundry-extension -n Acme.Sales
```

```csharp
[assembly: Extension("acme.sales", Name = "Acme Sales")]

[Table("customer"), Caption("Customer")]
public class Customer : TableEntity
{
    [Key, MaxLength(20), Field("no"), Caption("No.")]
    public string No { get; set; } = "";

    [Field("credit_limit")]
    public decimal CreditLimit { get; set; } = 1000m;
}
```

`dotnet pack` produces the `.nupkg` you install in a DotFoundry instance from *Extensions* or from a NuGet feed.

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
