# Organization quotas

**English** · [Español](es/quotas.md)

Optional (2026-12-08), off by default: an instance that hosts its own company has nothing to limit. An instance that
sells environments to other organizations turns them on with `DotFoundry__Quotas__Enabled=true`, and the Admin center then
controls, per organization, how many environments it can have, how much storage it can use, which tiers it can choose and
how many requests per minute each environment takes. Quotas work with or without [containers per environment](hosting.md).

## Plans

A **plan** (`dotfoundry_control.quota_plan`, Admin center *Plans*, platform staff only) sets, with 0 meaning no limit:

| Field | Limit |
| --- | --- |
| Production environments, Sandbox environments | Environments of each type the organization can have (`DF0420` when creating or copying one more) |
| Storage (MB) | Databases plus files of all its environments |
| Largest tier | The largest [tier](hosting.md#tiers) an owner can choose (by rank); platform staff can choose any (`DF0422`) |
| Requests per minute | Per environment: pages, API calls and file downloads, not the circuit or static assets (429, `DF0423`) |
| Idle minutes | When its container sandboxes are stopped (0: the instance's) |

Each organization gets a plan on its card (*Plan and usage*, `dotfoundry_control.customer_quota`); without one it gets
`DotFoundry__Quotas__DefaultPlan`, and without that, no limits.

## Storage and read-only

The `dotfoundry:quota-usage` job (queue `environments`, every `MeasureEveryMinutes`, hourly by default) measures each
environment's database (`pg_database_size`) and its stored files (`stored_file.size`), adds them up per organization and
records them on its quota row. With the default file store the files are inside the database, so they are subtracted
from the database size and counted only as files. The organization card shows the usage and the limit; *Measure usage now* on the Plans page
runs it at once.

Over the limit, the organization gets a grace period (`GraceDays`, 7 days) and then becomes **read-only**:

- saving new or changed records of extension tables, and uploading files, fails with `DF0421`;
- deleting is allowed, so the organization can free space, and so are the platform's other tables (settings, job and
  email logs), so people can still sign in and work with what they have.

The next measurement under the limit (after deleting data or moving to a larger plan) clears it.

Every process reads plans, tiers and read-only organizations into memory once a minute (`QuotaRefresher`), so an
environment container applies a change made on the main instance within a minute; the main instance applies its own
changes at once.

## Configuration

| Variable | Default | Purpose |
| --- | --- | --- |
| `DotFoundry__Quotas__Enabled` | `false` | Turns quotas on: plans in the Admin center and the limits above |
| `DotFoundry__Quotas__DefaultPlan` | (empty) | Plan of an organization that has none; empty means no limits for it |
| `DotFoundry__Quotas__GraceDays` | `7` | Days over the storage limit before read-only |
| `DotFoundry__Quotas__MeasureEveryMinutes` | `60` | Minutes between storage measurements |

## Errors (`DF0420`–`DF0429`)

`QuotaErrors` (`src/DotFoundry.Runtime/Quotas/QuotaOptions.cs`); the list is in [errors.md](errors.md#organization-quotas-df0420df0429).

## Tests

`QuotaTests`: environment counts by type, tiers within the plan for owners and any for staff, the grace period, read-only
saves with deletes still allowed and recovery under a larger plan, and nothing limited when quotas are off.
