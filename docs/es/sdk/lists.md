# Listas: filtros, vistas, totales y búsqueda

[English](../../sdk/lists.md) · **Español**

Una lista (`ListPage<T>`, y `ListPartPage<T>` dentro de otra página) muestra las filas de una tabla en una rejilla
paginada. Esta página explica lo que el usuario hace con esas filas y cómo lo ajusta la página: la sintaxis de filtros,
las vistas con nombre, los totales bajo la rejilla, el buscador y el drill-down y el lookup que abren otras listas.

## Filtros

Toda la plataforma entiende la misma sintaxis de filtros (`DotFoundry.Metadata/FilterExpression`): el panel de filtros,
la dirección de una lista (`/tasks?State=<>Done&DueDate=..t`), `MatchesFilter` en un FlowField, los widgets, los diagramas y las
vistas.

| Escribe | Significa |
| --- | --- |
| `C100`, `<>C100` | igual, distinto |
| `>1000`, `>=1000`, `<1000`, `<=1000` | comparaciones (números, fechas, horas y texto) |
| `1000..5000`, `1000..`, `..5000` | entre, desde, hasta |
| `Open\|Pending` | O (la prioridad más baja) |
| `>=10&<=20`, `<>Resolved&<>Closed` | Y |
| `(A\|B)&<>C` | paréntesis |
| `''`, `<>''` | vacío, no vacío |
| `A*`, `*review*`, `C?00` | comodines (solo texto, sin distinguir mayúsculas) |
| `@abc` | sin distinguir mayúsculas (el texto ya no las distingue; se acepta por compatibilidad) |
| `'a\|b'` | texto literal entre comillas simples (`''` dentro es una comilla) |
| `Yes`, `No` | booleanos (también `true`/`false`, `sí`, `1`/`0`) |
| `t`, `today`, `w`, `workdate` | hoy (fecha de trabajo = hoy) |
| `-7D`, `t+1M`, `CM`, `-CM`, `CW`, `CQ`, `CY`, `CM+1D` | fórmulas de fecha: unidades `D`, `W`, `M`, `Q`, `Y`; `C` es el final del periodo y `-C` su principio (semana de lunes a domingo) |
| `%me` | el código del usuario que consulta (texto; pensado para campos `[UserCode]`) |

Un enumerado se escribe por el nombre del miembro o por su caption; un [enumerado extensible](enums.md), también por su ordinal, con los valores que le añaden las extensiones instaladas. Las fechas relativas se calculan al ejecutar la
consulta, así que la vista «Due this week» (`DueDate` = `-CW..CW`) siempre mira la semana en curso. Un texto que no
se entiende se rechaza con el motivo (`'x' is not a number.`, `A '(' is not closed.`, `Use Yes or No.`…): en el panel,
bajo el campo; en el código, con `DF0082` al compilar.

En la consulta, una expresión sencilla (`<>C100`, `1..5`) se convierte en el operador del grid y se ve en la cabecera de la
columna; una compuesta viaja entera como texto (`ListOperator.Matches`, `ListFilter.Of(campo, "A*|B*")`) y se traduce a
SQL en `TableQuery` (`ILIKE` para los comodines, `NOT` con `IS NULL` para `<>`).

## Vistas de una lista

Una lista puede declarar filtros con nombre que salen arriba del panel de filtros. Elegir una navega
a la dirección de la lista con sus filtros (se comparte y vuelve atrás como cualquier filtro); *All* los quita.

```csharp
list.View("Open", v => v.Where(t => t.State, "<>Done"));
list.View("Overdue", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "..t-1D"));
list.View("Due this week", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "-CW..CW"));
```

Una extensión de página añade vistas con `AddView(caption, …)`. Una vista sin caption, con caption repetido o sobre un
campo que no es de la tabla es `DF0082`.

En una lista con desplazamiento infinito (`list.Paging(PagingMode.InfiniteScroll)`) se filtra desde el panel, no desde la
cabecera de la columna: Blueprint 4.1.0, virtualizado con `ItemsProvider`, pinta «No results» sin pedir datos en cuanto su
estado lleva un filtro, así que `ListView` guarda ahí los filtros en un estado aparte y los añade a la consulta.

## Totales de una lista

Igual que los totales bajo las líneas de un documento, una lista o subpágina de lista puede mostrar una barra de totales
bajo el grid. Cada columna con `Total()` lleva su total; `ShowCount()` añade el recuento de filas (útil en una
subpágina, que no tiene la cabecera con el recuento).

```csharp
protected override void Build(ListBuilder<SalesLine> list)
{
    list.Column(l => l.Quantity).Total();                   // suma
    list.Column(l => l.Amount).Total().Format("N2");
    list.Column(l => l.UnitPrice).Total(TotalKind.Average); // también Min y Max
    list.ShowCount();
}
```

- Se calculan en SQL (`TableService.TotalsAsync` → `TableAggregates.TotalAsync`) sobre **todas** las filas que cumplen
  los filtros de la lista (panel, columnas, vista, `SourceTableView`, enlace de la subpágina y búsqueda), no solo las
  cargadas. Sin filas, la suma es 0 y el resto queda vacío.
- Un FlowField también se totaliza (la subconsulta de cada fila dentro del agregado); si quien mira no puede calcularlo
  (`CanCalculate`), su total sale vacío como la columna.
- Con filas marcadas, debajo de cada total va el de la selección («Selected: …»). Con «todas las que coinciden» es el
  mismo que el del filtro y no se repite.
- Se vuelven a calcular al cambiar los filtros, al recargar y al escribir una fila editada o insertada en línea.
- El formato es el de la columna (`Format`); si no tiene, `N0` para enteros (salvo la media) y `N2` para el resto.

`Total()` en una columna que no es numérica, en una variable de página, en un campo de grupo o del panel de filtros, o en
una página que no es una lista, y `ShowCount()` fuera de una lista, son `DF0320`.

## Búsqueda, drill-down y lookup

Tres ayudas de la interfaz que salen solas de los metadatos y se ajustan desde
la página o la tabla:

```csharp
public sealed class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No);
        list.Column(c => c.Name);
        list.Column(c => c.Balance);
        list.SearchIn(c => c.No, c => c.Name, c => c.Email);  // sin SearchIn: las columnas visibles que se pueden buscar
        // list.Searchable(false);                             // sin lupa
    }
}

[Table("customer", LookupPage = typeof(CustomerList))]           // la lista del botón «Select from full list»
public sealed class Customer : TableEntity { … }

[Table("sales_invoice", DrillDownPage = typeof(SalesInvoiceList))] // la lista que abre un calculado sobre esta tabla
public sealed class SalesInvoice : TableEntity { … }
```

- **Búsqueda**: la lupa de toda lista busca en `SearchIn` o en las columnas visibles guardadas de texto, número, fecha,
  sí/no o enumerado (no en calculados, variables, FlowFilter, `[Media]` ni JSON; `DF0140` si `SearchIn` nombra uno de
  esos). Es un O entre los campos: texto que contiene, enumerado cuyo nombre visible contiene, y número, fecha o sí/no
  iguales si el texto se lee como ese tipo. Para el código es `ListFilter.Search(campos, texto)` en un `ListQuery`, que
  `TableQuery.Where` traduce; recuento, borrar todo, acciones y Excel lo respetan.
- **Drill-down**: el valor de un FlowField en listas, fichas y FactBoxes es un enlace a la lista de su tabla origen
  con las partes de su condición como filtros de la dirección (un campo de la fila → igual al valor de la fila, o vacío
  si es null; una constante → la misma comparación; una lista → uno de sus valores; `MatchesFilter` → el texto tal cual;
  `Matches` con un `[FlowFilterField]` → el valor que tenga el panel, o nada si está vacío). La lista es `DrillDownPage` o, sin él, la primera `ListPage` de la tabla (`MetadataModel.DrillDownPageFor`);
  `DF0141` si no es una lista de esa tabla.
- **Lookup**: junto al desplegable de una relación hay un botón que abre la lista completa en un diálogo para buscar,
  filtrar y elegir. Es `LookupPage`, o la del drill-down (`MetadataModel.LookupPageFor`); `DF0142` si no es una lista de
  esa tabla. Los filtros de la relación (`Where`, condicionales) se aplican como fijos. «New» solo sale si esa lista
  es `[Page(DelayedInsert = true)]`. En una celda de la lista en edición el botón no sale (le quitaba al desplegable casi
  todo el ancho de la columna): ahí se busca en el desplegable.

Ninguno tiene regla en el analizador. Muestra: `Customer` y `SalesInvoice` en Acme.Customers; recorrido
`tests/e2e/search.mjs`.
