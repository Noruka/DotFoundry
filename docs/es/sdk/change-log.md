# Registro de cambios

[English](../../sdk/change-log.md) · **Español**

Un registro de cambios **siempre activo**: toda tabla de
PostgreSQL de toda extensión deja constancia de lo que cambia, sin configurar nada. Cada cambio
confirmado deja entradas en la tabla de sistema `dotfoundry.change_log_entry` del entorno:

| Cambio | Entradas |
|---|---|
| Insertar | Una por fila, sin valores (los tiene la propia fila). |
| Modificar | Una por campo que cambió, con el valor anterior y el nuevo. |
| Borrar | Una por fila, con la foto de todos sus campos en `snapshot` (`jsonb`). |

Cada entrada lleva cuándo, quién (`user_id`, `user_code`), el origen (`User`, `API client` o `System`, de los claims de
la sesión), la empresa (vacía en una tabla compartida), la tabla (`esquema.tabla`), la `SystemId` de la fila, su clave en
texto (`No=C0001`) y un `transaction_id` común a todo un guardado. Los valores van como texto invariante: fechas ISO
8601 en UTC, punto decimal, el nombre del miembro de un enumerado. Un campo que alguna página pinta con
`FieldControl.Password` se apunta como `***`: queda que cambió, nunca el valor. Un campo de una extensión de tabla es un
cambio de la fila extendida, con el esquema de la extensión delante (`fabrikam_vehicles.rating`).

## No afecta al guardado

El interceptor compara en memoria los valores originales y los actuales (sin consultas), guarda
las entradas en el contexto y solo las entrega al confirmarse la transacción; una transacción revertida o un guardado
que falla no deja nada. Una cola en memoria del proceso las escribe cada segundo con `COPY` binario, en otra conexión y
otra transacción: si la base no responde, se reintenta, y lo que no se puede escribir (cola llena tras esperar un
segundo, o cinco intentos fallidos) va entero al log de la aplicación en vez de perderse en silencio. Por eso una entrada
aparece alrededor de un segundo después del guardado. Al parar el host con normalidad se escribe lo pendiente; si el
proceso muere de golpe (sin memoria, `kill -9`, el servidor se apaga), se pierde lo que aún estaba en la cola, como mucho
el último segundo de cambios ya confirmados. El registro es un historial para consultar, no una garantía contable.

## Excluir algo

`[NoChangeLog]` en la tabla o en un campo. Es para lo que cambia a cada momento o no tiene interés:
telemetría, colas, el «último número usado» de una serie. Las tablas del sistema que son así (`api_change`, `stored_file`,
la bandeja de informes, paquetes, personalización, disposición de diagramas…) ya lo llevan. Las columnas de sistema
(`system_*`) nunca se registran. En una tabla virtual, un campo calculado o un FlowFilter no hace nada y es `DF0281`.

```csharp
[Table("sensor_reading"), NoChangeLog]          // la tabla entera fuera
public class SensorReading : TableEntity { … }

[NoChangeLog, Field("last_seen")]               // solo este campo fuera
public DateTimeOffset LastSeen { get; set; }
```

## Verlo

La página *Change Log Entries* (Ctrl+K, administración) lista todo el entorno, lo más nuevo primero, con
«Open record» y «Deleted record» (los valores que tenía al borrarse). `card.ChangeLog()` o `list.ChangeLog()` añade a
una página el FactBox *Change Log* con los últimos cambios de la fila y un enlace a la lista filtrada por ella; solo en
listas y fichas cuya tabla tiene registro (si no, `DF0280`). Desde código, `IChangeLog` se recibe por inyección:

```csharp
public async Task Audit(Customer customer, ActionContext<Customer> context, IChangeLog changeLog)
{
    var history = await changeLog.HistoryAsync(customer, take: 20);   // lo más reciente primero
    context.Show("History", string.Join("\n", history.Select(h => $"{h.ChangedAt:g} {h.FieldCaption}: {h.OldValue} → {h.NewValue}")));
}
```

`FlushAsync` escribe ya lo pendiente (para una prueba o un informe que lo necesite al momento).

## Retención y permisos

*Change Log Setup* guarda cuántos días se conservan las entradas (365 por defecto; 0, para
siempre); un job diario borra por lotes lo más antiguo y la acción «Delete old entries» lo hace al momento. Las entradas
no se pueden insertar, cambiar ni borrar desde la aplicación. `CHANGELOG-VIEW` da la lista y el FactBox; `CHANGELOG-ADMIN`,
además, la configuración.

## Límites

Lo que no pasa por EF Core no se registra: `ExecuteUpdate`/`ExecuteDelete` y SQL directo (lo mismo que los
ganchos `OnModify`/`OnDelete`). Tampoco las tablas virtuales (los cambios de seguridad tendrán su propio registro) ni las lecturas
(el registro de accesos es otro desarrollo). La clave de la entrada es un `Guid` v7 (`entry_id`) y no un número correlativo: así no
hace falta una secuencia compartida y el orden por clave es el de captura.
