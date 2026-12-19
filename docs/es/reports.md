# Informes

[English](../reports.md) · **Español**

Un informe se declara con el SDK (13/11/2026, primer PR del plan «Informes, Excel y
copiar empresa»): una clase de C# declara qué filas lee (el *dataset*), qué opciones pide y cómo se pinta en PDF y en
Excel. La plataforma pone la petición, la vista previa, la descarga, la ejecución en segundo plano con su bandeja y los
permisos. Decisiones (19/10/2026 y 13/11/2026): sin librerías de pago (ClosedXML y PDFsharp/MigraDoc, MIT), el
diseño se escribe en C# con un constructor (no hay diseñador ni RDLC), la vista previa del PDF va en un `iframe` (la
excepción aceptada a «solo Blueprint»), fuente Inter y A4 vertical por defecto.

## Declarar un informe

```csharp
[Table("pipeline_report_options", Type = TableType.Virtual), Caption("Pipeline Options")]
public class PipelineReportOptions : TableEntity
{
    [Field("include_closed"), Caption("Include Closed")] public bool IncludeClosed { get; set; }
    [Field("closing_before"), Caption("Closing Before")] public DateOnly? ClosingBefore { get; set; }
}

[Report("sales-pipeline", UsageCategory.ReportsAndAnalysis), Caption("Sales Pipeline")]
public class SalesPipelineReport : ReportDefinition<PipelineReportOptions>
{
    protected override void Dataset(DatasetBuilder<PipelineReportOptions> dataset)
    {
        var accounts = dataset.Item<Account>()
            .RequestFilters(a => a.No, a => a.Type, a => a.Owner)
            .OrderBy(a => a.Name);
        accounts.Item<Opportunity>((a, o) => o.AccountNo == a.No)
            .Where((options, o) => options.IncludeClosed || !o.Closed)
            .RequestFilters(o => o.Stage, o => o.ExpectedClose)
            .Columns(o => o.No, o => o.Title, o => o.Stage, o => o.Amount, o => o.WeightedAmount)
            .Compute("Days to close", (options, o) => o.ExpectedClose is { } d ? d.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber : (int?)null)
            .RequiredByParent();
    }

    protected override void Pdf(PdfLayout<PipelineReportOptions> pdf) => pdf
        .Paper(ReportPaperSize.A4, ReportOrientation.Landscape)
        .Footer(f => f.PageNumbers())
        .Title("Sales Pipeline")
        .ForEach<Account>(account => account
            .Heading(a => $"{a.No} · {a.Name}")
            .Fields(a => a.Type, a => a.Owner)
            .Table<Opportunity>(t => t
                .Column(o => o.No, width: 25)
                .Column(o => o.Title)
                .Column(o => o.Amount, total: true)
                .GroupBy(o => o.Stage)));

    protected override void Excel(ExcelLayout<PipelineReportOptions> excel) => excel
        .Sheet<Opportunity>("Pipeline", s => s
            .WithParent<Account>(a => a.No, a => a.Name)
            .Column(o => o.Title)
            .Column(o => o.Amount)
            .Totals());
}
```

La muestra completa está en `tests/Fixtures/Northwind.Crm/Reports/` (el pipeline y un listado de cuentas con los diseños por
defecto) y `tests/Fixtures/Northwind.Subscriptions/Reports/SubscriptionInvoiceReport.Report.cs` (la factura, una por página).

- **`[Report("nombre", categoría)]`**: el nombre es la identidad del informe en el entorno y su dirección
  (`reports/sales-pipeline`); minúsculas, cifras, `-` y `_`, hasta 50 caracteres, único entre extensiones (`DF0250`, también
  en el analizador). Con categoría de uso sale en Ctrl+K como una página, en su grupo y con el icono de impresora; la
  categoría también puede ser una propia de la extensión (`[Report<FleetCategory>("nombre")]`, ver
  [Categorías de uso propias](sdk/icons-personalization.md#categorías-de-uso)).
  `Background = true` lo ejecuta siempre en segundo plano.
- **`ReportDefinition<TOptions>`** o **`ReportDefinition`** (sin opciones). Las opciones son una tabla virtual sin origen,
  como las de una acción (`DF0255`): la petición pinta un editor por campo con `FieldEditor`.
- **Dataset**: un árbol de niveles. `dataset.Item<T>()` abre un nivel raíz y
  `nivel.Item<THijo>((padre, hijo) => …)` uno hijo enlazado por igualdades entre columnas (`DF0251`). En cada nivel:
  - `Where(r => …)` o `Where((opciones, r) => …)`: condición traducible a SQL, con las opciones como constante;
  - `RequestFilters(…)`: los campos que el usuario puede filtrar en la petición, con la sintaxis de filtros
    (`FilterExpression`), también desde la dirección (`?Account.Type=Customer`);
  - `OrderBy`, `Take(n)` (por padre en un nivel hijo), `Caption`;
  - `Columns(…)`: las columnas del nivel; sin ellas, los campos visibles de la tabla;
  - `Compute("nombre", r => …)`, `Compute("nombre", (opciones, r) => …)` y `ComputeAsync("nombre", (ámbito, r) => …)`:
    columnas calculadas en C#, tipadas (`DF0253`). `ReportScope<TOptions>` da las opciones, `Data` (consultas en la
    transacción del informe, que se revierte), el usuario, la empresa, `Now` y `Parent<TPadre>()`, la fila del nivel padre;
  - `RequiredByParent()`: el padre sin filas de este nivel no sale.
  Los campos que no se pueden filtrar, ordenar o mostrar dan `DF0254`.
- **`Pdf(…)`**: `Paper`, `Margins`, `Header`/`Footer` (bandas con `Title`, `Text`, `PageNumbers`, `Line`), `Title`, `Text`
  (fijo o con el ámbito), `Table<T>` (columnas con `caption`, `width` en milímetros, `total`, `align`; `GroupBy` con
  subtotales; `WithoutTotals`), `ForEach<T>` (una sección por fila con `Heading`, `Text`, `Fields`, `Image` de un campo
  `[Media]`, tablas y secciones de sus hijos; `newPagePerRow` para una factura por página), `Spacer`, `Line`, `PageBreak`.
  Sin declararlo (`pdf.Default()`), una tabla por nivel con el título, la empresa, la fecha y los filtros aplicados.
- **`Excel(…)`**: `Sheet<T>("nombre", s => s.Column(…).WithParent<TPadre>(…).Totals())`. Sin declararlo, una hoja por
  nivel con la clave de cada padre delante. Las celdas llevan su tipo (número, fecha, booleano), la cabecera va en negrita
  con autofiltro y la primera fila fija; los totales son `SUBTOTAL(9, …)`, que respetan el autofiltro.
- Los textos del diseño (títulos, captions de columnas, nombres de hoja) se traducen con el catálogo del ensamblado del
  informe; `dotfoundry-translations` los extrae como el resto ([idiomas](languages.md)).
- Un diseño que usa una tabla que no está en el dataset, una columna de otro nivel, un total que no es un número o una
  imagen que no es `[Media]` da `DF0252`.

## Abrir un informe desde una página

`[PageReport<SalesPipelineReport>]` en una lista o una ficha lo pone en el área *Reports* de su barra de acciones
(`Promoted = true` para un botón propio, `Caption`, `Icon`, `Area`; se puede repetir). El primer nivel del dataset tiene que
ser la tabla de la página (`DF0256`). Desde una ficha abre la petición con esa fila (`?record=<SystemId>`); desde una lista,
con las filas seleccionadas (también «todas las que coinciden»), hasta 1.000, que viajan por un token del circuito
(`ReportLaunches`, `?records=`). Sin selección, abre la petición sin filtro de filas. En la petición, «All records» quita
ese filtro.

## La petición

`DotFoundry.UI/Pages/ReportRequestPage` (`reports/{nombre}`) pinta las opciones, los filtros de cada nivel (un filtro mal
escrito se marca y no deja ejecutar), el interruptor «Run in the background» y los botones *Preview*, *PDF* y *Excel*. La
vista previa lee el informe, lo pinta en PDF y lo enseña en un `iframe` con el enlace firmado de `ActionDownloads`
(`?inline=1` hace que `FileEndpoints` lo sirva con `Content-Disposition: inline`). *PDF* y *Excel* descargan el archivo
(`Informe_aaaa-mm-dd_hhmm.pdf`).

## Segundo plano y bandeja

En segundo plano, `ReportRunner.EnqueueAsync` guarda la petición (opciones, filtros, filas, cultura) en una fila de la
tabla de sistema `report_inbox_entry` y encola `ReportJobs.RunAsync` en la cola de Hangfire `reports`. El job abre el ámbito
del entorno, fija la cultura del usuario, **actúa como el usuario que lo pidió** (`IUserImpersonation`, que en
`DotFoundry.Security` crea su principal con Identity y lo pone en `ScopeIdentity`; un usuario borrado o bloqueado deja la fila
como fallida) y deja el archivo en la fila (`[Media] File`, en el almacenamiento de la plataforma) con estado `Completed` o
`Failed` y el mensaje del error. Sin reintentos automáticos.

La página *Report Inbox* (Ctrl+K, *Reports and analysis*) lista solo las filas del usuario (`%me`), se relee sola mientras
hay alguna en cola o en curso (`RefreshWhile`) y permite descargar y borrar. Al encolar se borran las filas del usuario de
más de 30 días (`ReportRunner.InboxDays`).

## Desde código

`IReportRunner` (en el SDK) genera un informe sin petición:

```csharp
[PageAction("Statement", Area = ActionArea.Reports)]
public async Task Statement(Account account, ActionContext<Account> context, IReportRunner reports)
{
    var output = await reports.RenderAsync<AccountStatementReport>(ReportFormat.Pdf,
        filters: new Dictionary<Type, IReadOnlyDictionary<string, string>> { [typeof(Account)] = new Dictionary<string, string> { ["No"] = account.No } });
    context.Download(output.ToFile());
}
```

## Permisos

Ejecutar un informe es un permiso propio: un conjunto lo concede con `Report<T>()` o con `AllReports()`
(entrada de tipo *Report* con el nombre completo de la clase, o `*`). `SUPER` los ejecuta todos. Ctrl+K, el área de
informes y la petición solo enseñan los que se pueden ejecutar, y el informe lee sus datos **con los permisos de quien lo
ejecuta** (por `TableService`): un nivel cuya tabla no se puede leer falla con `PermissionDeniedException`. El conjunto
`LOGIN` da a todo usuario la bandeja (ejecutar la página, leer y borrar `dotfoundry.report_inbox_entry`). Ver
[seguridad](security.md).

## Límites

`ReportLimits` (singleton, sustituible): como mucho 100.000 filas en total (`MaxRows`; pasarlo es un error para el
usuario, que debe filtrar), lectura del nivel raíz por lotes de 1.000 y de los hijos con un `IN` por cada lote de 500
padres, así que un informe con hijos hace pocas consultas aunque tenga muchas filas.

## Por dentro

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| SDK | `DotFoundry.Sdk/Reports` | `ReportAttribute`, `ReportDefinition`, constructores del dataset, PDF y Excel, `ReportScope`, `IReportRunner`, `PageReportAttribute` |
| Metadatos | `DotFoundry.Metadata/MetadataCompiler.Reports.cs`, `ReportMetadata` | Valida (`DF0250`–`DF0256`) y deja `MetadataModel.Reports` |
| Lectura | `DotFoundry.Runtime/Reports/ReportReader` | Lee el árbol por lotes con `TableService.ListAsync` dentro de un `UnitOfWorkScope` que se revierte |
| Ejecución | `DotFoundry.Runtime/Reports/ReportRunner`, `ReportJobs`, `ReportInbox` | Permisos, petición, motores, bandeja y job |
| Motores | `DotFoundry.Reporting` (`PdfReportRenderer`, `ExcelReportRenderer`) | MigraDoc y ClosedXML, registrados con `AddDotFoundryReporting()` como `IReportRenderer` |
| UI | `DotFoundry.UI/Pages/ReportRequestPage`, `Shared/PageActions`, `Shell/CommandPalette` | Petición, área de informes, Ctrl+K |

`DotFoundry.Reporting` es un proyecto aparte para que el runtime no dependa de las librerías de PDF y Excel; el host lo registra
en `Program.cs`. La fuente Inter (OFL, licencia en `Fonts/Inter-LICENSE.txt`) va incrustada en el ensamblado
(`InterFontResolver`), así el PDF sale igual en un contenedor sin fuentes instaladas. **PDFsharp se queda en 6.2.4**: desde
la 6.5 la licencia es AGPL.

Pruebas: `ReportCompilerTests` y `ReportRunnerTests` en `tests/DotFoundry.Tests/ReportTests.cs` (lectura por lotes, filtros,
límite, permisos, PDF leído con PdfPig, Excel con ClosedXML, ida y vuelta de la petición en JSON). Recorrido en el
navegador: `tests/e2e/reports.mjs`.

## Excel desde las listas

Exportar una lista a Excel no necesita informe: toda lista tiene *Export to Excel* e *Import from Excel* (20/11/2026, ver
[Excel y copiar empresa](sdk/excel-copy-company.md#excel-desde-las-listas)). Una exportación de más de 50.000 filas va a la misma bandeja: la
fila de `report_inbox_entry` lleva `Report = "@excel"` y en `Request` la página, las columnas, los filtros, el orden y la
búsqueda; `ReportRunner.RunEntryAsync` la genera con `ExcelListService.RenderStoredAsync`, como el usuario que la pidió.
