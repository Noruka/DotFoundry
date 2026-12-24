# Job queue

**English** · [Español](es/job-queue.md)

Each environment has a **job queue**: a table of entries that say which extension job runs, in which company, with which
parameters, when, and how many times it is retried. The administrator sees and changes it like any other page;
extensions declare their jobs with `[Job]` and create entries from code with `IJobQueue` (2026-12-03, "job queue" plan
of the base system review, item 3.3). The table is in charge; Hangfire only executes.

## For environment administrators

The pages are in Ctrl+K (*Administration* category):

| Page | Address | Purpose |
| --- | --- | --- |
| *Job Queue Entries* / *Job Queue Entry* | `job-queue-entries` | The entries: job, description, company, status, recurrence, next run, attempts and last error. *In error*, *On hold* and *Running* views. |
| *Job Queue Log Entries* / *Job Queue Log Entry* | `job-queue-log-entries` | Each run: entry, attempt, status, start and end, user, error message and stack trace. *Errors* view. Read-only. |
| *Job Queue Categories* | `job-queue-categories` | The categories (code and description). |

The old `background-jobs` address leads to *Job Queue Entries*. The administrator home page has the **Job queue entries
in error** cue. Platform jobs (creating, copying and deleting environments, validating packages) are not here but in
*Operations* of the [Admin center](admin-center.md).

### Statuses

| Status | What it means |
| --- | --- |
| *On Hold* | Waiting: it does not run. It is how an entry created by hand starts and how an entry of an uninstalled extension is left. |
| *Ready* | Ready: it runs when *Next Run* arrives. |
| *In Process* | Running. It cannot be put on hold or run again until it finishes. |
| *Error* | It failed on all its attempts, or someone closed its run. It does not run again until someone sets it to ready. |
| *Finished* | A recurring entry that has no more runs (*Expires At* has passed). |

Actions of the list and the card:

- **Set Status to Ready** checks the entry (company, days or cron, time zone, required parameters), calculates the
  next run, resets the attempts and assigns it to the acting user: the job will run **as that user**, with their
  permissions. If that user later no longer exists or cannot sign in, the run fails with a message saying so.
- **Set On Hold** stops it.
- **Run Once Now** runs it once right away without changing its schedule.
- **Add declared parameters** adds, empty, the parameters the job declares that the entry does not have.
- **Show Error** shows the message and stack trace of the last failed run; **Log Entries** opens its log.

### Scheduling

On the card, the *Recurrence* group:

- Without *Recurring*, the entry runs once (at *Earliest Start* or right away) and **is deleted when it finishes
  successfully**. This is what `IJobScheduler` creates.
- With *Recurring* and a **Cron Expression** (five fields: minute, hour, day, month, day of week), the next match.
- With *Recurring* and no cron: the days checked in **Run On** between **Starting Time** and **Ending Time** (the window can
  cross midnight: from 22:00 to 02:00 is the night of the checked day), every **Minutes between Runs** since the previous
  run; with 0 minutes, once a day at the starting time.
- **Earliest Start** delays the first run; after **Expires At** it no longer runs (it becomes *Finished*).
- Times are **wall-clock times in the entry's time zone** (*Time Zone*; if empty, the environment's; then
  `DotFoundry:TimeZone`; then UTC). With daylight saving changes, a time that does not exist moves to the next one that does
  (02:30 on the day the clock moves forward is 03:00) and a repeated time counts the first time.

### Attempts, timeout and categories

- **Maximum Attempts** (1 by default: no retries) and **Rerun Delay (sec.)**: a failed attempt goes back to the queue
  after that many seconds while attempts remain; the last one leaves the entry in *Error* with the message in *Last Error*.
  A recurring entry that finishes successfully resets its attempts and is scheduled for the next time.
  A job that processes many records should not fail as a whole because of one: it runs each record with `TryRunAsync`
  and notes the ones that fail ([Batch jobs](sdk/protected-work-errors.md#batch-jobs)).
- **Transient failures**: a run that fails on a lock held by another session, a deadlock or a serialization failure, and
  had not committed anything, runs again from the start after 1 second and then after 5 (`TransientRetries`, 2). These
  repeats happen inside the same attempt: they do not use one of the entry's attempts, and the log shows a single line.
  The server log records each one with `DF0531`. A run that already called `CommitAsync` is not repeated.
- **Timeout (min.)** (60 by default; 0 for no limit): after that time the run is canceled, rolled back and counts as
  failed (`DF0386`).
- **Stopping a run**: closing it in [Active sessions](environments.md#active-sessions) cancels it and leaves the entry in
  *Error* without using its remaining attempts, recurring entries included.
- **Category**: two entries in the same category never run at the same time (for example, two postings of the same
  journal). Without a category there is no exclusion. An entry never overlaps with itself: while it is *In Process* it is
  not picked up again.
- If the process running an entry stops (the server restarts), the entry stays *In Process*. After its timeout (or one
  day, without one) plus a margin (`StuckGrace`, 5 minutes), the dispatcher considers it failed, closes its log line with
  the reason and retries it if it has attempts left.

### Installation entries

When an extension is installed (and when a company is created), each `[Job(Cron = …)]` creates a **ready, recurring**
entry with that cron in UTC, one per company if the job is per company (*Created by Installation*). It is only the initial
value: nothing overwrites what the administrator changes, and if they delete it, it does not come back. When the extension
is uninstalled its entries go to *On Hold* with the reason in *Last Error*; when it is installed again they must be set to
ready.

### Host options

Section `DotFoundry:JobQueue` (variables `DotFoundry__JobQueue__*`):

| Option | Default | What it is |
| --- | --- | --- |
| `Interval` | `00:01:00` | How often the dispatcher checks the queue (it also wakes up when a ready entry is committed) |
| `BatchSize` | `50` | Maximum entries it takes in each pass per environment |
| `LogRetentionDays` | `30` | Days the log is kept (recurring job `dotfoundry:job-queue-log-retention`, 2:00 UTC) |
| `StuckGrace` | `00:05:00` | Margin over the timeout before an in-process entry is considered crashed |
| `TransientRetries` | `2` | Times a run is repeated after a transient database failure (1 s, then 5 s); 0 turns it off |

## For extension developers

```csharp
[Job("post-batch", Caption = "Post batch", MaxAttempts = 3, RerunDelaySeconds = 300, Category = "POSTING")]
[JobParameter("batch", Required = true, Description = "The batch to post.")]
public sealed class PostBatchJob(IPostingService posting) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var batch = context.Parameter("batch")!;
        await posting.PostAsync(context.Data, batch, context.CancellationToken);
        // context.Entry: entry id, description, attempt (from 1) and whether it is recurring.
    }
}
```

- `[Job]` declares the job (Hangfire `extensions` queue). `Cron`, `TimeoutMinutes`, `MaxAttempts`, `RerunDelaySeconds` and
  `Category` are **initial values** for new entries; `PerCompany` (the default) says whether an entry has a company.
- `[JobParameter("name", Required, Description)]` (repeatable) declares the parameters: the card adds them to the entry
  and an empty required one prevents setting it to ready. Parameters are text; `context.Parameter(name)` reads them.
- The compiler checks parameter names (a letter followed by letters, digits, `_` or `-`, up to 50, no duplicates;
  `DF0260`), attempts (≥ 1) and delays (≥ 0) (`DF0261`) and the category (uppercase letters, digits and hyphens, up to 20;
  `DF0262`).
- **Enqueue once**: `IJobScheduler.EnqueueAsync<TJob>(parameters, company)` or `ScheduleAsync(delay, …)`. It creates a
  one-time entry in the caller's transaction (if it is rolled back, nothing remains), which runs as whoever enqueued it.
- **Schedule**: `IJobQueue` by injection (actions, subscribers, jobs, services):

  ```csharp
  var id = await queue.CreateAsync<PostBatchJob>(new JobQueueEntryOptions
  {
      Description = "Nightly posting", Recurring = true, Days = JobQueueDays.Weekdays, StartingTime = new(22, 0),
      Parameters = new Dictionary<string, string> { ["batch"] = "DEFAULT" },
  });
  await queue.SetOnHoldAsync(id);   // SetReadyAsync, RunNowAsync
  ```

  Whatever is not given in `JobQueueEntryOptions` takes the value from `[Job]`; `OnHold = true` leaves it on hold. It runs
  in the caller's transaction.
- Integration **events**, published as the system in the entry's company, each in its own transaction (a failing
  subscriber is only written to the log): `JobQueueEntryStarting`, `JobQueueEntryFinished` (with the duration) and
  `JobQueueEntryFailed` (with the error and `WillRetry`). For example, to send an email when a job ends in error.

## Permissions

The **JOBQUEUE** system set gives full access to the entries, their parameters and the categories, and read access to
the log. The actions that change the status require `Modify`. Nobody changes the log from the application: only the
platform writes it and retention deletes it.

## How it works

- Per-environment tables (`dotfoundry` schema, company in a column like email): `job_queue_entry`, `job_queue_parameter`
  (key entry + name, deleted with the entry), `job_queue_log_entry` (auto-increment, no foreign key to the entry, which may
  have been deleted) and `job_queue_category`. `job_definition` is a virtual table with the model's jobs (lookup of the
  *Job* field).
- `JobQueueDispatcher` (`BackgroundService`, only with `RunJobServer`) goes through each environment: first the watchdog
  for crashed entries and then it takes the ready entries whose time has come with `FOR UPDATE SKIP LOCKED`, one per
  category and none from a busy category; it moves them to *In Process* with the attempt incremented and enqueues
  `ExtensionJobRunner.RunEntryAsync` in Hangfire. With several instances, no entry is taken twice.
- `ExtensionJobRunner.RunEntryAsync` opens the log line, publishes *Starting*, runs the job (as the entry's user, with its
  company, its timeout and in its `UnitOfWorkScope`) and in another transaction closes the entry (next run, deletion or
  retry) and the line; then it publishes *Finished* or *Failed*.
- `NextRunCalculator` calculates the next run (Cronos for cron) and `JobQueueSeeder` seeds entries and puts them on hold
  (`ExtensionLifecycleRunner.ReconcileAsync` and when a company is created).
- On startup the old extension recurring jobs are removed from Hangfire (`LegacyRecurringJobs`): scheduling lives in the
  queue.

## Errors

| Code | When |
| --- | --- |
| `DF0260` | Job parameter badly named or duplicated |
| `DF0261` | Attempts less than 1, negative delay or timeout |
| `DF0262` | Category with an invalid format |
| `DF0263` | The entry cannot be set to ready or run (job not installed, company, days, cron, time zone, parameters) |
| `DF0264` | The entry does not exist |

## Tests

- xunit: `JobQueueTests` (next run with days, windows, cron and daylight saving changes; compiler; seeding; retries;
  categories and two dispatchers; parameters; `IJobQueue` from a job; watchdog; uninstallation; log and retention),
  `ExtensibilityRuntimeTests` (Fabrikam's seeded entry with *Run Once Now*) and `HardeningJobTests`.
- Playwright: `tests/e2e/job-queue.mjs`.
