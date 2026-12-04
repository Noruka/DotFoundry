# DotFoundry.Sdk

Lo único que referencia una extensión de [DotFoundry](https://github.com/Noruka/DotFoundry), el framework de .NET 10 para construir aplicaciones de negocio con tablas, páginas y extensiones instalables: atributos (`[Table]`, `[Field]`, `[Page]`, `[TableRelation]`, `[FlowField]`…), clases base (`TableEntity`, `ListPage<T>`, `CardPage<T>`, `RoleCenter`, widgets, informes, páginas API) y contratos (`IDataContext`, `ICurrentUser`, `IPermissions`…).

El paquete trae también el analizador de Roslyn (`DF0001`…), con correcciones de un clic, y los destinos de MSBuild que incrustan las traducciones de `Translations/*.json`.

## Empezar

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new
```

O a mano:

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

`dotnet pack` produce el `.nupkg` que se instala en una instancia de DotFoundry desde *Extensions* o desde una galería NuGet.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
