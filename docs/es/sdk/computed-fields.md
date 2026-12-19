# Campos computed

[English](../../sdk/computed-fields.md) · **Español**

Un campo computed se calcula a partir de la propia fila, como una propiedad *computed* de un componente: sin
columna, de solo lectura, con su cálculo declarado en la tabla. La propiedad lleva `[Computed]` y `{ get; private set; }`
(sin `[Field]`, su nombre es el de la propiedad en snake_case), y la tabla implementa `IComputedFields<T>` con un método
estático `Computed` que define cada uno exactamente una vez:

```csharp
public class Customer : TableEntity, IComputedFields<Customer>
{
    [Computed, Caption("Available Credit")]
    public decimal AvailableCredit { get; private set; }

    [Computed, Caption("Credit Used %")]
    public decimal CreditUsedPct { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.AvailableCredit).Sql(x => x.CreditLimit - x.Balance);
        c.Field(x => x.CreditUsedPct).Value(x => x.CreditLimit == 0 ? 0 : Math.Round(x.Balance / x.CreditLimit * 100, 1));
    }
}
```

| Forma | Dónde se calcula | Ordenar y filtrar | Para qué |
| --- | --- | --- | --- |
| `.Sql(x => …)` | En la misma consulta que la fila (como un FlowField) | Sí, también en las consultas del código y en los totales | Aritmética y texto sobre columnas, FlowFields y otros `Sql` |
| `.Sum<T>(…)`, `.Count<T>(…)`… | En la misma consulta que la fila | Sí | FlowFields: agregados sobre otra tabla ([Campos calculados](flowfields.md)) |
| `.Value(x => …)` | En memoria, al leer, y otra vez en la ficha cada vez que se acepta un campo | No | Lo que no se traduce a SQL y no lee datos |
| `.ValueAsync((x, ctx) => …)` | En memoria, una llamada por fila, con `RecordContext` (datos, usuario, hoy) | No | Lo que lee datos, con pocas filas (la ficha) |
| `.Batch((rows, ctx) => …)` | En memoria, una llamada para todo el tramo; devuelve un diccionario fila → valor | No | Lo que lee datos en una lista: una consulta para todas las filas |

Los de memoria se calculan en el orden en que se definen, después de los FlowFields y los `Sql` (que ya tienen valor), en
la lista, la ficha, los FactBoxes, la API, Excel e informes (todo lo que lee por `TableService`). Corren como código de la
extensión, con los permisos de quien actúa más los indirectos de la tabla, en una unidad de trabajo que se revierte: lo
que cambien no se guarda. Si uno falla en una lista, el campo queda con su valor por defecto en todo el tramo y la lista
avisa una vez («No se ha podido calcular…»); en la ficha sale como error de la página. En la lista, la columna de un
computed de memoria no se ordena ni se filtra y no sale en el panel de filtros; un `Total()` sobre él es `DF0154`.

Desde el código, `Query` trae las filas sin calcular y `CalcFieldsAsync` calcula FlowFields y computed:

```csharp
var customers = await data.Query<Customer>().Where(c => c.AvailableCredit < 0).ToListAsync(); // Sql: se traduce
await data.CalcFieldsAsync(customers);                    // todos los calculados, con un Batch para todas las filas
await data.CalcFieldsAsync(customer, c => c.Balance);     // solo esos
```

Usar un computed de memoria en una consulta (`Where(c => c.CreditUsedPct > 80)`) lanza con `DF0154`. Un calculado cuya
tabla origen no puede leer quien actúa se queda sin calcular, como en la lista. La expresión `Sql` solo puede usar campos
de la fila (no la fila entera ni campos de memoria) y se comprueba al validar el paquete: si EF Core no la traduce a SQL,
`DF0152`. Los computed se declaran en tablas; una extensión de tabla solo declara FlowFields, y una tabla virtual ningún `Sql` (`DF0153`). El
resto de códigos (`DF0150`–`DF0156`) está en [errors.md](../errors.md#campos-computed-df0150df0159).
