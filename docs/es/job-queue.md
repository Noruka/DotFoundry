# Cola de trabajos

[English](../job-queue.md) · **Español**

Cada entorno tiene una **cola de trabajos**: una tabla de entradas que dicen qué job de una extensión corre, en qué
empresa, con qué parámetros, cuándo y cuántas veces se reintenta. El administrador la ve y la cambia como cualquier otra
página; las extensiones declaran sus jobs con `[Job]` y crean entradas desde el código con `IJobQueue` (03/12/2026, plan
«cola de trabajos» del repaso del sistema base, punto 3.3). La tabla manda; Hangfire solo ejecuta.

## Para quien administra un entorno

Las páginas están en Ctrl+K (categoría *Administration*):

| Página | Dirección | Para qué |
| --- | --- | --- |
| *Job Queue Entries* / *Job Queue Entry* | `job-queue-entries` | Las entradas: job, descripción, empresa, estado, recurrencia, próxima ejecución, intentos y último error. Vistas *In error*, *On hold* y *Running*. |
| *Job Queue Log Entries* / *Job Queue Log Entry* | `job-queue-log-entries` | Cada ejecución: entrada, intento, estado, inicio y fin, usuario, mensaje y pila del error. Vista *Errors*. De solo lectura. |
| *Job Queue Categories* | `job-queue-categories` | Las categorías (código y descripción). |

La dirección antigua `background-jobs` lleva a *Job Queue Entries*. El inicio del administrador tiene el indicador **Job
queue entries in error**. Los trabajos de la plataforma (crear, copiar y borrar entornos, validar paquetes) no están aquí,
sino en *Operations* del [centro de administración](admin-center.md).

### Estados

| Estado | Qué quiere decir |
| --- | --- |
| *On Hold* | En espera: no corre. Es como nace una entrada creada a mano y como queda la de una extensión desinstalada. |
| *Ready* | Preparada: corre cuando llega *Next Run*. |
| *In Process* | Ejecutándose. No se puede poner en espera ni ejecutar otra vez hasta que acabe. |
| *Error* | Falló en todos sus intentos, o alguien cerró su ejecución. No vuelve a correr hasta que alguien la ponga preparada. |
| *Finished* | Una recurrente que ya no tiene más ejecuciones (pasó *Expires At*). |

Acciones de la lista y de la ficha:

- **Set Status to Ready** comprueba la entrada (empresa, días o cron, zona horaria, parámetros obligatorios), calcula la
  próxima ejecución, pone a cero los intentos y la apunta a quien actúa: el job correrá **como ese usuario**, con sus
  permisos. Si después el usuario ya no existe o no puede iniciar sesión, la ejecución falla con un mensaje que lo dice.
- **Set On Hold** la para.
- **Run Once Now** la ejecuta enseguida una vez sin cambiar su programación.
- **Add declared parameters** añade, vacíos, los parámetros que declara el job y que la entrada no tiene.
- **Show Error** enseña el mensaje y la pila de la última ejecución fallida; **Log Entries** abre su registro.

### Programación

En la ficha, el grupo *Recurrence*:

- Sin *Recurring*, la entrada corre una vez (en *Earliest Start* o enseguida) y **se borra al acabar bien**. Es lo que
  crea `IJobScheduler`.
- Con *Recurring* y **Cron Expression** (cinco campos: minuto, hora, día, mes, día de la semana), la siguiente coincidencia.
- Con *Recurring* sin cron: los días marcados en **Run On** entre **Starting Time** y **Ending Time** (la ventana puede
  cruzar la medianoche: de 22:00 a 02:00 es la noche del día marcado), cada **Minutes between Runs** desde la ejecución
  anterior; con 0 minutos, una vez al día a la hora de inicio.
- **Earliest Start** retrasa la primera ejecución; pasado **Expires At** ya no corre (queda *Finished*).
- Las horas son **de pared en la zona de la entrada** (*Time Zone*; vacía, la del entorno; luego `DotFoundry:TimeZone`;
  luego UTC). Con los cambios de hora, una hora que no existe pasa a la siguiente que sí (las 02:30 del día que se adelanta
  el reloj son las 03:00) y una que se repite cuenta la primera vez.

### Intentos, tiempo máximo y categorías

- **Maximum Attempts** (1 por defecto: sin reintentos) y **Rerun Delay (sec.)**: un intento fallido vuelve a la cola
  pasados esos segundos mientras queden intentos; el último deja la entrada en *Error* con el mensaje en *Last Error*. Una
  recurrente que acaba bien pone a cero los intentos y se programa para la siguiente vez.
  Un job que procesa muchos registros no debería fallar entero por uno: ejecuta cada registro con `TryRunAsync` y apunta
  los que fallan ([Trabajos por lotes](sdk/protected-work-errors.md#trabajos-por-lotes)).
- **Fallos transitorios**: una ejecución que falla por un bloqueo de otra sesión, un interbloqueo o un fallo de
  serialización, y que no había confirmado nada, se repite desde el principio pasado 1 segundo y después pasados 5
  (`TransientRetries`, 2). Estas repeticiones ocurren dentro del mismo intento: no gastan intentos de la entrada y el
  registro muestra una sola línea. El log del servidor anota cada una con `DF0531`. Una ejecución que ya llamó a
  `CommitAsync` no se repite.
- **Timeout (min.)** (60 por defecto; 0 sin límite): pasado ese tiempo se cancela la ejecución, se revierte y cuenta como
  fallida (`DF0386`).
- **Parar una ejecución**: cerrarla en [Active sessions](environments.md#sesiones-activas) la cancela y deja la entrada en
  *Error* sin gastar los intentos que le quedan, también si es recurrente.
- **Category**: dos entradas de la misma categoría nunca corren a la vez (por ejemplo, dos registros de un mismo diario).
  Sin categoría no hay exclusión. Una entrada no se solapa nunca consigo misma: mientras está *In Process* no se vuelve a
  tomar.
- Si el proceso que ejecutaba una entrada se detiene (se reinicia el servidor), la entrada se queda *In Process*. Pasados
  su tiempo máximo (o un día, sin él) y un margen (`StuckGrace`, 5 minutos), el despachador la da por fallida, cierra su
  línea del registro con el motivo y la reintenta si le quedan intentos.

### Entradas de la instalación

Al instalar una extensión (y al crear una empresa), cada `[Job(Cron = …)]` crea una entrada **preparada y recurrente**
con ese cron en UTC, una por empresa si el job es por empresa (*Created by Installation*). Es solo el valor inicial: lo
que el administrador cambie no lo pisa nadie, y si la borra no vuelve. Al desinstalar la extensión sus entradas pasan a
*On Hold* con el motivo en *Last Error*; al volver a instalarla hay que ponerlas preparadas.

### Opciones del host

Sección `DotFoundry:JobQueue` (variables `DotFoundry__JobQueue__*`):

| Opción | Por defecto | Qué es |
| --- | --- | --- |
| `Interval` | `00:01:00` | Cada cuánto mira la cola el despachador (además, se despierta al confirmar una entrada preparada) |
| `BatchSize` | `50` | Entradas que toma como mucho en cada pasada por entorno |
| `LogRetentionDays` | `30` | Días que se guarda el registro (job recurrente `dotfoundry:job-queue-log-retention`, 2:00 UTC) |
| `StuckGrace` | `00:05:00` | Margen sobre el tiempo máximo antes de dar por caída una entrada en proceso |
| `TransientRetries` | `2` | Veces que se repite una ejecución tras un fallo transitorio de la base de datos (1 s, después 5 s); 0 lo desactiva |

## Para quien escribe una extensión

```csharp
[Job("post-batch", Caption = "Post batch", MaxAttempts = 3, RerunDelaySeconds = 300, Category = "POSTING")]
[JobParameter("batch", Required = true, Description = "The batch to post.")]
public sealed class PostBatchJob(IPostingService posting) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var batch = context.Parameter("batch")!;
        await posting.PostAsync(context.Data, batch, context.CancellationToken);
        // context.Entry: id de la entrada, descripción, intento (desde 1) y si es recurrente.
    }
}
```

- `[Job]` declara el job (cola `extensions` de Hangfire). `Cron`, `TimeoutMinutes`, `MaxAttempts`, `RerunDelaySeconds` y
  `Category` son **valores iniciales** de las entradas nuevas; `PerCompany` (por defecto) dice si una entrada lleva empresa.
- `[JobParameter("nombre", Required, Description)]` (repetible) declara los parámetros: la ficha los añade a la entrada y
  uno obligatorio vacío impide ponerla preparada. Los parámetros son texto; `context.Parameter(nombre)` los lee.
- El compilador comprueba nombres de parámetro (letra y luego letras, cifras, `_` o `-`, hasta 50, sin repetir; `DF0260`),
  intentos (≥ 1) y esperas (≥ 0) (`DF0261`) y la categoría (mayúsculas, cifras y guiones, hasta 20; `DF0262`).
- **Encolar una vez**: `IJobScheduler.EnqueueAsync<TJob>(parámetros, empresa)` o `ScheduleAsync(retraso, …)`. Crea una
  entrada de un solo uso en la transacción de quien llama (si se revierte, no queda nada), que corre como quien la encola.
- **Programar**: `IJobQueue` por inyección (acciones, suscriptores, jobs, servicios):

  ```csharp
  var id = await queue.CreateAsync<PostBatchJob>(new JobQueueEntryOptions
  {
      Description = "Nightly posting", Recurring = true, Days = JobQueueDays.Weekdays, StartingTime = new(22, 0),
      Parameters = new Dictionary<string, string> { ["batch"] = "DEFAULT" },
  });
  await queue.SetOnHoldAsync(id);   // SetReadyAsync, RunNowAsync
  ```

  Lo que no se da en `JobQueueEntryOptions` toma el valor de `[Job]`; `OnHold = true` la deja en espera. Va en la
  transacción de quien llama.
- **Eventos** de integración, publicados como el sistema en la empresa de la entrada y cada uno en su propia transacción
  (un suscriptor que falla solo se apunta en el log): `JobQueueEntryStarting`, `JobQueueEntryFinished` (con la duración) y
  `JobQueueEntryFailed` (con el error y `WillRetry`). Por ejemplo, para mandar un correo cuando un job queda en error.

## Permisos

El conjunto del sistema **JOBQUEUE** da todo sobre las entradas, sus parámetros y las categorías, y lectura del registro.
Las acciones que cambian el estado piden `Modify`. El registro no lo cambia nadie desde la aplicación: solo la plataforma
lo escribe y la retención lo borra.

## Cómo funciona

- Tablas por entorno (esquema `dotfoundry`, empresa en columna como el correo): `job_queue_entry`, `job_queue_parameter`
  (clave entrada + nombre, se borra con la entrada), `job_queue_log_entry` (autoincremental, sin clave foránea a la
  entrada, que puede haberse borrado) y `job_queue_category`. `job_definition` es una tabla virtual con los jobs del
  modelo (lookup del campo *Job*).
- `JobQueueDispatcher` (`BackgroundService`, solo con `RunJobServer`) pasa por cada entorno: primero el vigilante de las
  entradas caídas y después toma las preparadas cuya hora llegó con `FOR UPDATE SKIP LOCKED`, una por categoría y ninguna
  de una categoría ocupada; las pasa a *In Process* con el intento sumado y encola `ExtensionJobRunner.RunEntryAsync` en
  Hangfire. Con varias instancias, ninguna entrada se toma dos veces.
- `ExtensionJobRunner.RunEntryAsync` abre la línea del registro, publica *Starting*, ejecuta el job (como el usuario de la
  entrada, con su empresa, su tiempo máximo y en su `UnitOfWorkScope`) y en otra transacción cierra la entrada (siguiente
  ejecución, borrado o reintento) y la línea; después publica *Finished* o *Failed*.
- `NextRunCalculator` calcula la próxima ejecución (Cronos para el cron) y `JobQueueSeeder` siembra y pone en espera
  (`ExtensionLifecycleRunner.ReconcileAsync` y al crear una empresa).
- Al arrancar se quitan de Hangfire los recurrentes antiguos de las extensiones (`LegacyRecurringJobs`): la programación
  vive en la cola.

## Errores

| Código | Cuándo |
| --- | --- |
| `DF0260` | Parámetro de job mal nombrado o repetido |
| `DF0261` | Intentos menores que 1, espera o tiempo máximo negativos |
| `DF0262` | Categoría con un formato que no vale |
| `DF0263` | La entrada no se puede preparar o ejecutar (job no instalado, empresa, días, cron, zona, parámetros) |
| `DF0264` | La entrada no existe |

## Pruebas

- xunit: `JobQueueTests` (próxima ejecución con días, ventanas, cron y cambios de hora; compilador; siembra; reintentos;
  categorías y dos despachadores; parámetros; `IJobQueue` desde un job; vigilante; desinstalación; registro y retención),
  `ExtensibilityRuntimeTests` (la entrada sembrada de Fabrikam con *Run Once Now*) y `HardeningJobTests`.
- Playwright: `tests/e2e/job-queue.mjs`.
