# Consultas declarativas

[English](../queries.md) · **Español**

Una consulta declara en C# qué tablas lee, cómo se unen, qué columnas agrupa o suma y con qué filtros, y la plataforma la
traduce a **una sola sentencia SQL**. Sirve para «ventas por cliente y año», «tickets abiertos por agente» o cualquier
resumen que hoy habría que escribir con LINQ en cada sitio (03/12/2026, punto 3.5 del repaso del sistema base).

El resultado se comporta como una **tabla de solo lectura**: lo leen sin cambios una `ListPage`, los widgets del inicio
(indicadores y gráficos), una `ApiPage` y el código (`data.Query<Fila>()`), con filtros, orden y paginación en SQL.

## Declarar una consulta

Una consulta son dos clases: la **fila** (`QueryRow`), con una propiedad pública `get; set;` por columna, y la
**definición** (`QueryDefinition<TFila>` con `[Query("nombre")]`), que enlaza cada propiedad con su origen. La fila no lleva
`[Table]` ni `[Field]`: no tiene tabla en PostgreSQL. El nombre de la consulta es snake_case y único en la extensión, como
el de una tabla.

```csharp
using DotFoundry.Pages;
using DotFoundry.Queries;
using DotFoundry.Tables;

[Caption("Customer Sales")]
public class CustomerSalesRow : QueryRow
{
    public string CustomerNo { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public int Year { get; set; }
    public decimal Amount { get; set; }
    public int Invoices { get; set; }
    public DateOnly? PostingDateFilter { get; set; }   // campo de filtro: no es columna
}

[Query("customer_sales")]
public class CustomerSales : QueryDefinition<CustomerSalesRow>
{
    protected override void Build(QueryBuilder<CustomerSalesRow> q)
    {
        var customer = q.From<Customer>().Where(c => c.Blocked, "No");              // filtro fijo
        var invoice = customer.Join<SalesInvoice>(QueryJoin.Inner)
            .On(i => i.CustomerNo, c => c.No);                                     // varios On = todos a la vez

        q.Group(r => r.CustomerNo, customer, c => c.No);
        q.Group(r => r.CustomerName, customer, c => c.Name);
        q.Group(r => r.Year, invoice, i => i.PostingDate, DatePart.Year);
        q.Sum(r => r.Amount, invoice, i => i.Amount);
        q.Count(r => r.Invoices, invoice);
        q.FilterField(r => r.PostingDateFilter, invoice, i => i.PostingDate);

        q.OrderBy(r => r.Year, descending: true).OrderBy(r => r.Amount, descending: true);
    }
}
```

La muestra completa está en `tests/Fixtures/Acme.Customers`: la consulta (`Queries/CustomerSales.Query.cs` y su fila
`Queries/CustomerSalesRow.QueryRow.cs`), la lista con drill-down (`Pages/CustomerSalesList.Page.cs`), el gráfico del
Role Center (`Widgets/SalesByYearChart.Widget.cs`) y la página API (`Pages/CustomerSalesApi.Page.cs`).

### Elementos de datos y uniones

- `q.From<T>()` es el primer elemento de datos: la tabla de la que sale cada fila. Solo hay uno.
- `elemento.Join<T>(QueryJoin.X)` cuelga otro de uno anterior; `.On(campoPropio, campoDelAnterior)` dice qué campos tienen
  que coincidir (varios `On`, todos a la vez; mismos tipos).
  - `Inner`: solo las filas con pareja en los dos lados.
  - `Left`: todas las del anterior; las columnas de este quedan vacías si no hay pareja (tienen que ser anulables, salvo
    los totales `Sum` y `Count`, que dan 0).
  - `Cross`: cada fila con cada fila, sin `On`.
- `elemento.Where(x => x.Campo, "filtro")`: un filtro fijo con la [sintaxis de filtros](sdk/lists.md#filtros) (`"No"`,
  `"Open|Pending"`, `"-CM..CM"`, `"<>''"`), aplicado a esa tabla antes de unirla.
- Hasta 8 tablas por consulta. Solo tablas guardadas en PostgreSQL de la propia extensión o de las que depende: ni virtuales,
  ni extensiones de tabla, ni otras consultas.
- El filtro de empresa de cada tabla ya va en su lectura: una consulta en la empresa A no ve filas de B, y una tabla
  común (`DataPerCompany = false`) se une sin más.

### Columnas

| Método | Qué da | Tipo de la columna |
| --- | --- | --- |
| `Group(col, elemento, campo)` | El valor del campo; si la consulta tiene algún total, agrupa por él (`GROUP BY`) | El del campo (anulable si puede faltar) |
| `Group(col, elemento, fecha, DatePart.Year\|Month\|Day)` | El año, el número de mes o el día de una fecha (`DateOnly`, `DateTime`, `DateTimeOffset` en UTC) | `int` o `int?` |
| `Sum` | La suma; sin valores, 0 | El del campo numérico |
| `Average` | La media | `decimal`, `double` o `float` |
| `Min`, `Max` | El menor o el mayor valor | El del campo |
| `Count(col)` / `Count(col, elemento)` | Cuántas filas; con un elemento, cuántas tienen pareja en él (lo que cuenta en un `Left`) | `int` o `long` |

Cada propiedad de la fila es una columna o un campo de filtro, una sola vez; una propiedad que no es ninguna de las dos
lleva `[NotMapped]`. Los orígenes son columnas de su tabla: ni campos calculados, ni JSON, ni campos de extensiones de
tabla (fuera de esta primera versión). `[Caption]`, `[DecimalPlaces]` y `[BlankZero]` en la fila funcionan como en una tabla.

### Filtros, orden y Top

- `q.FilterField(r => r.Filtro, elemento, campo)`: un campo de filtro, una propiedad anulable de la fila que no es
  columna. Sale en el panel de filtros de la lista, en «Filter totals by», y filtra el campo **antes de agrupar** (la
  venta de 2026 de cada cliente). Es el mismo mecanismo que `[FlowFilterField]` de una tabla.
- `q.Where(r => r.Columna, "filtro")`: un filtro fijo **después de agrupar** (`HAVING`), por ejemplo `">1000"` sobre un total.
- `q.OrderBy(r => r.Columna, descending)`: el orden que ve la lista si el usuario no ordena; varias llamadas, varios
  niveles. Detrás van las columnas agrupadas.
- `q.Top(n)`: solo las primeras `n` filas en ese orden (los filtros del usuario se aplican sobre esas `n`).

## Usarla

| Dónde | Cómo |
| --- | --- |
| Lista | `class CustomerSalesList : ListPage<CustomerSalesRow>`: columnas, panel de filtros, orden, vistas, totales, paginación, Excel. Sin «New», «Edit list» ni «Delete». |
| Profundizar | `list.DrillDown<SalesInvoiceList, SalesInvoice>().Link(i => i.CustomerNo, r => r.CustomerNo)`: pulsar el enlace de la fila (su primera columna) abre esa lista filtrada por los valores de la fila (`/sales-invoices?CustomerNo=C0001`). Vale en cualquier lista sin ficha. |
| Inicio | `ChartWidget<CustomerSalesRow>`, `CueWidget<CustomerSalesRow>`, `ListWidget<CustomerSalesRow>` como sobre una tabla. |
| API | `ApiPage<CustomerSalesRow>` con `[ApiPage(...)]`: solo `GET` con `$filter`, `$orderby`, `$top`, `$skip`, `$count`; escribir responde 405 y no hay suscripciones a cambios. |
| Código | `data.Query<CustomerSalesRow>().Where(r => r.Year == 2026).ToListAsync()`: un `IQueryable` que se sigue componiendo con LINQ, en la misma sentencia. |
| Código, con campos de filtro | `data.Query<CustomerSalesRow>(f => f.Set(r => r.PostingDateFilter, "-CY..CY"))`: los campos de filtro filtran antes de agrupar; un `Set` sobre una columna, después. |

Las filas no se rastrean: `data.Add`/`data.Remove` de una fila de consulta, o guardarla, lanzan `PlatformException` con
`DF0277`. Las acciones de página de una lista sobre una consulta sí funcionan: reciben las filas seleccionadas.

Las páginas que admite una consulta son listas, subpáginas de lista, FactBoxes y páginas API (`DF0276` para el resto, o
para una lista con ficha, `DelayedInsert`, adjuntos, registro de cambios o acceso público).

## Permisos

Leer una consulta exige **leer cada tabla origen** (`PrincipalPermissions.Can`): sin alguna, la página no aparece en
Ctrl+K, la lista, el widget y la API la rechazan y el código de una extensión la lee solo si tiene ese permiso, directo o
indirecto (`[IndirectPermission]` sobre cada tabla; ver [Permisos en el código](security.md#permisos-en-el-código)). Una
consulta nunca da permiso para insertar, modificar ni borrar. No hay un permiso propio de la consulta.

## Cómo funciona

- **Metadatos.** `MetadataCompiler.Queries` (después de las tablas y antes de las páginas) ejecuta `Build` y compila la
  fila como una tabla: `TableMetadata.Query` (`QueryMetadata`: elementos de datos, columnas, campos de filtro, filtros de
  columna, orden y `Top`) e `IsQuery`. Cada propiedad es un `FieldMetadata` normal (los campos de filtro con
  `IsFlowFilter`), así que la lista, el panel de filtros, los widgets y la API la tratan como a cualquier tabla.
  `TableMetadata.IsStored` (ni virtual ni consulta) es lo que mira todo lo que necesita una tabla en PostgreSQL: el
  modelo de EF Core, el sincronizador, el registro de cambios, copiar empresa, la limpieza de archivos.
- **SQL.** `DotFoundry.Data/Querying/QueryExpressions` construye el `IQueryable`: la lectura de cada tabla (con el filtro de
  empresa, sus filtros fijos y los campos de filtro puestos) → `SelectMany` sobre una fila intermedia (`JOIN`; `LEFT JOIN`
  con `DefaultIfEmpty`; `CROSS JOIN`) → `GroupBy` con la propia fila como clave si hay totales → proyección a la fila →
  `HAVING`, orden y `Take`. `PlatformDbContext.Query(tabla)` lo devuelve para una consulta, y `Query(tabla, FlowScope)`
  con los campos de filtro; lo que pide el usuario después (filtros de columna, orden, página, recuento) lo añade
  `TableQuery` encima, en la misma sentencia.
- **Identidad de fila.** `SystemId` es `md5(valores de las columnas agrupadas separados por |)::uuid`, calculado en SQL por
  la función `QueryExpressions.RowId` que registra `PlatformDbContext`: el mismo en cada lectura, así la lista
  selecciona, pagina y encuentra una fila por él. En una consulta sin totales, son todas las columnas; dos filas con los
  mismos valores comparten id (un nulo y un texto vacío también; un enumerado extensible no entra en el id).
- **Rendimiento.** Una unión por campos sin índice sobre tablas grandes es lenta: declara `[Index]` en los campos del `On`.
  La plataforma no crea índices sola.

## Fuera de esta versión

Escribir a través de una consulta, extensiones de consulta, `FullOuterJoin` (EF Core no lo traduce), campos calculados o
de extensiones de tabla como columna, expresiones libres como columna (`i => i.Amount * i.Qty`) y un permiso propio de la
consulta.

## Errores

`DF0270`–`DF0278`, en [Códigos de error](errors.md#consultas-declarativas-df0270df0279).
