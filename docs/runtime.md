# Runtime

**English** · [Español](es/runtime.md)

What happens inside the server: from the extension assemblies to the metadata model, and from a user action to
a transaction in PostgreSQL. The guide for those who *write* extensions is [SDK overview](sdk-overview.md); this page
explains how it works on the inside.

## Metadata

`DotFoundry.Metadata/MetadataCompiler.Compile(assemblies)` walks the extension assemblies and produces an immutable
`MetadataModel`. It runs when each environment starts, when an extension is installed or uninstalled and when a
package is validated (to reject it before loading it).

Compilation order (it matters, because an extension can point to objects of another one):

1. The extensions, in dependency order (`[assembly: Extension(..., Dependencies = ...)]`, each one `id` or
   `id>=X.Y`, see [Dependencies and versions](sdk/create-extension.md#dependencies-and-versions)) and by name among the
   independent ones. A malformed dependency is `DF0290`, a missing one or one older than the minimum is `DF0291` and a
   cycle is `DF0292`. An extension's schema is its `Schema` or, if it does not give one, its id in snake_case (`acme.customers` →
   `acme_customers`).
2. The tables and their fields (`TableMetadata`, `FieldMetadata`), with their physical names validated (`Identifiers`).
3. The table extensions, once all the tables exist.
4. The relations (`[TableRelation]` and `ITableRelations<T>`, with the branches added by table extensions) and the FlowFields of `IComputedFields<T>`, in a second pass.
5. The pages (`PageMetadata`), widgets and Role Centers.
6. The actions (`[PageAction]`) and page extensions (`[ExtendsPage]`, `PageExtension<T>`), at the end.
7. Event subscribers, lifecycle steps, jobs, permission sets and services (`IExtensionStartup`).

If something is not valid, the compiler collects all the errors and throws `MetadataException` with the list; each error carries a
code from the [`DF` catalog](errors.md).

`MetadataModel` exposes `Extensions`, `Tables`, `Pages`, `Widgets`, `RoleCenters`, `Subscribers`, `Lifecycles`, `Jobs`,
`PermissionSets`, `Startups`, `RemovedTables` (those marked `[Obsoleted(Removed)]`) and `Fingerprint`, the fingerprint that
identifies the combination of loaded assemblies (including the assembly instance, so that EF Core does not reuse a
model with types from an already unloaded context).

Important points of `TableMetadata` and `FieldMetadata`:

- `FieldMetadata.Key` is the field name in filters and sorting: the property name, or `Class.Property` in a table
  extension field. The UI and queries always use `Key`, `GetValue`/`SetValue` (which jump to the companion table)
  and never `Property.Name`/`Property.GetValue` directly.
- `TableMetadata.BusinessKey` is the key without the company; `KeyToFill` and `IsKeyComplete` exclude the auto-increment field and
  `SystemId`.
- `FieldMetadata.Relation`, `Flow` (`IsCalculated`), `AutoIncrement`, `Control` and their options come resolved.
- `ExtensionMetadata.Dependencies` are `ExtensionDependency` values (id and optional minimum version) and `PageMetadata.ExtendedBy`
  the types that extend the page (`[ExtendsPage]`), in dependency order.

`IMetadataModelProvider` (in `DotFoundry.Data`) gives the current model of an environment; `Replace` swaps it atomically.
The `DbContext` instances already created keep theirs.

## Unit of work

`DotFoundry.Runtime/UnitOfWorkScope` is the transaction of a user action:

- `BeginAsync(factory)` creates a new `PlatformDbContext` from the factory and opens a transaction. There is never a
  `DbContext` per circuit.
- Inside it, `SaveChanges` is called as many times as needed; `CommitAsync` commits what was done and opens another transaction.
- `CompleteAsync` does the final `SaveChanges` and commits. If the scope is closed without completing (an exception), it is
  rolled back and the exception continues up to the UI, which shows it.
- `RunAsync(factory, action)` wraps the three steps.
- The scope is the `ITransactionOwner` of its context (`PlatformDbContext.TransactionOwner`): through it, extension code
  commits midway (`IDataContext.CommitAsync`, 2026-12-03), which also clears the `LockTable` tables and sets
  `PlatformDbContext.Committed`. `TableService.InTransactionAsync` sets `CommitDenied` on the shared transaction, and
  `SavingDepth`/`ValidatingDepth` deny it inside a save or a validation.
- Every transaction starts with `SET LOCAL lock_timeout` (`LockingInterceptor`, `PlatformOptions.LockTimeout`,
  `DotFoundry:Data:LockTimeout`, 10 s). `UserErrors` and `TableService` translate `55P03` and `40P01` into the message about a record
  locked by another session.
- Transient failures: a lock timeout (`55P03`), a deadlock (`40P01`), a serialization failure (`40001`) or a statement
  timeout (`57014`) become `TransientDataException` (`DF0530`), a `PlatformException` that the UI shows like any other.
  `TransientErrors.IsTransient` recognizes them, also wrapped. The API answers them with 503 and `Retry-After`, and the
  job queue runs the job again ([job queue](job-queue.md#attempts-timeout-and-categories)); both only repeat work that
  committed nothing.
- Protected work (`IDataContext.TryRunAsync`, `DotFoundry.Data/ProtectedWork`): saves what is pending, takes a
  PostgreSQL savepoint (`df_protected_{depth}`) and a snapshot of the change tracker (current and original values, state
  and modified properties of every entry, `IsPersisted` of the companion rows, the `ChangeLogBuffer` counts, the
  after-commit callbacks, `WroteInTransaction`, the `LockTable` tables and `Approved`). If the block fails it rolls back
  to the savepoint and restores the snapshot. `PlatformDbContext.ProtectedDepth` makes `CommitAsync` refuse inside
  (`DF0601`). A context without a transaction gets its own, committed at the end. `IProtectedErrors` (`ProtectedErrors`
  in the runtime, set by `EnvironmentRuntime.CreateContext`) says what is transient and translates unexpected exceptions
  as `UserErrors` does. Usage guide: [Errors and protected work](sdk/protected-work-errors.md).

It is used by `TableService` (every write), `PageActionRunner`, extension jobs, the lifecycle, `DiagramService`,
`RoleCenterService`, `CompanyService` and environment provisioning.

## TableService and queries

`DotFoundry.Runtime/TableService` is the generic data API used by the list, the card, the FactBoxes and the OData API
pages. All its operations first check the table permission with `IPermissions` (`PermissionDeniedException`).

| Method | What it does |
| --- | --- |
| `ListAsync(table, query, count)` | A range of rows with filters, search, sorting and calculated fields, and optionally the total. Without change tracking. |
| `CountAsync(table, filters)` | How many rows match the filters ("select all that match"). |
| `FindAsync(table, systemId)` | A row with its `xmin` version (`TableRecord`). |
| `FindRelatedAsync(field, value)` | The row a relation points to (to show its `DisplayField`). |
| `SaveAsync(table, entity, version)` | Inserts or updates in its `UnitOfWorkScope`, checking the version. Translates the foreign key violation (23503) into `FieldValidationException` (on delete, also 23001, with which PostgreSQL 18 reports a `Restrict` relation, into `PlatformException`) and the text that is too long (22001) to the field that exceeds its `[MaxLength]` (`TableService.TooLong`). In a virtual table it first applies the [field properties](data.md#field-properties). |
| `SaveAsync(page, entity, version)` | The same, first checking against the saved row the `Editable` rules of the page and its fields (`CheckEditable`); used by the card and "Edit list". |
| `DeleteAsync(table, filters)` / `DeleteAsync(table, systemIds)` | Deletes by filters or by ids going through `OnDelete`; the foreign key violation arrives as `PlatformException`. |
| `DeleteAsync(table, systemId, version)` / `DeleteAsync(table, rows)` | Deletes the row as it was read (its `xmin`; the card and the API) or the rows as the list read them (their `SystemModifiedAt`). If any changed since, nothing is deleted: `ConcurrentChangeException` (`DF0382`, `TableService.ChangedSinceRead`). |

Computed fields (2026-12-03): after reading, `ListAsync` and `FindAsync` (also in virtual tables) pass the rows through
`Extensibility/ComputedFieldsRunner`, which computes the in-memory computed fields (`Value`, `ValueAsync`, `Batch`) in the table's
order, as extension code in the `InTransactionAsync` transaction or in a unit of work that is not committed
(only `Value`: without opening anything). A field that fails keeps its default value and its message goes to `TablePage.Warnings` /
`TableRecord.Warnings` (the list shows it as a warning, the card as an error). `CanCalculate` looks at all the tables the
field needs to read (`FieldMetadata.CalculationSources`: the source of a FlowField and those of the fields a `Sql` computed field uses).
`CardSession` recomputes the `Value` fields every time a field is accepted (`ComputedFieldsRunner.ApplyValues`).

Table sources (2026-10-15): if the table is virtual or has a registered `TableSource<T>`
([Virtual and metadata tables](sdk/virtual-tables.md#virtual-tables-and-sources)), `TableService` goes through `TableSources` (scoped, one source
at a time per scope with a semaphore, because the platform sources share the circuit's `DbContext` for
Identity and OpenIddict). In a virtual table `ListAsync`/`CountAsync`/`FindAsync` read from the source and filter, sort and
paginate in memory with the same filters (`TableQuery.Condition`), with a deterministic `SystemId`
(`TableSources.VirtualId`) and the fixed version `VirtualVersion`; `SaveAsync` and `DeleteAsync` call the source (in a
normal table, only the writes it overrides). `Can(table, permission)` combines the table permission with the source's `CanAccess`
and `Operations`: it is what decides whether the UI renders "New", "Delete", "Edit list" or the editable card;
`CanOpen(page)` adds executing the page and is what Ctrl+K, the home page links and `PageHost` filter by.

Underneath, in `DotFoundry.Data/Querying`:

- `ListQuery` and `ListFilter`: the request (filters with `ListOperator`, the same names as the Blueprint Data Grid;
  sorting; `Skip`/`Take`; `Search`/`SearchIn` for the lookup's OR search).
- `TableQuery`: builds at runtime the `Where`, `OrderBy`, `Skip` and `Take` as expression trees over
  the table's CLR type. Text with `ILIKE`, dates in UTC. `ValueOf` also resolves extension and calculated fields.
  `ListOperator.Matches` carries a whole filter; `Condition` translates the `FilterExpression` tree (OR, AND, ranges,
  wildcards with `Wildcards`, relative dates resolved with the `FlowScope` clock) and also works in memory. The
  filters on `[FlowFilterField]` fields do not filter rows: `FlowScope.From` collects them and they reach the calculated fields.
  A calculated field of a table extension is built over the extended row (`ValueOf` does not go through the companion) and its
  `FlowFilter` values read the field of that row or, through `SystemId`, the companion's.
- `FlowFields`: each calculated field is a correlated subquery (`Sum`, `Count`, `Exist`, `Lookup`, `Min`, `Max`, `Average`, with their
  `FlowFilter` values) or the expression of a `Sql` computed field; `LoadAsync` projects it together with the row in the same query. Without read permission on the source table
  the field stays uncalculated (`CanCalculate`).
- `TableAggregates`: sums and groupings in SQL for the Role Center widgets.

## Validation and hooks

- `EventDispatcher.ValidateAsync(entity, field, value, page)` is what the UI calls (the page is null from the API, planning
  and Excel): it assigns the value, runs the `OnBeforeValidate` subscribers, the [validation rules](sdk/validations.md) of
  the field and of those that depend on it (table, table extensions and page, all failures together), the `OnChange`
  reactions, the `OnAfterValidate` subscribers and the page's reactions, and restores the row's previous values if anything
  throws. Before everything it applies the table's [field properties](data.md#field-properties)
  (`FieldRules.Apply`: length, `NotBlank`, minimum and maximum, decimal rounding). If a rule or reaction reads data
  (`FieldValidation.NeedsData`), there are subscribers, page rules or warnings, everything runs in a short
  `UnitOfWorkScope` with its `IDataContext`; if not, no connection is opened. `EntityTools.Validate` is the version without
  data (tests). The rules are compiled into `TableMetadata.Validations` and `PageMetadata.Validations` (`FieldValidation`)
  and run by `FieldValidationRunner`; on save, `EntityHooksInterceptor` runs them again (every rule for a new row, the
  changed fields' rules for a modified one) and reports them together with the field properties as a
  `CollectedErrorsException`.
- Rename (2026-12-03): `TableService.RenameAsync(table, systemId, version, key)` reads the row in its unit of work and
  calls `IDataContext.RenameAsync`, which runs `EntityHooksInterceptor.RenameAsync`: it saves what is pending, detaches the row from
  tracking, sets the new key, publishes `OnBeforeRename`, calls `OnRenameAsync` (with the before snapshot in
  `PlatformDbContext.Originals` for `OriginalAsync`), runs the `UPDATE … WHERE system_id AND xmin RETURNING xmin`, updates
  the relations without a foreign key and with a unique target that point to the row (`ExecuteUpdate` in its company), tracks it again with the new
  version, publishes `OnAfterRename` and records the change log. Foreign keys change through `ON UPDATE CASCADE`.
- `EntityHooksInterceptor` (an EF Core `SaveChangesInterceptor`) runs on every `SaveChanges`: it calls `OnInsertAsync`,
  `OnModifyAsync` or `OnDeleteAsync` with the context's `IDataContext` (`PlatformDbContext.Data`), fills in `SystemCreatedAt/By`, `SystemModifiedAt/By` and `SystemId`, assigns the current company to
  new rows, saves the table extension rows that accompany the row and publishes the table events before and
  after writing, inside the same transaction. While hooks and subscribers run,
  `PlatformDbContext.SavingDepth` goes up, so that their queries do not save again. At the end it applies the
  [field properties](data.md#field-properties) (new rows on all their fields, modified rows on the ones that change).
  A synchronous `SaveChanges` (for example from a synchronous LINQ query in extension code) waits for these asynchronous
  hooks and subscribers through `SyncOverAsync`, which starts them without the caller's `SynchronizationContext`: on a
  Blazor circuit their continuations would otherwise queue behind the blocked thread and the action would hang. The
  commit's change log flush, synchronous `Validate`, number assignment and the settings read synchronously the first time (file
  storage, private network) wait the same way.
- `DotFoundry.Data/DataContext` is the `IDataContext` of a context: its queries go through `PendingChangesQueryProvider` (an
  EF Core `EntityQueryProvider`) which, before executing, saves what is pending if there are changes and a save is not already in progress
  (synchronous or asynchronous, also with `AsNoTracking`); `GetAsync`/`FindAsync` read by the business key with
  `TableQuery.Where`, looking first in the `ChangeTracker`. It only affects extension code: `TableService` and the
  generic queries use the context directly.

## Number series

`DotFoundry.Runtime/NumberSeries` (2026-10-15): the system tables `no_series`, `no_series_line` and
`no_series_relationship` with their pages (`/no-series`, a card with ranges and relationships), `NumberText` (increments the numeric
part of the text) and `NumberSeriesService` (`INumberSeries` over a unit of work): it picks the open range for the
date, locks its row with `SELECT … FOR UPDATE` and leaves the last number used as a pending change of the transaction
(no gaps; a second transaction waits); a range with "Allow Gaps" is numbered on its own connection that commits
immediately. `NumberSeriesKeys` is the `IKeyNumbering` that the factory sets on each `PlatformDbContext`
(`EnvironmentRuntime.CreateContext`): it numbers empty `[NumberSeries]` fields when adding with `IDataContext.Add` and, from
the interceptor, when inserting through `TableService`, before `OnInsertAsync`; a number typed by hand requires "Manual Nos.".
Extension code receives `INumberSeries` through injection (`ExtensionServiceProvider`).

## Files

`DotFoundry.Runtime/Storage` (2026-10-15, item 9 of the SaaS plan):

- `IBlobStore`: the byte store, unaware of tables (keys with `/`). `DatabaseBlobStore` (the default: each environment's
  objects in its own database, tables `dotfoundry.storage_object` and `dotfoundry.storage_chunk` in 1 MB pieces, read
  through a seekable stream so downloads keep byte ranges; created on first use with the environment's role;
  `StoredWithEnvironmentDatabase`, so copying, trashing and purging an environment skip the prefix steps; at startup it
  moves into the databases what a previous `Local` store left in `LocalPath`), `LocalDiskBlobStore` (a
  folder; writes separately and moves, rejects keys with `..`) and `S3BlobStore` (AWSSDK.S3 4, `ForcePathStyle`, checksums
  only when needed so that compatible stores do not fail, prefix copy with `CopyObject` and deletion in
  batches of 1000, signed links with the original name), plus `HandlerBlobStore`, which runs an extension's
  `FileStoreHandler` inside an `ExtensionExecution` for each operation. `FileStorageSettingsService` keeps the built-in
  stores' settings (control plane, *File storage* page), `FileStores` resolves the store of each environment and of each
  file (`stored_file.storage`; empty means the store of older files) and `FileMigrationRunner` moves files between stores;
  see [File storage](file-storage.md).
- `FileStorage` (scoped, the SDK's `IFileStorage`): uploads the content to a temporary file computing size and SHA-256 (limit
  `MaxFileSize`, 2 GB by default; the browser streams the file, nothing holds it whole in memory), puts it in `env/<environment database>/files/<id>` of the environment's current store and saves the `stored_file` row of the session's
  company with that store; inside extension code (`ExtensionExecution.Current`) the row goes in its transaction. Permissions on the
  file's table: `Read` to list and download, `Modify` (or `Insert` for a field) to upload and delete; a file of
  an already uninstalled table can only be touched by a SUPER user. `DownloadAsync` returns a signed link (S3 with
  `PresignedDownloads`) or the content.
- `StoredFileAttachments` (`IRecordAttachments`): the interceptor passes it the deleted rows of each save and it marks their
  attachments for deletion (without company filter) in the same transaction.
- `StorageCleanup`: daily recurring job `dotfoundry:storage-cleanup` (queue `default`, 03:00 UTC, registered at startup) that
  walks the environments and deletes, with `OrphanGraceHours` of margin, the attachments whose record no longer exists, the
  `[Media]` files not referenced by any row (also in companion tables) and the objects without a row, in every store the
  environment's files use (an object counts as alive only in the store its row names).
- `EnvironmentProvisioner` copies the environment prefix in each store its files use when copying it (before leaving it
  `Active`; the message says how many files), together with its store choice and settings, and empties it when deleting
  it. Trash and purge leave the objects of an extension store in place, with a warning in the log.

## Change log

`DotFoundry.Data` + `DotFoundry.Runtime/ChangeLog` (2026-11-20, item 3.6 of the review; guide in
[Change log](sdk/change-log.md)):

- **Capture** (`DotFoundry.Data/ChangeLogCapture`): at the end of `SavingChanges`, after hooks and field rules,
  `EntityHooksInterceptor` compares the original and current values of each row with `TableMetadata.IsChangeLogged` and leaves
  the entries in `PlatformDbContext.ChangeLogBuffer.Staged` (without querying anything). In `SavedChanges` they move to `Pending` with
  the key already known (PostgreSQL sets the key of a new row) and, if there is no open transaction, they are delivered; if there is one,
  `ChangeLogTransactionInterceptor` (a `DbTransactionInterceptor` that `EnvironmentRuntime.CreateContext`
  adds to every context) delivers them on commit and discards them on rollback. A save that fails discards its own entries.
- **Queue** (`ChangeLogQueue`, singleton, `IChangeLogSink` in `PlatformDbContext.ChangeLog`): a bounded `Channel`
  (`ChangeLogOptions.Capacity`, 10,000 saves). With the queue full, the save waits up to one second and then the batch
  goes to the application log as an error. `FlushAsync` groups by database and writes with `COPY … FROM STDIN (FORMAT
  BINARY)` into `"dotfoundry"."change_log_entry"`, on its own connection and transaction; if the database or the table no longer exist
  (`3D000`, `42P01`) it discards with a warning, and any other error is retried up to `MaxAttempts` (5) before going to the log.
  Values longer than 8,000 characters are truncated.
- **Writer** (`ChangeLogWriter`, the host's `BackgroundService`): waits until there is something, gathers for one second and flushes the
  queue; on stop, it flushes whatever is left. Without it (test kit), whoever calls `IChangeLog.FlushAsync` writes.
- **Reading** (`ChangeLogService`, scoped, `IChangeLog`): `HistoryAsync` by table and `SystemId`, with the field caption if it
  still exists. The `DotFoundry.UI/Pages/ChangeLogBox` FactBox flushes the queue before reading and uses `TableService` (permissions).
- **Retention** (`ChangeLogRetention`): daily recurring job `dotfoundry:change-log-retention` (queue `default`, 02:00 UTC) that
  deletes in batches of 10,000, with direct SQL, everything older than `change_log_setup.retention_days` in each environment.
- `AddDotFoundryChangeLog(runWriter)` registers everything; it is called by `AddDotFoundryPlatform` (with writer) and `AddDotFoundryTestPlatform`
  (without it).

## Extensible enums

`MetadataCompiler.CompileEnums` (`MetadataCompiler.Enums.cs`) gathers each `ExtensibleEnum<T>` of the model's extensions
(and those of fields that come from a shared library) with the values of the installed `[ExtendsEnum]` classes, checks
`DF0170`–`DF0174` and leaves the result in `MetadataModel.Enums`/`Enum(type)` and in `FieldMetadata.Enum` (also the C# `enum`
types of fields and page variables). Pages that name values (the columns of a kanban) are
checked against it (`DF0175`). The SDK services are provided by `DotFoundry.Runtime/Extensibility/EnumServices`: `EnumValues`
(`IEnumValues`, singleton of the extensions' container) and `EnumImplementations` (`IEnumImplementations`, scoped),
which creates the implementation with `ExtensionExecution.CreateInstance` when there is an execution in progress. See
[Extensible enums](sdk/enums.md) and [data.md](data.md#enums).

## OData API

`DotFoundry.Runtime/Api` publishes the API pages ([guide](sdk/api-pages.md)) at
`/{tenant}/{environment}/api/{publisher}/{group}/{version}/{**path}` (`ApiEndpoints.MapDotFoundryApi`, which the host protects with
`SecurityDefaults.ApiPolicy`):

- `ApiModel`: the EDM model of a route (Microsoft.OData.Edm), with `company`/`companies`, one type and one entity set per
  page, enums, navigations to the parts and bound actions; it is cached per `MetadataModel` and rebuilt when
  an extension is installed. `Csdl()` is the `$metadata`.
- `ApiQuery`: parses `$filter`, `$orderby`, `$select`, `$expand`, `$top`, `$skip` and `$count` with
  `ODataQueryOptionParser` and translates them into a `ListQuery`; the filter is a `ListQuery.Condition` (an expression over the
  entity, with the fields read through `TableQuery.ValueOf` and the comparisons of `TableQuery.Condition`), so
  calculated and extension fields filter the same way as in the list.
- `ApiService`: resolves the environment (`tenant` = customer code) and the company by its `SystemId`, sets the session and
  serves the request with `TableService` (read, save with the `xmin` version as etag, delete),
  `EventDispatcher.ValidateAsync` per property and `PageActionRunner` for `[ServiceEnabled]` actions. It writes the
  OData JSON with `Utf8JsonWriter` (`ApiJson` converts the values) and translates exceptions into OData errors:
  400 (`ApiRequestException`, `FieldValidationException` with `target`, `PlatformException`), 403 (permissions), 404, 405,
  412 (etag), 428 (no `If-Match`), 503 with `Retry-After` (`TransientDataException` or any transient database failure).
  A `PATCH` validates its properties inside the save's `InTransactionAsync`; an action receives a callback that fills its
  options inside the action's own transaction (`TableService.Enlist` makes that transaction the current one while it runs).
- `ApiIdempotency` (2026-12-19): a `POST` with `Idempotency-Key` (not the operations of a `$batch`, marked with
  `ApiIdempotency.NestedItem`) claims the key in `api_idempotency_key` in its own transaction, buffers the response and
  keeps it when the status is below 400; otherwise it releases the key. See
  [API pages](sdk/api-pages.md#busy-database-and-repeated-requests).
- `ApiBatch` (2026-11-13): the JSON `$batch`. It validates the batch (ids, contiguous groups, backward `dependsOn`, 100 at
  most) and passes each operation through `ApiService.HandleAsync` with its own `HttpContext` (same services, user and
  cancellation; response in memory), replacing `$<id>` with the `Location` of the previous operation. An atomic group
  runs inside `TableService.InTransactionAsync`: save, delete (`TableService.DeleteAsync` by filters) and the
  actions (`PageActionRunner.RunAsync`) join the shared transaction (`TableService.CurrentTransaction`) instead
  of opening their own, and `ApiService` sets the company of each operation on it.
- `Webhooks/` (2026-11-13): the subscriptions. `SubscriptionService` (scoped) serves `/{tenant}/{environment}/api/v1.0/
  subscriptions` (a separate route in `ApiEndpoints`), checks the address with `WebhookAddresses.Problem`, performs the
  *handshake* and saves into `api_subscription` without going through the page (`ApiSubscription.OnInsert` rejects inserts that do not
  come from there). `ApiChangeRecorder` (singleton) records in `api_change`, from `EventDispatcher.AfterSaveAsync` and in the
  same transaction, every saved row of a table with active subscriptions (the subscribed tables of each database, in
  memory for 15 s; `Invalidate` when one is created or deleted). `WebhookDispatcher` is a `BackgroundService` (only with
  `RunJobServer`) that every `Interval` walks the environments with a PostgreSQL advisory lock per database
  (`pg_try_advisory_lock`), merges the changes of each row, sends in parallel with the `dotfoundry-webhooks` `HttpClient`
  (no redirects; its `ConnectCallback` resolves the name and rejects private addresses, also if they change
  after the subscription is created), advances `last_entry_no` or schedules the retry, deactivates after `DisableAfter` and deletes the changes already
  notified and the expired subscriptions. `RunOnceAsync` is a single pass, the one the tests call. Options in
  `WebhookOptions` (section `DotFoundry:Api:Webhooks`, [deployment](deployment.md#environment-variables)).

## Page actions

`DotFoundry.Runtime/Actions/PageActionRunner` runs a `[PageAction]` method: it checks the permission with
`IPageActionAuthorizer` (`AllowAllActions` without security; `PermissionActionAuthorizer` with it), opens a
`UnitOfWorkScope`, loads the tracked row or selection (`ActionTarget`: by ids or by the list's filters,
also "all that match"), instantiates the class that declares the action, resolves its parameters (`ActionContext<T>`,
the entity, `IQueryable<T>`, `IDataContext`, `ICurrentUser`, extension services, `CancellationToken`) and commits.
It returns an `ActionOutcome` with the notifications, the pages the UI must open (also a new card with
values, `OpenNew`), the text dialogs (`Show`) and the address to navigate to (`Hyperlink`). An `ActionFile`
parameter is requested by the UI before running and reaches `RunAsync(…, file)`. Usage guide:
[Actions](sdk/actions.md). `Availability(action, row)` evaluates
`Enabled`/`Visible` (`PageActionMetadata.EnabledWhen`/`VisibleWhen`) for the UI, and `RunAsync` refuses to run an action
that is not available for the row.

Order of an action (2026-12-03): permission, availability, `ActionEvent.OnBefore` subscribers (the first one that sets
`PageActionEvent.Handled` stops it and the method does not run), the method, `ActionEvent.OnAfter` subscribers and the commit. If
it fails after a `CommitAsync`, it throws `PartlyCommittedException` and `PageActions` reloads the page in addition to showing the
error.

`NoCommit` sets `CommitDenied` for the whole run (`DF0602`). When the action collects errors
(`PageActionMetadata.Collects`: `CollectErrors = On`, or `Default` on a worksheet), that whole sequence runs inside
`ErrorCollector.CollectAsync` and, if nothing was reported, the pending changes are saved still inside it, so the field
rules (`EntityHooksInterceptor.ApplyFieldRules`) report every value they reject; the action then fails with
`CollectedErrorsException`, which `Shared/ErrorsSheet` shows. `ErrorFixRunner` (scoped) runs an `IErrorFix` in its own
`UnitOfWorkScope` and `ExtensionExecution`, after checking that its extension is still installed (`DF0561`).

`DotFoundry.Runtime/Pages/PageRecordsRunner` computes the page variables: it instantiates the page in an
`ExtensionExecution` inside a `UnitOfWorkScope` that is never committed, calls `IAfterGetRecords<T>` with the range and
`IAfterGetRecord<T>` with each row (restoring the initial values first) and stores the value of each `[PageVariable]`
with the row (`TableEntity.SetPageVariable`); beforehand it sets the page state (`[PageState]`) on the instance and leaves
that state next to each row for the per-method conditions. In the model, each variable is a `FieldMetadata` with `IsVariable`
(`PageMetadata.Variables`, `PageMetadata.Field(property)` resolves a field or a variable) whose `GetValue` reads that value.

### Page triggers and questions to the user

`DotFoundry.Runtime/Pages/PageTriggerRunner` (scoped) runs `IOnOpenPage`, `IOnNewRecord<T>` (rolls back),
`IOnQueryClosePage<T>` and the `AssistEdit` methods, each one with a new instance of the page in its own `UnitOfWorkScope` and its own
`ExtensionExecution`. `PageStateStore` (per circuit) stores the `[PageState]`; `PageActionRunner` restores it and stores it
around each action. Questions (`IUserDialogs`) come from `ExtensionExecution.GetService`: `RuntimeUserDialogs`
over the scope's `DialogPresenter`, with `PlatformDbContext.WroteInTransaction` (from `WriteTrackingInterceptor`) so as
not to ask after writing. Details in [dialogs-triggers.md](dialogs-triggers.md).

Page notices (`IUserDialogs.Notify`/`Recall`) are events of the same `DialogPresenter` (`Notified`, `Recalled`), independent
of the dialog surface: the UI's `NotificationBar` and the test kit listen to them, and in a scope without a listener (the
API, a job) they go nowhere. A notice button that runs code goes through `NotificationActionRunner`, which works like
`ErrorFixRunner`: a new `UnitOfWorkScope` and `ExtensionExecution`, the handler created through dependency injection.
`INotifications` (`NotificationService`) adds a `user_notification` row to the caller's context and, through
`PlatformDbContext.OnCommitted`, tells `NotificationSignals` (a singleton keyed by environment and user) once the transaction
commits; the bell of each open tab listens there. See [Notifications](sdk/notifications.md).

## Extensibility between extensions

In `DotFoundry.Runtime/Extensibility`:

- **`EventDispatcher`**: implements `IEntityEventDispatcher` (table events from the interceptor) and `IEventPublisher`
  (`IIntegrationEvent` integration events). Subscribers (`[EventSubscriber]`) run in the extensions' dependency
  order and inside the transaction of whoever raises the event. With a `HandledEvent`,
  `PublishAsync` stops at the first one that marks it. `ValidateAsync` runs `OnBeforeValidate`, the validation rules and reactions and
  `OnAfterValidate` (`RunValidationAsync`, which restores the row if anything throws); `CodeFieldValidation` is the same path
  for `IDataContext.ValidateAsync`, in the caller's transaction. Before assigning, a field whose relation the framework checks
  (conditional, with `Where` or to a non-unique field) is checked with `RelationChecks.ProblemAsync` (2026-12-03). `RenameAsync` publishes `OnBeforeRename` and
  `OnAfterRename` for `EntityHooksInterceptor.RenameAsync`. An `Isolated` subscriber runs inside `TryRunAsync`
  (`InvokeAsync`) and its failure is logged with `DF0603`; the isolated subscribers of `OnAfterInsert/Modify/Delete` are
  left out of the normal round and `EntityHooksInterceptor` runs them after the cascade, as one more round
  (`AfterSaveIsolatedAsync`).
- **`ExtensionExecution`** (AsyncLocal): all extension code runs inside one, which resolves services from the model's
  `ExtensionServiceProvider` (what is registered in `IExtensionStartup.ConfigureServices`) and forwards the platform's
  ones.
- **`ExtensionLifecycleRunner.ReconcileAsync`**: runs the `ExtensionLifecycle` steps (install/upgrade per environment and
  per company) according to `dotfoundry.installed_extension` and the tags in `dotfoundry.upgrade_tag`. It is called when the
  environment starts, on install or uninstall and when a company is created.
- **Jobs** (2026-12-03): the environment's [job queue](job-queue.md) (`Runtime/JobQueue`, table
  `job_queue_entry`) says what runs and when. `JobQueueDispatcher` (`BackgroundService`, only with `RunJobServer`; it
  wakes up when a ready entry is committed) recovers crashed entries and takes the due ones with `FOR UPDATE SKIP
  LOCKED`, one per category; it enqueues them in Hangfire's `extensions` queue as `ExtensionJobRunner.RunEntryAsync`, which
  runs the job, writes `job_queue_log_entry`, reschedules, deletes or retries and publishes the queue events.
  `JobQueueSeeder` creates the entries of the `[Job(Cron)]` jobs from `ReconcileAsync`; `IJobScheduler` (one-time
  entries) and `IJobQueue` create them from code; `NextRunCalculator` computes the next run (Cronos).
- **Background services**: the ones that work through pending rows (`JobQueueDispatcher`, `EmailDispatcher`,
  `FileMigrationRunner`) derive from `Runtime/Hosting/WakeableService`: a pass every interval, or right away with `Wake()`.
  A pass that fails, also with a canceled operation that is not the shutdown, is logged and the next one runs: an exception
  that leaves a `BackgroundService` stops the whole host.
- **Permission sets in code**: `IPermissionSetSync` (the real one in `DotFoundry.Security/Services/PermissionSetSync`)
  copies them to `dotfoundry_security.permission_set` as system ones.

## Installable extensions

In `DotFoundry.Runtime/Extensions`, a catalog per environment:

1. **Upload**: `ExtensionPackageService` saves the `.nupkg` in `dotfoundry.extension_package` (status `Uploaded`). The
   package comes from the "Upload" action or downloaded from a NuGet gallery by `ExtensionGalleryService.InstallAsync`
   (`Extensions/Gallery`, see [galleries.md](galleries.md)), which saves it with its origin (`source`) and `auto_install`: with
   that flag, the validation job installs it as soon as it considers it valid.
   `ExtensionPackageReader` opens it: the package id is the extension id and the assembly is in `lib/net10.0`.
2. **Validate**: `ExtensionValidationJob` (queue `validation`) calls `ExtensionValidator.ValidateAsync` with what is installed
   (`ExtensionValidationOptions`: the host's extensions, the content of the installed packages and the environment's
   schema plan). It compiles the package in a separate `ExtensionLoadContext`; if it is a new version of an extension that
   installed packages depend on, it reloads them in their own contexts against it, to check that they still
   compile. It checks the versions (`CheckVersions`, see [Dependencies and versions](sdk/create-extension.md#dependencies-and-versions)),
   compiles the metadata (an error that comes from an installed dependent names it), compares it with the installed
   version (`ModelCompatibility`, as warnings; see [Breaking changes between versions](sdk/breaking-changes.md#when-an-installed-version-is-updated))
   and asks `EnvironmentRuntime.PlanSchemaAsync` for the schema plan that would be applied
   (`SchemaSynchronizer.PlanAsync`, without executing anything; see [data.md](data.md#schema-synchronization)). It unloads
   everything and leaves the report (status `Valid` or `Invalid`; statuses go from `Uploaded` and `Validating` to `Installed`,
   `Failed` or `Uninstalled`).
3. **Install**: `ExtensionCatalog.InstallAsync` unloads the packages that depend on the extension, loads the package in
   a collectible `AssemblyLoadContext`, checks the versions again (`ExtensionVersionException` if it cannot:
   a downgrade, a missing or older dependency, or a dependent that needs another version), reloads the
   dependents, recompiles the model, publishes it with the extension services and synchronizes the schema (if anything
   fails, it goes back to the previous contexts and model); afterwards the lifecycle, the jobs and the permission
   sets run. Without restarting. In a production environment, if something was already installed, it copies the
   database before touching the schema (`EnvironmentSnapshots.BackupAsync`, see [environments](environments.md#recycle-bin-and-backups)). The service container of the
   previous model is released two minutes later, so that the requests using it can finish, and the
   `EnvironmentRuntime.ModelReplaced` event notifies the open circuits.

Only platform staff upload, validate, install or uninstall (`DF0120`). Validation also examines the package's
IL (`AssemblyInspector`): it rejects APIs outside the allow-list (`DF0121`, `ExtensionApiPolicy`) and references to
types or members that do not exist (`DF0122`), and leaves *Needs consent* a package whose only findings are in the
libraries it brings (`DF0410`); at runtime, the extension's container does not hand out internal platform services (`DF0123`).
See [security](security.md#extensions-trusted-code).
4. **Uninstall**: `UninstallAsync(id, withDependents)` removes the extension from the model; its tables and data stay.
   If another installed extension depends on it, it is rejected, except with `withDependents`, which also removes the dependents
   (`ExtensionGraph.DependentsOf`) in a single model change; a dependent compiled into the host always prevents it.

At startup, `ExtensionCatalog.LoadInstalledAsync` loads what is `Installed`; a package whose dependency is missing or is
older than the minimum is not loaded and stays *Failed* with the reason, without preventing the rest from starting.

How `ExtensionLoadContext` resolves assemblies: the platform ones the host already loaded (`DotFoundry.Sdk`, the
BCL, EF Core…) are shared with the default context; an extension assembly (with `[assembly: Extension]`) is never
shared by name, because a host can reference extensions compiled with it (and the tests reference the samples).
A dependency (another extension) is resolved with the assembly already in the model, except the package's own
extension, which is the version being replaced; the rest comes from the package. An extension compiled with the host
(`PlatformOptions.Extensions`, `ExtensionCatalog.BuiltInExtensions`) cannot also be installed as a package: the
validation rejects it ("is compiled into the host"), so does `InstallAsync`, and at startup the installed package of an
extension that the host now compiles is skipped with a warning. The system extension
(`dotfoundry.system`, schema `dotfoundry`) is the platform itself: its tables go through the same compiler and synchronizer.

## Environments

`EnvironmentRegistry` (singleton) holds one `EnvironmentRuntime` per active environment, plus the control plane's
(`admin`). Each runtime has its connection string, its `MetadataModelProvider`, its `ExtensionCatalog` and creates its
scopes (`CreateScope`). `EnvironmentAccessor` (scoped) is the session; what depends on the environment
(`IMetadataModelProvider`, `ExtensionCatalog`, `IDbContextFactory<PlatformDbContext>`, `SchemaSynchronizer`) is resolved
through it. Details in [environments.md](environments.md).

## Hangfire

Hangfire stores its tables in the `dotfoundry` database (control plane). Job server queues:

| Queue | What for |
| --- | --- |
| `default` | Whatever does not declare a queue |
| `validation` | Validating extension packages (`ExtensionValidationJob`) |
| `environments` | Creating, copying and deleting environments (`EnvironmentJobs`), copying companies and purging the recycle bin (`dotfoundry:environment-snapshots`) |
| `extensions` | Jobs declared by extensions: each job queue entry taken by the dispatcher (`ExtensionJobRunner.RunEntryAsync`) |
| `reports` | Background reports (`ReportJobs`), which act as the user who requested them; see [reports](reports.md#background-and-inbox) |

Jobs receive the environment as a parameter and open their scope with `EnvironmentRuntime.CreateScope`; they act as the
system user, except reports and jobs enqueued by an extension (as whoever enqueued them; see
[Services and background jobs](sdk/services-jobs.md)), which set their identity with `IUserImpersonation` (`ScopeIdentity`, which `PrincipalCurrentUser`
checks before the cookie or the token). The dashboard is `/jobs` (only `Administrator`, read-only outside development).

## Telemetry

The action, job, subscriber, page trigger and report runners open a `TelemetryContext` with the extension whose code
runs; `ExtensionTelemetry` sends the platform's `DFT` signals and the extensions' own events (`ITelemetry<T>`) to the
instance's log and, where staff allow it, to the extension's publisher. Every database context also gets
`LongRunningQueryInterceptor`. See [Telemetry](telemetry.md#how-it-works).

## Replaceable services

`AddDotFoundryPlatform` registers with `TryAdd` some default implementations that security (or another host) replaces:

| Contract | Default | With `DotFoundry.Security` |
| --- | --- | --- |
| `ICurrentUser` | `DevelopmentUser` | `PrincipalCurrentUser` (cookie, token or system) |
| `IPermissions` | Not registered: whoever uses it falls back to `AllowAllPermissions` | `PrincipalPermissions` (RBAC, with `PermissionCache`) |
| `IPageActionAuthorizer` | `AllowAllActions` | `PermissionActionAuthorizer` |
| `IAdminCenterAccess` | `AllowAllAdminCenterAccess` (super administrator) | `PlatformAdminCenterAccess` (super administrator, technician or owner; [Admin center](admin-center.md)) |
| `IEnvironmentMembership` | everyone is a member | `OrganizationEnvironmentMembership` (through `customer_member`) |
| `IPermissionSetSync` | `NoPermissionSetSync` | `PermissionSetSync` |
| `IUserImpersonation` | `NoUserImpersonation` (stays as the scope's user) | `UserImpersonation` (the user's principal with Identity; rejects deleted or locked users) |
| `ReportLimits` | 100,000 rows, batches of 1,000 and of 500 parents | — |
| `IReportRenderer` | None: without engines, a report cannot be generated | `AddDotFoundryReporting()` (project `DotFoundry.Reporting`) registers PDF and Excel |
| `ChangeLogOptions` | Queue of 10,000 saves, one second of wait and of interval, 5 attempts | — |
| `TimeProvider` | `TimeProvider.System` | — (tests use `FakeTimeProvider`; extension code receives the same host clock, `EnvironmentRuntime` passes it to `ExtensionServiceProvider`) |

`PlatformOptions.ExtensionServiceOverrides` is applied after the `IExtensionStartup` instances when building each model's
`ExtensionServiceProvider`: it is how the [test kit](extension-testing.md) replaces a service of
an extension (`DotFoundryTestOptions.ReplaceService`). `AddDotFoundryTestPlatform` (in `DotFoundry.Testing`) registers the platform
for tests with the same services as the host, the test session identity in `ICurrentUser`/`IPermissions`,
`PermissionActionAuthorizer` over those permissions and, if passed, an `IJobScheduler` that records instead of enqueuing; it is
used both by the kit and by `tests/DotFoundry.Tests`.
