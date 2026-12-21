# Servicios y trabajos en segundo plano

[English](../../sdk/services-jobs.md) · **Español**

Una extensión registra sus propios servicios para la inyección de dependencias, y recibe los de la plataforma de la misma
forma. El trabajo en segundo plano es un job: una clase que la cola de trabajos del entorno ejecuta una vez, tras un
retraso o según una programación, en su propia transacción.

```csharp
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}

[Job("add-daily-mileage", Caption = "Add daily mileage", Cron = "0 3 * * *", MaxAttempts = 3, RerunDelaySeconds = 300)]   // PerCompany = true por defecto
[JobParameter("km", Description = "Kilometres added to each vehicle in service (100 if empty).")]
public sealed class AddDailyMileageJob : IJob
{
    public Task RunAsync(JobContext context) { /* context.Data, context.Company, context.Parameter("km") */ }
}
```

- `IExtensionStartup` registra los servicios de la extensión (`Microsoft.Extensions.DependencyInjection.Abstractions`
  es la única dependencia que añade `DotFoundry.Sdk`). Cada entorno tiene un contenedor por modelo
  (`ExtensionServiceProvider`) y cada ejecución de código de extensión (acción, suscriptor, job, paso de instalación)
  abre un ámbito en el que también se resuelven los de la plataforma: `IDataContext`, `ICurrentUser`, `IPermissions`,
  `ITenantContext`, `ICompanyContext`, `IEventPublisher`, `IJobScheduler`, `IJobQueue`, `ILogger<T>`,
  `ITelemetry<T>` ([Telemetría](../telemetry.md)), `TimeProvider`. Las acciones de página aceptan esos servicios como
  parámetros.
- `[Job]` + `IJob` declara un job, que se ejecuta por la [cola de trabajos](../job-queue.md) del entorno. Con
  `Cron` (cinco campos, UTC) la instalación crea una entrada recurrente por empresa (salvo `PerCompany = false`) que el
  administrador puede cambiar; `TimeoutMinutes`, `MaxAttempts`, `RerunDelaySeconds` y `Category` son los valores iniciales
  de las entradas, y `[JobParameter]` declara los parámetros. Una vez: `IJobScheduler.EnqueueAsync<TJob>(parámetros,
  empresa)` o `ScheduleAsync` con retraso; programar desde el código: `IJobQueue`. Cada ejecución es una transacción con la
  empresa fijada; `DF0054` para un `IJob` sin atributo, nombre repetido o cron inválido, `DF0260`–`DF0262` para
  parámetros, intentos y categoría.
- Solidez de los jobs: lo que se encola desde una acción o un suscriptor **se encola al confirmar** la transacción (si se
  revierte, no se encola nada) y **corre como quien lo encoló** o puso preparada la entrada, con sus permisos (si el
  usuario ya no existe, falla con un mensaje); las entradas de la instalación corren como el sistema. Una entrada **no se
  solapa** consigo misma (mientras está en proceso no se vuelve a tomar) y dos de la misma categoría tampoco.
  El tiempo máximo cancela una ejecución que se alarga y la deja fallida (`DF0386`); los intentos que quedan la reintentan.
