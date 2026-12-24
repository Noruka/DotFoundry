# Data and schema

**English** · [Español](es/data.md)

How everything is stored in PostgreSQL 18: which databases exist, how each object is named, how the EF Core model is built
and what the schema synchronizer does. To write tables from an extension, see [Tables](sdk/tables.md).

## Databases and schemas

| Database | Schemas | Content |
| --- | --- | --- |
| `dotfoundry` (connection string `dotfoundry`) | `dotfoundry_control`, `dotfoundry_security`, `hangfire` | Control plane (organizations, their members and environments), users, roles, permissions and OpenIddict clients, Hangfire jobs |
| `dotfoundry_env_<customer>_<environment>` (one per environment) | `dotfoundry` + one per extension (`acme_customers`, `fabrikam_vehicles`…) | Business data and system tables of the environment |

The prefix of the environment databases is `PlatformOptions.EnvironmentDatabasePrefix` (`dotfoundry_env_`); if the name exceeded
63 characters it is truncated and a hash is appended. The PostgreSQL user needs `CREATEDB` and `CREATEROLE` (each environment gets its own role). See [environments.md](environments.md).

## Physical names

- A table is `<extension schema>.<name>`; a column, the field's name. The name is the C# name in snake_case
  (`SalesLine` → `sales_line`, `CreditLimit` → `credit_limit`) unless `[Table("…")]` or `[Field("…")]` gives another
  one (2026-12-19; before, both attributes were required). Everything in snake_case (`^[a-z][a-z0-9_]*$`, validated by
  `Identifiers` and by the analyzer: `DF0003`, also for a name taken from the C# name). Every public read/write property
  of a table is a field; `[NotMapped]` leaves one out.
- The physical name **is** the identity (2026-10-10): changing it means another table or column, and the data is
  migrated with the upgrade step. A class or property with a declared name can be renamed freely; one without, takes
  its physical name with it. Synchronization does not leave data behind silently: a column that is no longer in the
  model, and a table that is no longer in an extension's schema, are destructive changes (below), and the message says
  which `[Field("…")]` or `[Table("…")]` keeps the old name. Tables of the platform's own schema (`dotfoundry`) are not
  checked: it also holds tables outside the model (file storage).
- **Object names are unique** in an environment by class name, whatever the namespace (2026-12-19): two tables, pages,
  reports, queries, widgets, Role Centers, table or page extensions… with the same class name in the installed
  extensions are `DF0006`. An extension prefixes generic names with its own (`FabrikamVehicle`), so a name always points
  to one object. Fields too: a table extension cannot add a field with the name of a field of the table or of another
  extension of it (`DF0050`), so the table can add fields in a later version without clashing with an extension.
- The **caption** (the text users see, and its translation key) is `[Caption]`, or else the C# name split into words
  (`CreditLimit` → "Credit Limit"), for tables, fields, pages, widgets, Role Centers and reports, as for enum values.
- A table extension is a companion table with the **same name** as the base table, in the extending extension's schema.
- Relation foreign keys: `fk_<table>_<field>`; those of table extensions, through `system_id` with cascade delete.
  All of them have `ON UPDATE CASCADE`: renaming a row (changing its key) carries along the rows that reference it. A relation
  without a unique target (a conditional one, from `ITableRelations<T>`, or one to a non-unique field) is not a foreign key:
  `RelationChecks` checks it on save and on delete, and renaming updates it when its target is unique. A relation to a
  composite key completed by the row gets a composite foreign key whose `SET NULL` only clears the relation's own column.

## System columns

`TableEntity` provides, in this order at the end of the table:

| Column | Property | Notes |
| --- | --- | --- |
| `company_name` | `CompanyName` | Only in per-company tables; goes **first** in the primary key |
| `system_id` | `SystemId` | uuid v7, unique index; the interceptor assigns it if it comes empty |
| `system_created_at`, `system_created_by` | `SystemCreatedAt/By` | On insert |
| `system_modified_at`, `system_modified_by` | `SystemModifiedAt/By` | On insert and modify |
| `xmin` | (shadow) | PostgreSQL system column used as the optimistic concurrency token; it is not created |

A table extension's companion table has no version of its own: the extended row checks its own and carries the companions along.

## The EF Core model

`DotFoundry.Data/PlatformDbContext` is the only `DbContext` for business data and has no hand-written `DbSet` properties:

- `OnModelCreating` walks `MetadataModel.Tables` and maps each CLR type to its table. Only the properties with
  `[Field]` and the system ones (`StoredFields`) are included; a calculated field (FlowField or `[Computed]`) is not a column.
- `TableEntity` and `TableExtension` are excluded from the model (`modelBuilder.Ignore`): otherwise they would get in through the
  `AttachedExtensions` property.
- Only an `[AutoIncrement]` field is declared `UseIdentityByDefaultColumn`; the rest of the key is `ValueGeneratedNever`
  (the Npgsql convention would make any single-column integer key an identity).
- Relations without navigations: foreign keys with `HasOne().WithMany()`; business code does a join with LINQ if it
  needs one. Between two per-company tables the key includes the company: `(company_name, field) → (company_name, key)`.
- Secondary keys (`[Index]`, `[Unique]`) are indexes with their own name (`ix_…`/`ux_…`), with the company first in
  per-company tables; a unique one is partial and leaves out the rows with an empty text in any of its fields.
- Global company filter on `DataPerCompany` tables: `CurrentCompany == null || e.CompanyName == CurrentCompany`.
- `FingerprintModelCacheKeyFactory` caches one model per `MetadataModel` fingerprint (combination of extensions) and
  secret encryption (one per host), so installing an extension produces a new model and the existing contexts keep theirs.
- Hand-written SQL quotes its names with `SqlIdentifiers` (`DotFoundry.Data`), never by hand; values go as parameters.
- Generic queries take the LINQ methods they call from `Querying/LinqMethods`, which looks each one up once.
- `Query(TableMetadata)` gives an `IQueryable<TableEntity>` without a static type for the generic UI.

A virtual table (`TableType.Virtual`, 2026-10-15) does not go into the EF Core model and the synchronizer does not create a table for it:
its rows come from its source ([Virtual and metadata tables](sdk/virtual-tables.md#virtual-tables-and-sources)). Its physical name is only used for
permissions (`schema.table`) and addresses.

`DotFoundry.Security` has its own classic `SecurityDbContext` with migrations (`dotfoundry_security`); it does not go through the
synchronizer. See [security.md](security.md#schema-and-migrations).

## Schema synchronization

`DotFoundry.Data/SchemaSynchronizer.SynchronizeAsync` compares the EF Core model with what is in PostgreSQL
(`information_schema`, `pg_constraint`) and applies what is missing. There are no migration files.

**Applied automatically:**

- New schemas, tables and columns. A required column gets its type's default value in PostgreSQL, so an
  external `INSERT` or a column added to a table with rows does not fail.
- Lossless widenings: `varchar(n)` to a longer one or to `text`; `smallint` → `integer` → `bigint`.
- Indexes and unique keys, and the foreign keys of relations, at the end of the batch (including the unique keys that
  a relation to `SystemId` needs). A `SetNull` relation between per-company tables is created with
  `ON DELETE SET NULL (field)`, so that deleting the target row only clears the field and not `company_name`; those that were
  created earlier without the column list are rebuilt automatically (2026-10-15), as are those without `ON UPDATE CASCADE`
  (2026-12-03; they are rebuilt `NOT VALID` and validated afterwards, without blocking writes).
- Creating and dropping the declared secondary keys (`ix_…`, `ux_…`). A unique index over data that is already duplicated fails
  on synchronization, with the PostgreSQL error: clean up the data (in an upgrade step) before declaring it.
- Turning a column into an identity (advancing the counter with `setval` to the highest existing value) or removing the
  identity while keeping its values.
- Dropping the tables and columns marked `[Obsoleted(ObsoleteState.Removed)]`.

**Rejected** with `DestructiveSchemaChangeException` (and startup stops with the details): a column or a table
of an extension that is in the database but no longer in the model (it would be dropped, or left behind with its data;
see [Physical names](#physical-names): a table removed from the code goes through `[Obsoleted]` like a column), changing a type, shortening a length or making a column required when it was not. The path is to mark the
field `[Obsoleted(ObsoleteState.Pending)]`, migrate the data in an upgrade step and then `Removed`. The `force`
parameter exists for tests and tools, not for the host.

The synchronizer runs when each environment starts (if `PlatformOptions.SynchronizeSchemaOnStartup`), when an
extension is installed and when an environment is created. It returns a `SchemaSyncReport` with the applied statements.

**Without locking the table** (2026-12-03, robustness report): in a table that already exists, a new or rebuilt index is
built with `CREATE INDEX CONCURRENTLY` (and the old one is dropped with `DROP INDEX CONCURRENTLY`), outside the batch
transaction; a new foreign key is added `NOT VALID` and validated afterwards with `VALIDATE CONSTRAINT`, which does not block writes.
The batch starts with `SET lock_timeout = '15s'`: if a statement does not get its lock within that time (a long
transaction on the table), it fails and the change is retried on the next startup or installation, instead of queuing
all the requests behind it. An index left half-built (`indisvalid = false` after a failure) is rebuilt. These
control lines do not appear in the plan.

### Schema plan

`SchemaSynchronizer.PlanAsync` computes the same without executing anything (item 5.2 of the review, 2026-11-13) and returns a
`SchemaPlan`: the changes (`SchemaPlanItem`, with `Add`, `Change` or `Remove` and whether they lose data), the statements and the
destructive changes. `SynchronizeAsync` is `PlanAsync` plus execution. Package validation uses it with the model
that would result from installing it (`EnvironmentRuntime.PlanSchemaAsync`, with its own `PlatformDbContext` over that model),
so the report says what will be created before clicking "Install":

```text
OK  Schema: 3 change(s) when installed.
      + table fabrikam_vehicles.vehicle
      + column fabrikam_vehicles.customer.fleet_size (integer, default 0)
      - column fabrikam_vehicles.vehicle.fax (declared removed: its data is deleted)
WARN Schema: column fabrikam_vehicles.vehicle.fax (declared removed: its data is deleted).
ERR Schema: destructive change fabrikam_vehicles.vehicle.plate: … Mark it [Obsoleted] and move the data in an upgrade step.
```

A destructive change leaves the package *Invalid*; dropping what is marked `[Obsoleted(Removed)]` appears as a warning because
data is lost on purpose.

## Companies

Every table is per company unless `[Table("x", DataPerCompany = false)]`. Details (column, filter, assignment, relations
between shared and per-company tables, `DF0030`) in [environments.md](environments.md#companies-datapercompany).

`[Table("x", CopyWithCompany = false)]` leaves a per-company table out of *Copy company* (`DF0258` on a table that is not
per company); see [copy company](environments.md#copy-company).

## Auto-increment fields

`[AutoIncrement]` only on a `[Key]` of type `int`, one per table (`DF0070`). It is a
`GENERATED BY DEFAULT AS IDENTITY` column; while the row is not inserted it is 0 and the UI shows it empty and read-only.
See [Tables](sdk/tables.md#auto-increment-fields-autoincrement).

## Field properties

Field properties are declared on the table with attributes and are rules of the table, not of the
screen (2026-11-12, items 2.4 and 2.7 of the base system review):

| Attribute | Types | What it does | Error if not met |
| --- | --- | --- | --- |
| `[MaxLength(n)]` (DataAnnotations) | `string` | Creates `varchar(n)` and rejects a text longer than `n` characters | "The length of the string is 60, but it must be less than or equal to 50 characters. Value: …" |
| `[NotBlank]` | text only | Rejects empty or whitespace-only text. In a number, 0 is its default value, not a blank (2026-11-12) | "Name must have a value." |
| `[MinValue(x)]` / `[MaxValue(x)]` | numbers and dates | Rejects a value outside the limit. `x` is a number or, for an exact `decimal` or a date, invariant text (`"0.01"`, `"2020-01-01"`) | "The value 120 is too large. The maximum value allowed is 100." (and "too small … minimum") |
| `[DecimalPlaces(min, max)]` | `decimal`, `double` | Rounds to `max` decimals on validation and on save, without warning (2026-11-12); the UI shows at least `min` | — |
| `[BlankZero]` | numbers | The UI renders 0 as blank (list, FactBox, FastTab header, widgets, planning); the table and the API store 0 | — |

```csharp
[Key, MaxLength(20), NotBlank, Field("no")] public string No { get; set; } = "";
[DecimalPlaces(2, 2), MinValue(0), Field("credit_limit")] public decimal CreditLimit { get; set; }
[DecimalPlaces(0, 1), MinValue(0), MaxValue(50), Field("discount_pct")] public decimal DiscountPct { get; set; }
[MinValue("2020-01-01"), Field("customer_since")] public DateOnly? CustomerSince { get; set; }
```

The compiler leaves them in `FieldMetadata` (`MaxLength`, `NotBlank`, `MinValue`/`MaxValue` already converted to the field's
type, `DecimalPlaces` as `FieldDecimals`, `BlankZero`) and rejects what is inconsistent: `DF0130` (`[MaxLength]` outside a
text or with a non-positive length), `DF0131` (limits on a type that is neither a number nor a date, that do not fit or with the
minimum greater than the maximum), `DF0132` (`[DecimalPlaces]` outside `decimal`/`double` or with impossible values),
`DF0133` (`[NotBlank]` outside a stored text, `[BlankZero]` outside a number) and `DF0134` (a page `Range` that
offers values the table rejects). The analyzer also flags the first four in the editor.

A single class, `DotFoundry.Metadata/FieldRules` (`Normalize`, `Check`, `Apply`), holds the rule, and it is applied on every
path:

- **Card, editable list, planning and API**: `EventDispatcher.ValidateAsync` applies it before the [validation rules](sdk/validations.md); the
  error is a `FieldValidationException` for the field, which the UI renders next to it and the API returns as a 400
  `ValidationFailed` with `target` (the field name in the API).
- **Extension code** (`IDataContext`, actions, subscribers, jobs, upgrade): `EntityHooksInterceptor`
  applies it on save, after hooks and subscribers, to each new row on all its fields and to each modified row
  only on the fields that change (also to table extension rows). That way, an old row that breaks a rule
  added later can still be edited in everything else. An error rolls back the transaction like any other.
- **Virtual tables**: `TableService.SaveAsync` applies it before calling the source.
- **Final safety net**: if PostgreSQL still rejects a long text (22001, for example a column shorter than its
  `[MaxLength]` changed by hand), `TableService` translates it: to the field that exceeds its `[MaxLength]` or, if there is
  none, to "A text value is too long for its field in …". The Npgsql message never gets through.

With insertion when the key is complete, a `[NotBlank]` outside the key prevents inserting the row until it is filled in; on
such a card, `[Page(DelayedInsert = true)]` is advisable.

## Enums

An enum field is stored as `integer` (`NOT NULL` with default value 0, unless the property is nullable):

- A C# `enum` stores its integer value; `[Flags]` enums combine bits.
- An [`ExtensibleEnum<T>`](sdk/enums.md) stores its ordinal. `PlatformDbContext` registers in
  `ConfigureConventions` a converter per type (so that EF Core does not take it for an entity) and on each field the model's
  converter (`ExtensibleEnumConversion.For`), which reads the ordinal with the environment's values: the declared value or, if its
  extension is no longer installed, an unknown value (`IsUnknown`), always the same instance per ordinal.

The compiler gathers the values of each enum in an environment in `EnumMetadata` (`MetadataModel.Enum(type)`,
`FieldMetadata.Enum`): those of the class plus those of the `[ExtendsEnum]` classes of the installed extensions, with their
caption, style, extension and implementations. It is the only thing that filters (`FilterExpression`, `TableQuery`), API,
UI, kanban, calendar, diagrams and reports consult to name, list and read values; never a static registry, because
each environment has its own extensions and assemblies are unloaded on uninstall.

## Secondary keys

A table declares indexes on its fields (2026-10-19):

```csharp
[Table("approval_document"), Index(nameof(DocumentType), nameof(DocumentDate))]
public sealed class ApprovalDocument : TableEntity
{
    [Unique, MaxLength(50), Field("external_id")] public string ExternalId { get; set; } = string.Empty;
}
```

- `[Index(fields…)]` on the class, by property name and in that order; `Unique = true` prevents repeating the combination.
  `[Unique]` on a field is the shortcut for a single-field unique index.
- Uniqueness is per company in per-company tables, and does not count rows with an empty or null text in any of the
  fields (texts start empty).
- `TableService` translates the violation (23505) into a `FieldValidationException` on the first field: "There is already a … with
  … '…'", also in the API and in the fields of a table extension, which declares its indexes in its own class.
- The fields are columns of the table itself: not calculated, not FlowFilter, not system fields except `SystemId`; no fields,
  repeated fields, the same index twice or one on a virtual table is `DF0110`.

## Secret fields

`[Secret]` on a stored text field (2026-12-03, audit S-07) is for passwords, tokens and keys of external
services (the configuration of an integration, for example):

- In the database it is **encrypted** with the instance's Data Protection keys (`DOTFOUNDRY_KEYS_PATH`): the column
  stores `dfs1:` and the protected text (`DotFoundry.Data/SecretValues`, an EF Core value converter in
  `PlatformDbContext`; each host has its own, `PlatformDbContext.Secrets`). Extension code reads and writes the plain text, like any field. A value saved
  before the field was marked (without the prefix) is read as is and encrypted when saved again.
- It does not leave the platform: the API does not publish it (an API page that includes it is a compile error), Excel does not
  export or import it and the change log records it as `***`.
- The UI edits it as a password (`FieldControl.Password`) and does not show the saved value.
- Only on stored text: on a number, a calculated field or a `[FlowFilterField]` it is error `DF0133`.

If the Data Protection keys are lost (the `dotfoundry-keys` volume), the secrets cannot be decrypted and they have to
be entered again: the volume is included in the backups ([deployment](deployment.md#backups)).

## JSON fields (jsonb)

A field of type `System.Text.Json.JsonDocument` is a PostgreSQL `jsonb` column with a JSON document of whatever shape
the extension decides (2026-10-19: the framework only provides the type and the filtering; what the extension stores
inside is up to it):

```csharp
[Field("values"), Caption("Values")]
public JsonDocument Values { get; set; } = JsonDocument.Parse("{}");   // required: the column starts as {}

[Field("attributes")] public JsonDocument? Attributes { get; set; }      // nullable
```

- **Filter and sort by a key**: the field name, a slash and the key path, `Values/department` or
  `Values/address/city`. It works in `ListQuery` (`ListFilter`, `ListSort`, also `ListFilter.Of("Values/department",
  "SA*|HR")` with the filter syntax), in a list's address (`/documents?Values/department=SALES`) and in the API
  (`$filter=values/department eq 'SALES'`, `startswith(values/department, 'SA')`, `$orderby=values/address/city`). The
  value is compared as **text**, case-insensitively, like PostgreSQL's `field #>> '{key}'`: a key that is not
  present is empty (`''` finds it) and a number is its text. Filtering by the whole field, without a key, is an error.
- **In code**, EF Core and Npgsql translate queries on the document into `jsonb` operators, also with
  numbers and nested keys:

  ```csharp
  data.Query<Document>().Where(d => d.Values.RootElement.GetProperty("department").GetString() == "SALES");
  data.Query<Document>().Where(d => d.Values.RootElement.GetProperty("amount").GetDecimal() > 1000m);
  ```

  A document is immutable: to change it, assign a new one (`row.Values = JsonSerializer.SerializeToDocument(dict)`).
- **In the UI** it is edited as JSON text (`Textarea` by default; invalid JSON is not accepted) and rendered as
  its text. In the API it goes as is, as an object; in the CSDL it is the open complex type `DotFoundry.jsonObject`.
- A JSON field cannot be a key, a relation, calculated, FlowFilter, `[Unique]` or part of an `[Index]` (`DF0113`).
- Sample: `Account.Attributes` of the sample CRM (`attributes` in its API).

## System tables

Schema `dotfoundry` of each environment (system extension `dotfoundry.system`):

| Table | Per company | What for |
| --- | --- | --- |
| `extension_package` | No | `.nupkg` packages uploaded or downloaded from a gallery (`source`), their status, the validation report and the update found (`available_version`, `available_from`, `update_checked_at`) |
| `installed_extension` | No | Installed version of each extension (lifecycle) |
| `upgrade_tag` | No | Upgrade tags already applied |
| `company` | No | Companies of the environment |
| `profile` | No | Profiles (Role Centers) |
| `user_profile` | No | Profile chosen by each user |
| `role_center_layout` | No | Role Center layout per user and profile (JSON of `WidgetSlot`) |
| `environment_user` | No | Everyone who has entered the environment (user id and first entry), platform staff included; it lists them on the **Users** page and grants nothing |
| `page_personalization` | No | Personalization of each page per profile or user (`scope`, `owner`, `page`; JSON with columns, groups, fields, parts and FactBoxes) |
| `user_page_bookmark` | No | Favorites and last opening of each page per user (`Ctrl+K` search) |
| `diagram_layout` | Yes | Saved position of each node of a diagram |
| `no_series` | Yes | Number series: code, description, "Default Nos.", "Manual Nos.", "Date Order" |
| `no_series_line` | Yes | Ranges of each series: starting date, starting and ending number, increment, last number and date used, open, "Allow Gaps" |
| `no_series_relationship` | Yes | Series related to another one |
| `report_inbox_entry` | Yes | Report Inbox: one per background request, with the user, the request as JSON, the status and the file (`[Media]`); not copied with the company (`CopyWithCompany = false`); see [reports](reports.md#background-and-inbox) |
| `user_notification` | No | Users' inbox messages ([Notifications](sdk/notifications.md#user-notifications-inotifications)): auto-increment `entry_no`, recipient (`user_code`), message, detail, the company it was sent from, the record it is about (`source_table` + `source_record`), the page and filters it opens, when and by whom it was sent and when it was read; indexed by user; deleted after `DotFoundry:Notifications:RetentionDays` (90) |
| `hidden_notification` | No | Page notices each user chose not to see again (`user_code` + `notification_id`), with their text and when, listed in "My settings" |
| `api_subscription` | No | API subscriptions to changes (webhooks): client, receiver, entity set and company, expiration, last notified change (`last_entry_no`) and delivery status (attempts, failing since when, last error) ([extensions](api.md#9-be-notified-of-changes-webhooks)) |
| `api_change` | No | Log of changes pending notification (auto-increment `entry_no`, table, `SystemId` of the row, company, type); only written for tables with an active subscription and emptied as soon as all of them have been notified |
| `api_idempotency_key` | No | API `Idempotency-Key` values: client, key, a hash of the request and, once it succeeded, its response (status, `Location`, `ETag`, body) for replay; deleted after `DotFoundry:Api:IdempotencyHours` (24) ([API pages](sdk/api-pages.md#busy-database-and-repeated-requests)) |
| `change_log_entry` | No | Change log (always on): one entry per inserted or deleted row (with the snapshot in `snapshot`) and per modified field, with who, when, the origin and the company in a column. The runtime writes it with `COPY` after the commit, in another transaction ([Change log](sdk/change-log.md), [runtime](runtime.md#change-log)) |
| `change_log_setup` | No | Change log setup: retention days (365 by default) |
| `email_account` | No | Mailboxes: connector (SMTP or Microsoft Graph), sender, default, enabled, maximum per minute and `[Secret]` credentials ([email](email.md)) |
| `email_outbox` | No | Outbox: one email per row with status, recipients, sanitized body, attempts, next attempt, last error, the company it was queued from and the source record |
| `email_attachment` | No | Attachments of each email (cascade-deleted with it); the file is a storage `[Media]` field |
| `email_setup` | No | Email setup: maximum attempts (6) and days sent emails are kept (90) |
| `job_queue_entry` | No | Job queue: one entry per scheduled or pending job, with the company in a column, status, schedule (days, window, minutes, cron, time zone, start, expiration, next run), attempts, maximum time, category and who set it to ready ([job queue](job-queue.md)) |
| `job_queue_parameter` | No | Parameters of each entry (key entry + name, text; cascade-deleted with it) |
| `job_queue_log_entry` | No | Job queue log: one line per run (auto-increment `entry_no`) with attempt, status, start, end, user and error; no foreign key to the entry, only the platform writes it |
| `job_queue_category` | No | Job queue categories: two entries of the same category never run at the same time |
| `stored_file` | Yes | Storage files: name, type, size, SHA-256 and what they belong to (attachment: `table_name` + `record_id`; `[Media]` field: `table_name` + `field_name`). The bytes go to the store under `env/<database>/files/<id>`: by default `storage_object` and `storage_chunk` of the same schema; in a folder, S3 or an extension's store, outside PostgreSQL. `storage` says which store holds them, empty for files older than that column ([file storage](file-storage.md)) |

The tables that change all the time carry `[NoChangeLog]` and do not go through the change log: `extension_package`,
`installed_extension`, `upgrade_tag`, `role_center_layout`, `environment_user`, `page_personalization`, `user_page_bookmark`, `diagram_layout`,
`report_inbox_entry`, `user_notification`, `hidden_notification`, `api_change`, `api_idempotency_key`, `stored_file`, `email_outbox`, `job_queue_entry`, `job_queue_parameter`, `job_queue_log_entry` and the log itself; from `no_series_line`, "Last No. Used" and "Last Date
Used".

Extension setup tables (`SetupTable`) have the `primary_key` column as key (always `''`,
plus the company if they are per company) and a single row; see [Tables](sdk/tables.md#setup-and-number-series).

Control plane, schema `dotfoundry_control` of the `dotfoundry` database: `customer` and `environment` (with `file_store`, the environment's
chosen store), plus, for [file storage](file-storage.md), `file_storage_settings` (the platform's store and its settings),
`environment_file_store` (the stores each environment's extensions add, with their settings, secrets encrypted),
`file_migration` (each migration with its state, counts, last error and lease), `private_network_rule` (the private
network allow-list) and `extension_telemetry` (which publisher endpoints staff allow, with the hashing key of each; see
[Telemetry](telemetry.md)).

Virtual system tables (without columns in PostgreSQL): `dotfoundry.platform_customer`, `dotfoundry.platform_environment`,
`dotfoundry.job_definition` (the model's jobs) and `dotfoundry.platform_job_queue_entry` (runtime), and `dotfoundry_security.user`, `user_role`, `role`, `role_permission_set`,
`permission_set`, `permission_entry`, `object`, `api_client`, `api_client_role`, `language`, `region` and `user_settings`
(security).

A `[Media]` field is a nullable `uuid` column with the `id` of a `stored_file` row, without a foreign key: the file
can change rows or be left without one until the cleanup collects it. Deleting a row deletes its attachments in the same save
(`IRecordAttachments`, which the factory sets on `PlatformDbContext.Attachments` like `Numbering`).

## Queries

**Declarative queries** (2026-12-03): a `QueryDefinition<TRow>` has no table in PostgreSQL and does not go into the EF Core
model or the synchronizer (`TableMetadata.IsQuery`; `IsStored` is false, as in a virtual table).
`Querying/QueryExpressions` builds its rows as a single statement over its source tables (each one with its company
filter) and `PlatformDbContext` registers the `RowId` function (`md5(text)::uuid`) used to compute its `SystemId`. See
[Queries](queries.md#how-it-works).

The generic queries (filters, sorting, search, calculated fields, aggregates) are in `DotFoundry.Data/Querying` and are
described in [runtime.md](runtime.md#tableservice-and-queries). Extension code queries with LINQ over
`IDataContext` (`Query<T>()`, `GetAsync<T>(key)`, `FindAsync<T>(key)`), inside the action's transaction, and its
queries see the pending changes ([Data access](sdk/data-access.md)).

**Calculated fields in queries** (2026-12-03): the static query interceptor
`Querying/CalculatedFieldsQueries` (one for all contexts, like the locking one) replaces, when compiling, each
`x.Field` of a FlowField or of a `Sql` computed field with `FlowFields.Build`, so code can sort and filter by them; an
in-memory computed field throws with `DF0154`. `FlowFields.Build` builds a `Sql` computed field by replacing each field in its expression
with its value in the row (`TableQuery.ValueOf`), and `LoadAsync` projects it with the FlowFields (`TableMetadata.FlowFields`
includes the `Sql` ones). `Querying/ComputedChecks` checks when validating a package that each `Sql` expression translates
(sorting by it, without connecting; `DF0152`). In-memory computed fields are computed by the runtime
(`Extensibility/ComputedFieldsRunner`) and, from code, by `DataContext.CalcFieldsAsync` through the
`PlatformDbContext.ComputedFields` hook. The `DataContext` query provider implements the SDK's `DotFoundry.Linq.IAsyncQueryExecutor`
for the extensions' asynchronous operators.

**Locking** (2026-12-03): `Query<T>().ForUpdate(wait)` marks the query with a method of its own
(`QueryLocking.Markers`, one per wait mode: EF Core turns constants into parameters and the marker must be visible at
compile time). `LockingInterceptor.Queries` (a single `IQueryExpressionInterceptor` for all contexts, because EF Core keeps
an internal provider per set of query interceptors) replaces it with `TagWith("dotfoundry:for-update:…")` and rejects
aggregates (`DF0193`); each environment's `LockingInterceptor` sees the tag in the command and adds
`FOR UPDATE OF <root alias>` (`NOWAIT`, `SKIP LOCKED`). The alias is the one of whatever follows the first `FROM` of the main
query, table or subquery, so a `LEFT JOIN` of a table extension does not break it. `LockTable<T>` stores the table in
`PlatformDbContext.LockedTables` and `DataContext.Query<T>` applies `ForUpdate()` to it while there is a transaction.

**Bulk operation limit** (2026-12-03): deleting by filters, or an action on "all that match",
reads at most `TableService.MaxBulkRows` rows (10,000). If the filter covers more, the operation does not start and returns
`DF0384`: narrow down the filter or do it with a job that works in batches. That way a request does not load a whole table
into memory or keep a transaction open for minutes.
