# Services and background jobs

**English** · [Español](../es/sdk/services-jobs.md)

An extension registers its own services for dependency injection, and receives the platform's ones the same way.
Background work is a job: a class that the environment's job queue runs once, after a delay or on a schedule, in its
own transaction.

```csharp
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}

[Job("add-daily-mileage", Caption = "Add daily mileage", Cron = "0 3 * * *", MaxAttempts = 3, RerunDelaySeconds = 300)]   // PerCompany = true by default
[JobParameter("km", Description = "Kilometres added to each vehicle in service (100 if empty).")]
public sealed class AddDailyMileageJob : IJob
{
    public Task RunAsync(JobContext context) { /* context.Data, context.Company, context.Parameter("km") */ }
}
```

- `IExtensionStartup` registers the extension's services (`Microsoft.Extensions.DependencyInjection.Abstractions`
  is the only dependency `DotFoundry.Sdk` adds). Each environment has one container per model
  (`ExtensionServiceProvider`) and each execution of extension code (action, subscriber, job, installation step)
  opens a scope in which the platform's services are also resolved: `IDataContext`, `ICurrentUser`, `IPermissions`,
  `ITenantContext`, `ICompanyContext`, `IEventPublisher`, `IJobScheduler`, `IJobQueue`, `ILogger<T>`,
  `ITelemetry<T>` ([Telemetry](../telemetry.md)), `TimeProvider`. Page actions accept those services as parameters.
- `[Job]` + `IJob` declares a job, which runs through the environment's [job queue](../job-queue.md). With
  `Cron` (five fields, UTC) installation creates a recurring entry per company (unless `PerCompany = false`) that the
  administrator can change; `TimeoutMinutes`, `MaxAttempts`, `RerunDelaySeconds` and `Category` are the entries' initial
  values, and `[JobParameter]` declares the parameters. Once: `IJobScheduler.EnqueueAsync<TJob>(parameters,
  company)` or `ScheduleAsync` with a delay; scheduling from code: `IJobQueue`. Each execution is a transaction with the
  company set; `DF0054` for an `IJob` without the attribute, a repeated name or an invalid cron, `DF0260`–`DF0262` for
  parameters, attempts and category.
- Job robustness: what is enqueued from an action or a subscriber **is enqueued on commit** of the transaction (if it is
  rolled back, nothing is enqueued) and **runs as whoever enqueued it** or set the entry to ready, with their permissions
  (if the user no longer exists, it fails with a message); installation entries run as the system. An entry **does not
  overlap** with itself (while it is in process it is not picked up again), and neither do two of the same category.
  The timeout cancels a run that drags on and leaves it failed (`DF0386`); the remaining attempts retry it.
