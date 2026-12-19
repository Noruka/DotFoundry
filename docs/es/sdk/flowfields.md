# Campos calculados (FlowFields)

[English](../../sdk/flowfields.md) · **Español**

Un FlowField es un campo calculado que agrega otra tabla: no tiene columna; es una subconsulta sobre esa tabla que viaja
en la misma consulta que trae las filas de la lista o la ficha (una consulta, no una por fila). Se muestra de solo
lectura y, como cualquier columna, se puede ordenar y filtrar (la subconsulta entra en el `ORDER BY` y en el `WHERE`). Es
una propiedad `[Computed]` declarada en el `IComputedFields<T>` de la tabla (como los
[campos computed](computed-fields.md)) con expresiones tipadas: la tabla origen, su campo y la condición que dice qué filas
suyas cuentan.

```csharp
public class Customer : TableEntity, IComputedFields<Customer>
{
    [Key, MaxLength(20)] public string No { get; set; } = string.Empty;

    [Computed] public decimal Balance { get; private set; }
    [Computed] public int InvoiceCount { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.Balance).Sum<SalesInvoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No && i.Open);
        c.Field(x => x.InvoiceCount).Count<SalesInvoice>((x, i) => i.CustomerNo == x.No);
    }
}

// In SalesInvoice: the customer's name.
c.Field(x => x.CustomerName).Lookup<Customer>(cu => cu.Name, (x, cu) => cu.No == x.CustomerNo);
```

| Método | Qué calcula | Tipo de la propiedad |
| --- | --- | --- |
| `Sum<T>(t => t.Campo, …)` | suma del campo origen (0 sin filas) | el del campo origen (`decimal`, `int`...) |
| `Count<T>(…)` | filas que cumplen la condición | `int` |
| `Exist<T>(…)` | si alguna fila cumple la condición | `bool` |
| `Lookup<T>(t => t.Campo, …)` | el campo origen de la primera fila por clave primaria | el del campo origen, anulable (`string?`, `decimal?`) |
| `Min`, `Max` | mínimo o máximo (null sin filas) | el del campo origen, anulable |
| `Average` | media (null sin filas) | anulable; `double?` si el origen es entero |

La condición `(x, t) => …` (opcional: sin ella cuentan todas las filas) es una cadena de `&&` cuyas partes son:

- un campo origen igual a un campo de la fila: `i.CustomerNo == x.No`;
- un campo origen comparado con una constante: `i.Open`, `!i.Blocked`, `t.Status != TicketStatus.Closed`,
  `i.Amount > 0`, `i.Note == null`;
- un campo origen en una lista constante: `new[] { TaskState.Open, TaskState.Blocked }.Contains(t.State)` (en vez de `||`);
- un campo FlowFilter de la fila: `x.DateFilter.Matches(t.Date)` (más abajo);
- un texto de filtro, para fechas relativas: `t.DueDate.MatchesFilter("..t-1D")`.

Cualquier otra cosa (`||`, un método, un cálculo) es `DF0014`, que el compilador de metadatos da también para una tabla
que no está instalada, un origen que no es un campo guardado o un tipo de propiedad que no encaja con el método. Un texto
de `MatchesFilter` que no se entiende es `DF0082`. Cada parte pasa también a ser un filtro del [drill-down](lists.md#búsqueda-drill-down-y-lookup), por
eso la condición solo admite estas formas.

## Filtrar por otro campo calculado

El campo origen de una condición puede ser a su vez un FlowField de la tabla origen
(un solo nivel): una dependencia de tarea filtra por `FromState`, un `Lookup` del estado de la tarea de la que depende,
sin guardar una copia booleana.

## Campos FlowFilter (`[FlowFilterField]`)

No tienen columna, no son columnas ni campos de ficha y solo sirven para
filtrar los totales. Tienen que ser anulables. Una condición `x.DateFilter.Matches(t.Date)` usa el filtro que el usuario
haya puesto en él, y se ignora mientras está vacío; filtrar por él no quita filas de la lista. En el panel de filtros
salen bajo **Filter totals by**:

```csharp
[Field("date_filter"), Caption("Date Filter"), FlowFilterField]
public DateOnly? DateFilter { get; set; }

[Computed] public decimal HoursLogged { get; private set; }

// In Computed:
c.Field(x => x.HoursLogged).Sum<TimeEntry>(t => t.Hours, (x, t) => t.ProjectCode == x.Code && x.DateFilter.Matches(t.Date));
```

Con `DateFilter` = `-CM..CM` la lista de proyectos muestra las horas del mes en curso.

## En consultas de código

`data.Query<Customer>().Where(c => c.Balance > 0).OrderBy(c => c.Balance)` se traduce:
al compilar la consulta, `Querying/CalculatedFieldsQueries` sustituye cada FlowField (y cada campo computed `Sql`) por su
subconsulta. Las filas que devuelve `Query` llegan **sin calcular**; para tener los valores, `CalcFieldsAsync`
([Campos computed](computed-fields.md)). Las fechas relativas de un `MatchesFilter` (`t`, `-7D`) se fijan al compilar la consulta la primera vez: en una
consulta de código que se repite durante varios días, mejor un filtro con la fecha como parámetro.
