# Excel y copiar empresa

[English](../../sdk/excel-copy-company.md) · **Español**

Dos funciones que toda extensión tiene sin declarar nada, con opciones para ajustarlas: exportar e importar listas con
Excel, y copiar una empresa con todos sus datos.

## Excel desde las listas

Toda lista (`ListPage`, `ListPartPage`; no las públicas ni las incrustadas) tiene a la derecha de la barra un menú *Excel* (icono de hoja de cálculo) con
**Export to Excel** e **Import from Excel**, sin declarar nada. Una página los quita con
`[Page(ExcelExport = false, ExcelImport = false)]`; ponerlos a `true` en una página que no es lista es `DF0257`.

- **Exportar** saca la vista actual: los filtros (del grid, del panel, de la dirección, del enlace de la subpágina y la
  búsqueda), el orden y las columnas visibles, con **todas** las filas que cumplen, no solo las cargadas. Con filas
  marcadas pregunta si exportar solo esas. Las celdas llevan su tipo (números con los decimales del campo, fechas,
  booleanos; los enumerados por su caption) y la cabecera es el caption de la columna en el idioma de quien exporta. Una
  hoja oculta `_dotfoundry` guarda la tabla, la página y el campo de cada columna, así el archivo sirve de plantilla aunque
  cambien los captions o el idioma. Las filas se leen por lotes de 1.000 con `TableService` (los permisos de quien
  exporta). Más de 50.000 filas (`ExcelLimits.MaxExportRows`) no se descargan al momento: el usuario confirma y la
  exportación se encola en la cola `reports` y llega a su *Report Inbox* (`report = "@excel"`).
- **Importar** pide el `.xlsx` (10 MB como mucho) y las opciones: *Add and update* (por defecto; una fila cuya clave ya
  existe se modifica, solo con toda la clave en el archivo) o *Add only*, y *Validate only*. Nunca borra. Las columnas se
  emparejan por la hoja `_dotfoundry`; sin ella, por el caption de la columna en la página, el del campo, la clave o el
  nombre de la propiedad (sin distinguir mayúsculas). Se ignoran las columnas que no casan y las de solo lectura en la
  lista, calculadas, de sistema o autoincrementales. Cada celda se convierte al tipo del campo (`ExcelValues.Convert`: un
  número o una fecha de Excel, o un texto en el idioma de quien importa o invariante; los enumerados por caption o
  nombre, los `[Flags]` separados por comas) y se valida como en la ficha (`EventDispatcher.ValidateAsync`: propiedades
  del campo, relaciones, reglas de validación y suscriptores), y la fila se guarda con `SaveAsync(page, …)`, con los ganchos y los
  `Editable` de la página. Una subpágina pone los valores de su enlace en las filas nuevas.
- **Todo o nada.** La importación va en una transacción con un punto de guardado por fila: si alguna falla no se escribe
  ninguna, y la lista enseña cuántas fallaron con la primera y ofrece descargar el mismo libro con una columna *Error*
  con el mensaje de cada fila. *Validate only* hace lo mismo y deshace al final. Si todo va bien: «N added, M updated».
  Hacen falta los permisos de insertar (y de modificar en *Add and update*); un libro exportado de otra tabla se
  rechaza. Como mucho 10.000 filas por archivo (`ExcelLimits.MaxImportRows`).

Desde código, `IExcelExport` (en el SDK, `DotFoundry.Files`) exporta una tabla con las columnas de su primera lista (o las
que se pidan, por `Key`) y filtros con la sintaxis de filtros:

```csharp
[PageAction("Export open tickets", Area = ActionArea.Process)]
public async Task ExportOpen(ActionContext<Ticket> context, IExcelExport excel)
{
    var file = await excel.ExportAsync<Ticket>(new Dictionary<string, string> { ["Status"] = "Open" });
    context.Download(file.FileName, file.ContentType, file.Content);
}
```

Por dentro: `DotFoundry.Runtime/Excel` (`ExcelListService`, `ExcelValues`, `ExcelLimits`, `IExcelWorkbook`) y el motor
ClosedXML `DotFoundry.Reporting/ExcelListWorkbook`, que registra `AddDotFoundryReporting()`; sin motor, la lista no enseña el
menú. Pruebas en `tests/DotFoundry.Tests/ExcelAndCopyCompanyTests.cs`; recorrido `tests/e2e/excel.mjs`.

## Copiar empresa

La acción **Copy** de *Companies* crea una empresa nueva con todos los datos de otra (ver
[entornos](../environments.md#copiar-empresa)). Una tabla por empresa que no debe copiarse (registros, colas, bandejas) lo
declara con `[Table("x", CopyWithCompany = false)]`; en una tabla que no es por empresa es `DF0258`. Tras copiar, en la
misma transacción y con la empresa nueva como actual, se publica el evento de integración `CompanyCopied(Source, Target)`
para que una extensión ajuste lo que haga falta:

```csharp
[EventSubscriber]
public void OnCompanyCopied(CompanyCopied copied, IDataContext data)
{
    foreach (var entry in data.Query<SyncState>()) entry.LastSync = null; // la copia empieza sin sincronizar
}
```
