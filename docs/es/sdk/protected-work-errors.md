# Errores y trabajo protegido

[English](../../sdk/protected-work-errors.md) · **Español**

Por defecto un error detiene lo que se está ejecutando y deshace todo lo que hizo: el usuario ve un mensaje y no se guarda
nada. Para la mayoría de las acciones es lo correcto. Esta página explica qué usar cuando se queda corto:

- un error que dice de qué registro y campo trata y ofrece una forma de arreglarlo;
- informar de todos los errores de una ejecución a la vez (un diario con diez líneas mal muestra las diez);
- trabajo que puede fallar sin hacer fallar a quien lo llama (un lote que se salta los registros que no puede procesar);
- acciones que nunca deben confirmar a medias.

## Errores con su registro y sus acciones (`UserError`)

Una `PlatformException` puede llevar un `UserError`: el mensaje, una explicación más larga (`Detail`), el registro y el
campo de los que trata y las acciones que la interfaz ofrece junto a él.

```csharp
var error = UserError.For(order, o => o.CustomerNo, T("Customer {0} is blocked.", order.CustomerNo))
    .WithDetail(T("Unblock the customer or choose another one."))
    .WithAction(ErrorAction.ShowRecord())
    .WithAction(ErrorAction.OpenPage<CustomerList>(T("Show blocked customers"), new Dictionary<string, string> { ["Blocked"] = "Yes" }))
    .WithAction(ErrorAction.Fix<UnblockCustomer>(T("Unblock customer")));
throw new PlatformException(error);
```

- `UserError.For(registro, mensaje)` y `UserError.For(registro, x => x.Campo, mensaje)` fijan el registro y el campo; un
  `new UserError(mensaje)` no tiene ninguno. `WithDetail`, `WithData` y `WithAction` devuelven una copia con eso añadido.
- `ErrorAction.ShowRecord()` abre el registro en la ficha de su tabla (el botón no aparece si la tabla no tiene ficha),
  `ErrorAction.OpenPage<TPage>(título, filtros)` abre una lista con filtros o una ficha, y `ErrorAction.Fix<TFix>(título)`
  ejecuta un arreglo (abajo).
- Un error con acciones, o varios errores, se abren en un panel lateral de la página: cada error con el registro y el campo
  de los que trata, su explicación y sus botones. El mensaje también aparece en el aviso de la página, como cualquier error.
- El error de un campo (con `Field`) es una `FieldValidationException` cuando se lanza desde `ErrorCollector.Report`
  (abajo), así que la ficha lo muestra junto al campo. `TestField` y las reglas de campo ponen el registro y el campo en
  sus errores.
- Por la API un error es el error de OData de siempre ([Llamar a las páginas API](../api.md#10-errores)); las acciones
  son solo para la interfaz.

### Arreglos (`IErrorFix`)

Un arreglo es una clase que implementa `IErrorFix`. Se ejecuta cuando el usuario pulsa su botón, después de que el trabajo
fallido se deshiciera: en su propia transacción, con los permisos del usuario más los permisos indirectos que declare la
clase, creada por inyección de dependencias como un servicio.

```csharp
public class UnblockCustomer : IErrorFix
{
    public async Task FixAsync(ErrorFixContext context)
    {
        if (await context.RecordAsync<Customer>() is { } customer)
            customer.Blocked = false;
    }
}
```

- `context.RecordAsync<T>()` vuelve a leer el registro del error, seguido en la transacción del arreglo (null si ya no
  existe); `context.Data` es el `IDataContext` del arreglo; `context.Error.Data` tiene los valores que el error guardó con
  `WithData(clave, valor)` (texto, nunca se muestran).
- Si el arreglo lanza una excepción, no se guarda nada de lo que hizo y el error aparece debajo del que estaba arreglando.
  Un arreglo que funcionó queda marcado como hecho y la página se recarga; luego el usuario vuelve a ejecutar la acción.
- Un arreglo cuya extensión ya no está instalada (o se actualizó desde el error) no se ejecuta (`DF0561`).
- Los arreglos van en `ErrorFixes/` con el sufijo `.ErrorFix.cs` ([Estructura del proyecto](create-extension.md#estructura-del-proyecto)).

## Recoger los errores en lugar de parar

Mientras una ejecución recoge errores, `TestField`, las reglas de campo que se comprueban al guardar y
`ErrorCollector.Report(error)` apuntan su error y siguen en lugar de lanzarlo. Si la ejecución termina con errores, lanza
`CollectedErrorsException` con todos, así que la acción se deshace y el usuario ve la lista entera.

- Una acción recoge con `[PageAction("Post", CollectErrors = CollectMode.On)]`. **Las acciones de un diario recogen por
  defecto** ([Diarios](wizards-journals.md#diarios-worksheetpaget)); `CollectMode.Off` hace que una pare en el primer
  error. Los cambios que deja la acción se escriben todavía recogiendo, así que las reglas de campo informan de todos los
  valores que rechazan, pero solo si antes no se apuntó ningún error (un error de la base de datos taparía la lista).
- Desde código, `await data.CollectErrorsAsync(async () => { … })` hace lo mismo alrededor de cualquier bloque.
- `ErrorCollector.Report(error)` apunta el error mientras se recoge y lo lanza si no, así que el mismo código sirve para
  los dos casos. `ErrorCollector.Count` dice cuántos errores lleva la ejecución: compáralo antes y después de comprobar una
  línea para saltarse la línea.
- Una `PlatformException` que se escapa de la ejecución la termina y se añade a la lista; si no se había recogido nada más,
  se lanza tal cual. Cualquier otra excepción (un bloqueo perdido, un error de la base de datos, una cancelación) para en el
  acto. Un bloque que recoge dentro de otro informa al más externo.
- Para seguir después de una línea que lanza, ejecútala con `TryRunAsync` (abajo) e informa de su error:
  `ErrorCollector.Report(result.Error!.Error)`.
- Con varios errores el mensaje de `CollectedErrorsException` dice cuántos hay y cita el primero (`DF0560`). La API los
  devuelve en `details` ([Llamar a las páginas API](../api.md#10-errores)); el kit de pruebas los devuelve con
  `InvokeFailingAsync` ([Pruebas de extensiones](../extension-testing.md)).

```csharp
foreach (var line in lines)
{
    var reported = ErrorCollector.Count;
    line.TestField(line.ProjectCode);
    if (line.Hours <= 0)
        ErrorCollector.Report(UserError.For(line, l => l.Hours, T("Line {0} has no hours.", line.LineNo))
            .WithAction(ErrorAction.Fix<DeleteJournalLine>(T("Delete line"))));
    if (ErrorCollector.Count > reported) continue;
    context.Data.Add(new TimeEntry { /* … */ });
    context.Data.Remove(line);
}
```

## Trabajo protegido (`TryRunAsync`)

`data.TryRunAsync(trabajo)` ejecuta un bloque que puede fallar sin hacer fallar a quien lo llama. Si el bloque lanza una
excepción, lo que hizo se deshace y el error se devuelve en lugar de lanzarse:

```csharp
var failed = new List<string>();
foreach (var order in await data.Query<SalesOrder>().Where(o => o.Status == OrderStatus.Open).ToListAsync())
{
    var result = await data.TryRunAsync(() => ReleaseAsync(order, data));
    if (!result.Succeeded) failed.Add($"{order.No}: {result.Message}");
}
```

- **Qué se deshace.** En PostgreSQL, todo lo posterior a un punto de guardado tomado antes del bloque. En la unidad de
  trabajo, las filas seguidas recuperan sus valores y su estado: las filas que añadió el bloque dejan de seguirse, las que
  cambió o borró quedan como estaban. También se descartan las entradas del registro de cambios y los trabajos que el
  bloque dejó en cola para el commit.
- **Antes y después.** Los cambios pendientes de antes se guardan primero, así que no forman parte del bloque. Lo que el
  bloque deja pendiente se guarda dentro de él, así que un fallo al escribirlo también se deshace.
- **Anidar.** Un bloque protegido puede contener otros; cada fallo deshace solo su propio bloque.
- **Sin commits dentro.** `CommitAsync` dentro de un bloque protegido se rechaza (`DF0601`): el bloque ya no se podría
  deshacer.
- **Qué no se captura.** Una cancelación y un fallo pasajero de la base de datos (un bloqueo que dura demasiado, un
  interbloqueo, `DF0530`) se deshacen y se propagan, para que la cola de trabajos repita la ejecución. Cualquier otra
  excepción inesperada se devuelve como un error con un id, registrado en el log como el de una acción (`DF0381`).
- **Coste.** El bloque copia los valores de todas las filas seguidas y, si falla, los vuelve a poner. Mantén pequeña la
  unidad de trabajo: lee los registros de un lote dentro del bucle o por páginas, no todos a la vez.

### Trabajos por lotes

El patrón habitual de un trabajo es procesar cada registro protegido y apuntar los que fallan, para que un registro mal no
pare el lote y el trabajo no se repita para siempre:

```csharp
[Job("release-orders")]
public class ReleaseOrders(ILogger<ReleaseOrders> logger) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var data = context.Data;
        foreach (var order in await data.Query<SalesOrder>().Where(o => o.Status == OrderStatus.Open && !o.ReleaseFailed).ToListAsync())
        {
            var result = await data.TryRunAsync(() => ReleaseAsync(order, data));
            if (result.Succeeded) continue;
            order.ReleaseFailed = true;
            order.ReleaseError = result.Message!;
            logger.LogWarning("Order {No} was not released: {Error}", order.No, result.Message);
        }
    }
}
```

Los registros que fallan guardan su error en un campo que el usuario ve en una lista, y una ejecución posterior se los
salta hasta que alguien los arregla. Ver [Cola de trabajos](../job-queue.md) para los intentos y los reintentos.

## Suscriptores aislados

`[EventSubscriber<Customer>(TableEvent.OnAfterInsert, Isolated = true)]` ejecuta el suscriptor protegido: si falla, lo
que hizo se deshace, el fallo se registra en el log (`DF0603`) y el guardado o la acción que lanzó el evento sigue. Es para
trabajo que no debe parar al usuario, como avisar a otro sistema. Ver [Suscriptores aislados](events.md#suscriptores-aislados).

## Acciones que nunca confirman a medias (`NoCommit`)

`[PageAction("Post", NoCommit = true)]` rechaza `CommitAsync` dentro de la acción, de sus suscriptores y de todo lo que
llamen (`DF0602`): la acción lo guarda todo o nada. Úsalo en acciones cuyo resultado nunca debe quedar a medias, cuando
llaman a código de otras extensiones que podría confirmar.
