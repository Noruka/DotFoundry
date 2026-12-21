# Acceso a datos

[English](../../sdk/data-access.md) · **Español**

El código de una extensión lee y escribe con `IDataContext` (acciones, suscriptores, jobs, instalación y ganchos de tabla),
siempre dentro de la transacción de la acción:

- **Consultas LINQ** con `Query<T>()`. Ven los cambios pendientes: antes de ejecutar una consulta, lo añadido, cambiado o
  borrado y aún sin escribir se guarda dentro de la misma transacción, así que no hace falta `SaveChangesAsync` entre un cambio y la consulta que lo cuenta. `SaveChangesAsync`
  solo sirve ya para conocer un id autoincremental antes de seguir.
- **Lectura por clave**: `await data.GetAsync<Plan>("BUSINESS")` (los valores en el orden de los campos
  `[Key]`, sin la empresa; un enumerado puede ir como texto) devuelve la fila rastreada con sus extensiones de tabla, o
  lanza el error de siempre: «The Plan does not exist. Identification fields and values: Code='BUSINESS'».
  `FindAsync<T>(…)` hace lo mismo y devuelve null. Las dos miran antes lo que ya rastrea la unidad de trabajo, también lo
  añadido y aún sin escribir.
- **Ganchos y reglas de tabla con datos**: `OnInsertAsync`, `OnModifyAsync` y `OnDeleteAsync` reciben el
  `IDataContext` de la misma transacción. Por defecto llaman al gancho sin
  datos (`OnInsert`…), así que una tabla sobrescribe uno u otro. Las reglas asíncronas `MustAsync` y las reacciones
  `OnChange` de las [Reglas de validación](validations.md) también lo reciben. La regla que mira otra tabla vive así en su
  tabla y no en un suscriptor (los suscriptores siguen para lo que necesita un servicio inyectado o para reaccionar desde
  otra extensión):

```csharp
public static void Validations(ValidationBuilder<Booking> v)
    => v.OnChange(x => x.ServiceCode, async (x, data, ct) =>
    {
        if (await data.FindAsync<Service>(x.ServiceCode) is { } service)
        {
            x.EndTime = x.StartTime.AddMinutes(service.DurationMinutes);
            x.Price = service.Price * x.Attendees;
        }
    });
```

- **Valor anterior**: `await data.OriginalAsync(this)` en `OnModifyAsync`/`OnDeleteAsync`
  (o `data.OriginalAsync(fila)` en un suscriptor de antes o después de escribir) da una copia sin rastrear de la fila tal
  como estaba guardada al empezar el guardado; null en una fila nueva. Sirve para el historial de cambios o para comparar
  un estado. La ficha, la lista y la API escriben la fila entera, así que `TableService` lee antes sus valores guardados
  (una consulta más por guardado). Una extensión de tabla pide el suyo con su fila: `data.OriginalAsync(fila.Extension<X>())`.

```csharp
[EventSubscriber<ApprovalDocumentValue>(TableEvent.OnAfterModify)]
public async Task Log(ApprovalDocumentValue value, IDataContext data)
{
    if (await data.OriginalAsync(value) is { } before && before.Value != value.Value)
        data.Add(new ApprovalValueChange { ApprovalNo = value.ApprovalNo, OldValue = before.Value, NewValue = value.Value });
}
```

Límites: los ganchos de guardado corren dentro del propio guardado, así que sus consultas ven la base y no las filas de ese
mismo lote (`GetAsync`/`FindAsync` sí las encuentran, porque miran primero lo rastreado). Un cambio de campo ejecuta sus
reglas y reacciones desde la ficha o la lista en una transacción corta: lo que cambien en otras tablas se confirma con ella,
la fila validada se guarda después como siempre. `EntityTools.Validate` (sin datos) falla con un error claro si una regla o
reacción intenta consultar.

## Consultas asíncronas

Las extensiones solo ven el SDK, así que los operadores asíncronos de EF Core no están; los del SDK
están en `using DotFoundry.Linq;`: `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `FirstAsync`, `FirstOrDefaultAsync`,
`SingleOrDefaultAsync`, `CountAsync`, `AnyAsync`, `SumAsync`, `MinAsync` y `MaxAsync`, con lo pendiente guardado antes como
cualquier consulta de `IDataContext`. Sobre una consulta en memoria (pruebas, tablas virtuales) se ejecutan sin más.

## Bloqueos y confirmar a mitad

```csharp
// Bloquea solo las filas que devuelve esta consulta hasta el final de la transacción.
var setup = await data.Query<SalesSetup>().ForUpdate().SingleAsync();
setup.LastEntryNo++;

// Desde aquí, toda lectura de la tabla en esta transacción bloquea (Query, FindAsync, GetAsync).
data.LockTable<LedgerEntry>();
var last = await data.Query<LedgerEntry>().OrderByDescending(e => e.EntryNo).FirstOrDefaultAsync();

// Sin esperar: error al momento si otra sesión la tiene, o saltar las bloqueadas (para repartir una cola).
var next = await data.Query<Task>().Where(t => t.Status == TaskStatus.Ready).ForUpdate(LockWait.SkipLocked).FirstOrDefaultAsync();

// En un proceso largo: lo hecho queda aunque lo siguiente falle.
if (++batch % 500 == 0) await data.CommitAsync(cancellationToken);
```

- `ForUpdate(LockWait.Wait | NoWait | SkipLocked)` añade `FOR UPDATE OF` la tabla de la consulta (no las de un `LEFT JOIN`).
  PostgreSQL no bloquea agregados: `ForUpdate()` seguido de `Count`, `Sum`, `Any`, `GroupBy`, `Distinct`… es un error claro
  al ejecutar y un aviso del analizador (`DF0193`). Se leen las filas con `ForUpdate` y se cuentan después.
- `LockTable<T>()` hace que toda lectura de la tabla bloquee hasta el próximo `CommitAsync` o el final de la transacción.
  `FindAsync`/`GetAsync` releen bloqueada la copia que ya rastreaba la unidad de trabajo si no tiene cambios.
- Cada transacción espera como mucho `DotFoundry:Data:LockTimeout` (10 s) a que otra suelte una fila. Si se agota, o hay
  un interbloqueo, el usuario ve «We can't save your changes right now, because a record in table '…' is being updated in
  a transaction done by another session.» y la transacción se revierte.
- `CommitAsync` guarda lo pendiente, confirma y abre otra transacción en el mismo contexto: las filas rastreadas siguen
  rastreadas y los bloqueos se sueltan. Vale en acciones, jobs, suscriptores de eventos de integración y pasos de
  instalación. Se niega con `PlatformException` dentro de un guardado (los ganchos `OnInsert`… y los suscriptores de eventos
  de tabla; el analizador avisa con `DF0192`), de una validación de campo, de la transacción compartida de una inserción
  profunda o un grupo atómico de `$batch` de la API, de un trabajo protegido (`TryRunAsync`, `DF0601`) y de una acción con
  `NoCommit = true` (`DF0602`).
- Si una acción falla después de un `CommitAsync`, lo confirmado queda y solo se revierte el resto; la página se recarga
  para no enseñar datos viejos. Un proceso que confirma por lotes tiene que poder reanudarse: un job que falla y se repite
  vuelve a hacer lo que ya confirmó.
- Para dejar que una parte falle sin que falle el resto, en lugar de confirmar antes de ella, ejecútala con
  `data.TryRunAsync(…)`: si falla, solo se deshace lo que hizo y se devuelve su error ([Errores y trabajo protegido](protected-work-errors.md#trabajo-protegido-tryrunasync)).
