# Tablas temporales

[English](../../sdk/temporary-tables.md) · **Español**

Una **tabla temporal** es una instancia en memoria de una tabla: filas de una clase `TableEntity` normal que nunca se
escriben en la base de datos y desaparecen con la variable que las guarda. El código la usa como búfer en mitad de un
proceso (totales por cliente antes de registrar, las líneas que un proceso va a crear) y puede enseñar sus filas en una
lista para que el usuario elija una o varias.

```csharp
[PageAction("Totals by customer", Icon = Icon.ChartBar, Permission = "Read")]
public async Task TotalsByCustomer(ActionContext<SalesLine> context)
{
    var totals = new TemporaryTable<CustomerTotal>();
    foreach (var line in await context.Data.Query<SalesLine>().ToListAsync())
    {
        var total = totals.Find(line.CustomerNo) ?? totals.Add(new CustomerTotal { CustomerNo = line.CustomerNo });
        total.Amount += line.Amount;
        total.Lines++;
    }

    var picked = await context.LookupAsync<CustomerTotalList, CustomerTotal>(totals);
    if (picked is not null)
        context.OpenFiltered<SalesLineList>(new() { [nameof(SalesLine.CustomerNo)] = picked.CustomerNo });
}
```

`CustomerTotal` se declara como cualquier tabla (`[Table]`, `[Key]`, campos) y su lista como cualquier lista. Su tabla en
la base de datos existe pero se queda vacía: solo la instancia temporal tiene filas.

## Filas y claves

`TemporaryTable<TEntity>` (espacio de nombres `DotFoundry.Tables`) trabaja con la clave primaria de la tabla:

- **Clave.** Las propiedades `[Key]` en el orden en que se declaran, o `SystemId` si la tabla no tiene ninguna. La
  empresa no forma parte de ella: una tabla temporal es del código que la crea, no de una empresa.
- **`Add(row)`** añade la fila y la devuelve. Una segunda fila con la misma clave lanza `PlatformException` con `DF0642`
  y los valores de la clave; `TryAdd(row)` devuelve false en su lugar. Una fila sin `SystemId` recibe uno, y una clave
  `[AutoIncrement]` que se deja a 0 recibe el número más alto de la tabla más uno. `AddRange(rows)` y el constructor
  `new TemporaryTable<T>(rows)` añaden varias.
- **`Find(key…)`** devuelve la fila con esa clave o null; **`Get(key…)`** lanza `DF0643` si no está, como
  `IDataContext.GetAsync` en una tabla guardada; `Contains(key…)` dice si está. Los valores van en el orden de los campos
  de la clave, y un número de valores equivocado es una `ArgumentException`.
- **`Remove(row)`**, **`RemoveWhere(predicate)`** y **`Clear()`** quitan filas. `Count` e `IsEmpty` dicen cuántas hay.
- Se puede cambiar un campo de la clave de una fila que ya está en la tabla: la siguiente búsqueda por clave la encuentra
  por su valor nuevo, y el valor antiguo queda libre.

## Consultas y copias

- **`Query()`** es LINQ normal sobre las filas, ordenadas por la clave: `totals.Query().Where(t => t.Amount > 1000).Sum(t => t.Amount)`.
  Los operadores asíncronos de `DotFoundry.Linq` (`ToListAsync`, `SumAsync`…) también funcionan. Recorrer la propia
  tabla (`foreach (var row in totals)`) también va en orden de clave.
- Las filas que devuelve `Query()` son los objetos de la tabla: cambiarlas cambia la tabla.
- **`CopyFromAsync(query)`** añade una copia de cada fila de una consulta (`await buffer.CopyFromAsync(data.Query<Item>().Where(…))`):
  las copias son independientes, así que cambiarlas no cambia la base de datos. La tabla guarda los objetos que se le
  dan, de modo que una fila leída con `IDataContext.Query` y añadida tal cual con `Add` sigue rastreada y sus cambios se
  guardarían: cópiala antes (`CopyFromAsync` o `row.Clone()`).

## Enseñar las filas

Los [diálogos](../dialogs-triggers.md#elegir-filas-y-abrir-una-ficha-desde-código) tienen sobrecargas que reciben una
tabla temporal en lugar de filtros:

| Llamada | Enseña | Devuelve |
| --- | --- | --- |
| `LookupAsync<TPage, TEntity>(rows)` | La lista `TPage` sobre las filas, para elegir una | Ese objeto de la tabla temporal, o null si el usuario cancela |
| `LookupAsync<TEntity>(rows)` | La lista de búsqueda de la tabla (`[Table(LookupPage = …)]`, su `DrillDownPage` o su primera lista) | Lo mismo |
| `LookupManyAsync<TPage, TEntity>(rows)` | La lista con las casillas de selección | Las filas marcadas, vacía si el usuario cancela |

- La lista tiene sus columnas, búsqueda, filtros, orden, totales y paginación, todo en memoria; es de solo lectura (sin
  *Editar lista*, *Nuevo*, *Eliminar* ni acciones).
- `TPage` tiene que ser una lista instalada sobre `TEntity`, que puede ser una tabla guardada o virtual (`DF0581`), y el
  usuario tiene que poder abrirla (`DF0584`).
- Se aplican las reglas de las preguntas (`DF0204` sin usuario, `DF0205` después de escribir, `DF0206` sin respuesta).
- Están en `IUserDialogs`, `ActionContext`, `PageContext` y la clase estática `Dialog`.

`LookupManyAsync` también sirve para revisar filas calculadas antes de procesarlas: enseñar lo que se crearía y procesar
solo las filas que el usuario marque.

## Lo que no pasa

Una tabla temporal es memoria sin más, así que nada se ejecuta por su cuenta:

- Ni los métodos de guardado (`OnInsert`, `OnModifyAsync`…), ni los eventos de tabla, las reglas de campo, el registro de
  cambios, los permisos o la empresa. `data.CheckAsync(row)` comprueba las [reglas de validación](validations.md) de una
  fila sin guardarla, si importan.
- Sus campos calculados (FlowFields) no se calculan: se quedan con lo que el código les ponga. Los campos computados en
  memoria se calculan al enseñar las filas.
- No es segura entre hilos y vive lo que vive la variable: para conservar filas entre acciones, hay que guardarlas.

## Errores

| Código | Cuándo |
| --- | --- |
| `DF0642` | `Add` (o `AddRange`, `CopyFromAsync`) con una clave que ya está en la tabla temporal |
| `DF0643` | `Get` con una clave que no está en la tabla temporal |

## Tests

`TemporaryRecordsTests` cubre las claves, el autoincremento, LINQ, las copias y los dos errores, y las búsquedas sobre una
tabla temporal en una acción. En el [kit de pruebas](../extension-testing.md#triggers-de-página-y-preguntas), `session.Answer(row)`
responde a una búsqueda sobre una tabla temporal con una de sus filas.
