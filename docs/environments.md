# Environments and companies (multi-company)

**English** · [Español](es/environments.md)

Model (2026-10-10): each **organization** (a control plane customer) has one or more
**environments** (*Production* or *Sandbox*), each environment has one or more **companies**, and the user chooses which company
to work in. Organizations and their environments are created, copied and deleted in the [Admin center](admin-center.md)
(`/admin`, 2026-11-26), which platform staff and the owners of each organization can open.

## Environments: one database per environment

- The **control plane** lives in the database of the `dotfoundry` connection string (the usual one), schema
  `dotfoundry_control`: the tables `customer` (organizations) and `environment` (environments, with their type, status,
  database and which environment they were copied from). Hangfire and security (`dotfoundry_security`) stay there too: **users,
  roles and permissions belong to the platform**, not to each environment, and an `Administrator` is one in every environment.
- Each environment is **its own database** on the same PostgreSQL server, `dotfoundry_env_<customer>_<environment>`
  (`PlatformOptions.EnvironmentDatabasePrefix`), with the schemas of the platform (`dotfoundry`) and of its extensions. The
  environment connects with **its own PostgreSQL role**, which cannot open any other database; the platform's user needs
  `CREATEDB` and `CREATEROLE`; a superuser is replaced on startup by the platform's own role (see [security](security.md#environment-isolation)).
- `EnvironmentRegistry` (singleton) loads the active environments from the control plane at startup and keeps an
  `EnvironmentRuntime` for each one: connection string, its `MetadataModelProvider` and its `ExtensionCatalog` (each environment has its
  own installed extensions and its own model). The control plane is also a runtime (`admin`), with the model
  of `DotFoundry.ControlPlane`.
- When starting with an empty control plane, `EnvironmentProvisioner.EnsureDefaultEnvironmentAsync` creates the customer
  `default`, the environment `production` and the company `Main` (names in `PlatformOptions`), so a new deployment opens with
  an environment ready.
- Create, copy and delete are Hangfire jobs in the `environments` queue (`EnvironmentJobs`): the screen registers the row
  in `Creating`/`Copying`/`Deleting` status and the job does the work (`create database`, `create database … template …`
  after closing the source connections) and leaves it in `Active` or `Failed` with the message. Deleting does not drop the database: it
  sends it to the recycle bin (see "Recycle bin and backups").
  Copying production to a sandbox copies data, companies and installed extensions, and also their files: with the
  default store they are inside the database and travel with it; in any other store the job copies the storage prefix
  `env/<database>/` (on S3, within the service) before leaving the environment `Active`, and deleting an environment
  moves its files to the recycle bin prefix. See [deployment](deployment.md#files-database-local-disk-or-s3).
- Environment names: `^[a-z][a-z0-9-]{1,39}$`, unique across the platform; `admin` is reserved.
- Customer codes (the tenant in the address): `^[a-z0-9][a-z0-9-]{1,39}$`, so a short code (`acme`) or a
  GUID (`77f3b87b-3ce3-472c-b539-8f7f349b4feb`) is valid.
  `EnvironmentProvisioner.NormalizeCustomerCode` lowercases it, and a GUID written another way (uppercase,
  braces, no hyphens) is turned into its hyphenated form; the `customer.code` and `environment.customer_code` columns have
  40 characters.
- The database name is computed by `DatabaseNameFor` only once when the environment is registered and stored in
  `environment.database_name`: create, copy, delete and the file prefix always use that stored value. The
  characters that are not a letter, digit or `_` (the hyphens of a GUID) become `_`, and if the name would exceed the 63
  characters PostgreSQL allows, it is truncated and a hash of the full name is appended, so that two environments do not
  collide.
- **Connections**: each environment has its connection pool with at most `PlatformOptions.EnvironmentMaxPoolSize` (20,
  `DotFoundry__EnvironmentMaxPoolSize`) if the connection string does not set `Maximum Pool Size` (2026-12-03, robustness
  report: with the Npgsql value, 100, two busy environments exhausted the PostgreSQL connections).
- **Where it runs** (2026-12-08): every environment runs in this process unless it is set to run in its own container
  (`environment.hosting`, [Container per environment](hosting.md)). The registry then keeps it as a *remote* environment
  (`EnvironmentRegistry.Remote`, `Describe`, `All`): menus and addresses still list it and requests to it are forwarded.
  `environment.tier_code` and `always_on` set its size and whether its container sleeps.
- **Environments that fail to load**: if an active environment fails at startup (its database does not respond, a rejected schema change,
  an extension's code), it is skipped and the rest start. `EnvironmentRegistry.FailedEnvironments` keeps the reason: the
  *Environments* list in the Admin center shows it in the status and `/health` reports `Degraded`.

### Recycle bin and backups

`DotFoundry.Runtime/Environments/EnvironmentSnapshots` (2026-12-03, robustness report) prevents losing an environment through a click
or through an update that goes wrong:

- **Recycle bin**: deleting an environment renames its database (`<prefix>t<date><hash>`) and moves its files to that name. The environment's
  row is deleted from the control plane.
- **Backup before updating**: when installing a new version of an extension already installed in a
  **production** environment, before touching the schema `create database <prefix>b<date><hash> template <database>` is run (the
  environment's connections are closed for a moment). If the backup fails, the update is not done (`DF0388`). Sandboxes are not backed up.
- Both carry in the database comment (`COMMENT ON DATABASE`) the type, the source database, the date and the reason, and the
  daily job `dotfoundry:environment-snapshots` (`environments` queue) deletes them after
  `PlatformOptions.SnapshotRetentionDays` days (7, `DotFoundry__SnapshotRetentionDays`).
- **Restoring** is manual, done by the operator: `\l+` in `psql` lists the databases with their comment; to roll back,
  the backup is renamed to the environment's database name (`ALTER DATABASE … RENAME TO …`, with the environment stopped or deleted)
  and, if the environment was deleted, its row is registered again in `dotfoundry_control.environment` with that `database_name`.
  The files of a deleted environment are in the `env/<recycle bin name>/` prefix.

This does not replace server backups ([deployment](deployment.md#backups)).

## The session: current environment and company

- `EnvironmentAccessor` (scoped, per circuit) is the session: the current runtime and the current company. It implements
  `ITenantContext` (`TenantId` = environment name) and `ICompanyContext`. Everything scoped that depends on the environment is resolved
  through it: `IMetadataModelProvider`, `ExtensionCatalog`, `IDbContextFactory<PlatformDbContext>`
  (`EnvironmentDbContextFactory`), `SchemaSynchronizer`.
- **The environment is in the address** (item 2, 2026-10-15): every
  page of an environment lives under `/{customer}/{environment}/` (`/default/production/customers/C0001`), so a link says
  which data it leads to and two tabs can have different environments. `EnvironmentAddress` (DotFoundry.UI) recognizes the prefix
  before routing and stores it in the request; `App.razor` sets `<base href="/default/production/">`, so the Blazor
  router sees the usual routes (`customers/C0001`) and the `PageRoutes` addresses are relative to the base. The
  circuit (`_blazor`), the scripts (`_framework`, `_content`) and the files (`files/{id}`) are also served under the
  prefix. Only the account pages (`/account/…`, marked with `[PlatformPage]`) have no prefix; the
  administration pages are environment pages (`/default/production/users`) and their old addresses (`/admin`,
  `/system/users`…) redirect to them.
- An environment address without a prefix (`/`, a saved link `/customers?Blocked=Yes`, the old `/page/…`) redirects
  to the same one under the remembered environment: the one in the `dotfoundry-environment` cookie if it belongs to a customer, otherwise the default one
  (`UseDotFoundryLegacyAddresses`, after security so as not to hide the OpenIddict addresses). Opening a page with a
  prefix updates that cookie; if the environment changes, the company is forgotten.
- **The company is not in the route** (a deviation from the plan: it is a parameter): it stays in the
  `dotfoundry-company` cookie, and `?company=Main` on any environment address sets it and redirects to the same address without the parameter,
  so a link to a specific company can be shared.
- `App.razor` passes to `Routes.razor` the environment from the address (or the cookie's outside an environment) and the company from the
  cookie; `Routes` sets the session before rendering anything (without a cookie: the default environment and its first company). Switching
  environment from the user menu navigates to its address; switching company goes through
  `GET /session/select?environment=&company=&returnUrl=` (`SessionEndpoints`), which rewrites the cookies and reloads.
- In the header, the **company picker** (`MainLayout`, `data-session-switcher`) only has the environment's companies
  and "Manage companies" (**Companies** page). Environments are in the **user menu** (the avatar;
  2026-11-26): it shows roles, environment and company, and below, in the *Environments* section (`data-environment-switcher`),
  the environments the acting person belongs to (`IEnvironmentMembership`) with their type, the current one marked, and, for whoever
  can enter the Admin center, "Manage environments".
- The company picker follows the changes without a reload: `CompanyService` (create, delete, change the display name)
  and `CompanyCopier` (a copy that finishes) raise `EnvironmentRuntime.CompaniesChanged` after committing, and every open
  `MainLayout` of that environment (each tab or circuit served by the host) reloads its list. If the session's company
  was deleted, that tab moves to the environment's first company and stays on the same page (a record's card goes to its
list, because the row belonged to the deleted company). The notice is in-process: it
  does not cross to another host instance.
- Hangfire jobs receive the environment as a parameter (`ExtensionValidationJob.ValidateAsync(environment, …)`) and open their
  own scope with `EnvironmentRuntime.CreateScope`.

## Companies: `DataPerCompany`

- `dotfoundry.company` (`Company`, `DataPerCompany = false`) is the list of the environment's companies; `CompanyService` creates,
  lists and deletes them (with all their rows, never the last one) and resolves the one requested by the cookie.
- Every table is **per company** unless it declares `[Table("x", DataPerCompany = false)]`. A per-company
  table has the system column `company_name` (`TableEntity.CompanyName`, 30 characters) **in front of the primary
  key**, so the same business key can exist in two companies. Tables keyed by `SystemId` only have
  the column.
- `PlatformDbContext` sets a global EF Core filter (`CurrentCompany == null || e.CompanyName == CurrentCompany`): every
  query sees only the current company, including the subqueries of calculated fields, widgets and lookups.
  `CurrentCompany = null` (a job, `CompanyService.DeleteAsync`) sees all companies. `EntityHooksInterceptor` assigns
  the current company to new rows without a company.
- Relations: between two per-company tables the foreign key is `(company_name, field) → (company_name, key)`; towards
  `SystemId` the field is enough. A shared table (`DataPerCompany = false`) can only relate to the business
  key of a per-company table through `SystemId`; otherwise, `DF0030`. A virtual table has no foreign key and is outside the rule: its lookup searches in the session's company. `TableMetadata.BusinessKey` is the key without the company.
- System tables shared in the environment: `extension_package`, `company`, `profile`, `user_profile`,
  `role_center_layout`, `environment_user` (profiles, layouts and who has entered are per user and environment, not per
  company).

## Companies, environments and organizations as pages

Since 2026-10-15 they are normal pages (`src/DotFoundry.Runtime/Platform`), in Ctrl+K under "Administration", with their list,
their card and their actions. Organizations, environments and operations live in the [Admin center](admin-center.md)
(`/admin`, 2026-11-26); companies and the job queue, in each environment:

- **Companies** (`CompanyList`/`CompanyCard` over `dotfoundry.company`): "New" asks for the
  company in a dialog and *Create* makes it (`NewDialog`; the `CompanySource` source calls `CompanyService.CreateAsync`, which runs the per-company
  installations), "Delete"
  deletes it with all its rows and "Open" works in it (`?company=`).
- **Organizations** (`/admin/organizations`, `PlatformCustomerList`/`PlatformCustomerCard`, virtual table
  `platform_customer`; formerly "Platform customers"): code, name and email; the card shows its environments and its members.
  An organization is a control plane customer (`dotfoundry_control.customer`); the code `admin` is reserved.
- **Environments** (`/admin/environments`, `PlatformEnvironmentList`/`PlatformEnvironmentCard`, virtual table `platform_environment`): "New"
  asks for organization, type and first company in a dialog and *Create* makes the environment (`NewDialog`;
  a job in the `environments` queue); "Copy" opens the same dialog with the source, the organization and the *Sandbox* type filled in; "Delete" deletes it;
  "Open" goes to its address `/{customer}/{environment}/`. The *Time zone* field (`dotfoundry_control.environment.time_zone`,
  2026-11-13) is the environment's time zone for what runs without a browser (jobs, API, emails); it is the only thing that can be
  changed on an environment already created (`ControlPlaneService.SetTimeZoneAsync`). The list and the card reread themselves while an environment is being created,
  copied or deleted (`RefreshWhile`). *Production* and *Sandbox* views.
- **Operations** (`/admin/operations`, formerly "Platform background jobs"; `PlatformBackgroundJobList`/`PlatformBackgroundJobCard`, virtual table
  `platform_job_queue_entry`): the most recent platform jobs in each status, read-only, with the queue,
  the environment they affect (the target of a copy), *Failed* and *Running* views and "Open dashboard" (`/jobs`). They are
  all those that are not extension jobs: creating, copying and deleting environments (`environments` queue), validating extension
  packages (`validation`) and the daily file cleanup. It is opened from *Environments* and *Extensions*; an owner sees
  only those of the environments of their organizations.
- **Job Queue Entries** (`job-queue-entries`, formerly "Background jobs" at `background-jobs`, which redirects there; 2026-12-03):
  the environment's [job queue](job-queue.md), a real table with the entries of the extension jobs
  (`[Job]`), their company, scheduling, attempts and log. Platform jobs do not appear here
  (2026-10-17: "that has to be seen from the admin panel"), nor does the Hangfire dashboard, which shows all queues.

`HangfireJobs.Classify` decides who owns each job: those of `ExtensionJobRunner` belong to the environment they receive as
first argument; `EnvironmentJobs`, `ExtensionValidationJob` and the rest, to the platform. A job whose class can no longer
be loaded is treated as a platform job.

Access to organizations, environments and operations is decided by `IAdminCenterAccess` (2026-11-26): without security registered,
everything (`AllowAllAdminCenterAccess`); with `DotFoundry.Security`, the super administrator and the technicians see everything and an
owner only their organizations (`PlatformAdminCenterAccess`). Whoever cannot enter the center does not see its pages or
"Manage environments" in the user menu. The levels, members and roles per organization and per environment are in
[Admin center](admin-center.md).

## Copy company

**Copy** on the *Companies* list or card (2026-11-20) asks for the name and description
of the new company. `CompanyCopier.StartAsync` registers it with *Copying* status and enqueues `CompanyJobs.CopyAsync` in the
`environments` queue; while it lasts, the company does not appear in the picker and cannot be opened, and the list rereads itself
(`RefreshWhile`). When it finishes it is *Active* with "Copied from X: N rows and M files" or *Failed* with the error (it can be
deleted and retried). `Company.Status` and `StatusMessage` are columns of `dotfoundry.company`; `CompanyService.ListAsync`
only returns the active ones, and deleting only prevents removing the last active one.

The copy (`CompanyCopier.CopyAsync`) runs in **a single transaction**: one `insert … select` statement per per-company,
non-virtual table, in dependency order (`TablesToCopy`: referenced tables first, then their table extensions), excluding
those with `CopyWithCompany = false` (the Report Inbox, for example). Each row gets a new `SystemId`: a temporary
table keeps old → new and every `uuid` column that pointed to a copied row (relation to `SystemId`, table
extension, attachment, `[Media]` field) points to the copy. The files (`stored_file`) are copied in storage with their new
id. The new company inherits the extensions' installation state (`installed_extension`, `upgrade_tag`), so the
per-company installations are not run again, and at the end `CompanyCopied` is published (see
[Excel and copy company](sdk/excel-copy-company.md#copy-company)).

## Active sessions

*Active sessions* (Ctrl+K, Administration) lists what is open in the environment right now, whoever opened it:

| Kind | What it is | How to recognize it |
| --- | --- | --- |
| Browser | A browser tab; it lasts until the tab closes | The user and, in *Description*, the page it is on (without its filters) |
| API | A request being answered, from the API or the MCP server | The user or API client, the client id and the method and path |
| Job | A job running in the background | The user it runs as and the job; *Job queue entry* opens the entry it comes from |

*This Session* marks the tab you are using. The views *Browser tabs*, *API calls* and *Job runs* filter the list, and it
refreshes by itself while there are calls, runs or sessions being closed. Requests and runs that have finished are not
there: the job queue log keeps the runs. Jobs still waiting to start are managed in [Job queue](job-queue.md).

Two actions close sessions. They need Delete on *Active Session* (system permission set `SESSIONS`):

- **Close session** closes the selected ones.
- **Close all sessions of this user** closes everything that user or API client has open in this environment, except the
  session you are using. Other environments are not touched.

What happens to a closed session:

- What it is running is cancelled, including a query in progress or one waiting on a lock, and its transaction is
  rolled back. Nothing more can be saved (`DF0660`). What it had already committed stays.
- A **browser tab** changes to a notice that says so, with a button to start again.
- An **API call** gets a 403 with the code `SessionClosed` ([Errors](api.md#10-errors)).
- A **job run** counts as failed and its entry stays in *Error*, without retries, until someone sets it to ready again.
- Its user is neither signed out nor blocked. To keep them out, block the user or delete the API client.
- The session you are using cannot be closed (`DF0661`). The server log records who closed what.

Code that computes for a long time without using the database or its cancellation token cannot be interrupted: the
session stays in *Closing* until that code ends, and what it tries to save is rejected.

`SessionRegistry` holds the sessions in the memory of the process that serves the environment
([Single-instance limits](security.md#single-instance-limits)), and `SessionControl` closes them: it cancels
`ExecutionOrigin.Closed`, the token linked to the request, the page action and the job run, and
`ClosedSessionInterceptor` cancels the command in progress and rejects later ones.

## Blocked organizations

The customer carries its organization id at the identity provider (`customer.external_organization_id`, used by `Oidc`
mode with the organizations claim, see [security](security.md)) and whether it is blocked (`customer.blocked`): nobody
but platform staff can work in the environments of a blocked organization. Both are changed only by platform staff in
the [Admin center](admin-center.md).

## Tests

- xunit: `CompanyScopingTests` (column, filter, company assignment) and `EnvironmentsTests` (startup with the default
  environment, creating, copying and deleting environments with their files, companies with their rows, the company change notice). `PostgresFixture` drops at the end all the
  databases with its prefix; `PlatformServices` builds the service container like the host.
- xunit: `ActiveSessionTests` (closing job runs, API calls and a user's sessions, and who can).
- xunit: `BackgroundJobsTests` (who owns each job) and `JobQueueTests` (the environment's job queue).
- Playwright: `tests/e2e/company-picker.mjs` (the picker of two tabs follows a company created, renamed and deleted, and a tab whose company is deleted stays on
  its page),
  `tests/e2e/active-sessions.mjs` (closing browser tabs),
  `tests/e2e/environments.mjs` and, afterwards, `tests/e2e/jobs.mjs` (see its README). The other walkthroughs work in the `Main` company of the
  `production` environment: seed data goes in the `dotfoundry_env_default_production` database with `company_name = 'Main'`.
