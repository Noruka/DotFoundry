# Virtual and metadata tables

**English** · [Español](../es/sdk/virtual-tables.md)

Not every table lives in the environment's database. A **virtual table** gets its rows from a source written in C#,
and the **metadata tables** describe the environment's own model (tables, fields, pages, actions, enums…). Both are
used with ordinary pages and, the metadata tables, from code too.

## Virtual tables and sources

A table whose data is not in the environment's database (Identity users, control plane
environments, Hangfire jobs) is declared **virtual** (that is how
*Users*, *Companies* or *Permission sets* work), and its rows are provided by a **source**. That way system screens are normal pages: list, card,
actions, filters, views, their own address and Ctrl+K.

```csharp
[Table("platform_environment", Type = TableType.Virtual), Caption("Environment")]
public class PlatformEnvironment : TableEntity
{
    [Key, MaxLength(40), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
    // …
}

public sealed class PlatformEnvironmentSource(ControlPlaneService control, IAdminCenterAccess access)
    : TableSource<PlatformEnvironment>
{
    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);   // on top of permissions
    public override Task<IReadOnlyList<PlatformEnvironment>> ReadAsync(TableSourceQuery query, CancellationToken ct) => …;
    public override Task<PlatformEnvironment> InsertAsync(PlatformEnvironment row, CancellationToken ct) => …;   // "New" is available
    public override Task DeleteAsync(PlatformEnvironment row, CancellationToken ct) => …;                       // "Delete" is available
}

// The platform: services.AddTableSource<PlatformEnvironment, PlatformEnvironmentSource>();
// An extension: in its IExtensionStartup, services.AddScoped<TableSource<T>, Source>().
```

- **Reading.** `ReadAsync` returns the rows the acting user can see; `TableSourceQuery.Equalities` carries the
  equality filters (a part's link, a card's key) in case the source wants to read less. The
  platform filters, sorts and pages in memory with the same syntax as in PostgreSQL, so returning too much is not
  an error. A row's `SystemId` is deterministic (a hash of the table name and the key); a table without
  `[Key]` uses the `SystemId` the source provides (the id of the user, of the API client).
- **Writing.** What the source overrides is what can be done: without `InsertAsync` there is no "New", without
  `ModifyAsync` the card is read-only, without `DeleteAsync` there is no "Delete". `Operations` also removes an operation
  that the source performs but the UI should not offer. The row returned by `InsertAsync` and `ModifyAsync` goes back to the card
  (an id, the secret of an API client that is only shown when it is created), except for the fields the user changed while
  it was saving. The data-less hooks (`OnInsert`, `OnModify`, `OnDelete`) and table permissions apply as on a
  normal table; errors for the user are `PlatformException` or `FieldValidationException`.
- **Access.** `CanAccess` is the source's own condition (platform administrators only). Without access, the
  table's pages do not appear in Ctrl+K or in the home page links, and they do not open (`TableService.CanOpen`).
- **A normal table with a source.** A PostgreSQL table can have a source just for its writes: it is read from the
  database and whatever the source overrides replaces the EF Core save (creating a company runs the per-company
  installs; an extension package is not inserted by hand, it is uploaded with the "Upload" action).
- **Limits.** A virtual table has no columns: it does not support calculated fields or FlowFilters, `[Media]`,
  auto-increment, number series, table extensions or attachments, and it is not used by API pages, diagrams,
  calendars, kanban, Gantt or widgets (`DF0100`). It does support relations (`[TableRelation]`) to another virtual or
  normal table, for the lookup dropdowns.
- **Background processes.** `list.RefreshWhile(row => condition)` and `card.RefreshWhile(...)` re-read the list
  or the card every two seconds while any row meets the condition (a package being validated, an environment being created);
  the card waits if there are unsaved changes.

The platform screens built this way are in `src/DotFoundry.Runtime/Platform` (extensions, companies,
environments, organizations and background jobs) and `src/DotFoundry.Security/Platform` (users, roles,
permission sets, objects, API clients, members, platform users and "My settings"). Those of the
[Admin center](../admin-center.md) carry `[AdminCenterPage]` and only open under `/admin`.

## Metadata and page inspection

The environment's model is exposed as **metadata tables**: virtual tables computed
in memory from the loaded metadata, declared in the SDK (`DotFoundry.Metadata`) so that extension code can read them,
and compiled into the platform's system extension (`dotfoundry` schema). They never show row data. Each one has a platform
page in `Ctrl+K` → *Administration* (`DotFoundry.Runtime/Platform/MetadataPages`, `MetadataInformationService`):

| Table (class) | Page and address | What it shows |
| --- | --- | --- |
| `table_information` (`TableInformation`) | *Table Information*, `table-information` | Each table (`schema.table`): caption, extension, type (normal, virtual, table extension, setup, query), whether it is per company, number of fields, estimated rows and size (from `pg_class`) and whether it is obsolete. Its card lists the fields; the **Count records** action counts the actual rows, per company, and requires read permission on that table. |
| `field` (`FieldInformation`) | *Fields*, `fields` | Each field: table, property, column, caption, type with neutral names (`Text`, `Integer`, `Decimal`, `Enum (Status)`...), length, class (normal, calculated, calculation filter), key, required, system, relation, obsolete and the extension that adds it. |
| `page_information` (`PageInformation`) | *Page Information*, `page-information` | Each page: caption, type, table, extension, usage category, number of actions and the page extensions that extend it (`PageMetadata.ExtendedBy`). **Fields** and **Actions** open the page's fields and actions. |
| `page_action_information` (`PageActionInformation`) | *Page Actions*, `page-actions` | Each page action, including those page extensions add: page, name, caption, area, scope, promoted, group, the permission it checks, whether it asks for confirmation, whether a page extension adds it and the extension that declares it. |
| `enum_information` (`EnumInformation`) | *Enum Information*, `enum-information` | Each enum used by a table or declared as an extensible enum: full and short name, type (enum, flags, extensible), extension, number of values and, for an extensible enum, the interfaces its values implement. Its card lists the values. |
| `enum_value_information` (`EnumValueInformation`) | *Enum Values*, `enum-values` | Each value in this environment: enum, ordinal, name, caption, style, obsolete and the extension that declares it (for an extensible enum, the one that adds it). |
| `report_information` (`ReportInformation`) | *Report Information*, `report-information` | Each report: name, caption, class (the name in permissions), extension, usage category, number of data items, the tables of its dataset, whether it has a request page and whether it always runs in the background. |
| `query_information` (`QueryInformation`) | *Query Information*, `query-information` | Each declarative query: row table (`schema.table`), caption, extension, data items, columns, whether it groups, its `Top` and the tables it reads. **Fields** opens its columns and filter fields. |
| `permission_set_information` (`PermissionSetInformation`) | *Permission Set Information*, `permission-set-information` | Each permission set declared in code (`[PermissionSet]`): code, name, extension and how many tables, pages, reports and indirect tables it has. Its card lists the permissions. Sets created by administrators are data and stay in *Permission Sets*. |
| `permission_information` (`PermissionInformation`) | *Permission Information*, `permission-information` | Each permission of those sets: set, object type (table, page, report), object (`ObjectName`, the technical name) and its caption (`ObjectCaption`), whether it is indirect and, for a table, read, insert, modify and delete. |
| `extension_information` (`ExtensionInformation`) | *Extension Information*, `extension-information` | Each extension loaded in the environment, the platform's own included: id, name, version, schema, dependencies and how many tables, pages, reports and queries it has. **Tables** and **Pages** open them. |

### Metadata tables

Extension code reads the metadata tables with `IDataContext.Query<T>()`, like any other table; the rows are computed in
memory from the environment's model, so the `DotFoundry.Linq` operators run synchronously and nothing reaches PostgreSQL:

```csharp
using DotFoundry.Linq;
using DotFoundry.Metadata;

// The values another extension added to our extensible enum.
var added = await data.Query<EnumValueInformation>()
    .Where(v => v.EnumName == typeof(CustomerStatus).FullName && v.ExtensionName != "Acme Customers")
    .ToListAsync();

// Whether an extension is loaded, and which version.
var fleet = await data.Query<ExtensionInformation>().FirstOrDefaultAsync(e => e.ExtensionId == "fabrikam.vehicles");
```

- Reading requires read permission on the table, as usual: the **PAGE INSPECTION** set has it. Code that reads them on
  behalf of any user declares it as an indirect permission of its permission set
  (`.Indirect<ExtensionInformation>(TablePermission.Read)`).
- `TableInformation.Records` and `SizeKb` are only filled in on the page, which reads them from PostgreSQL; from code they
  are empty.
- Any other virtual table is read only through its source, on its page: `IDataContext.Query<T>()` over it throws `DF0490`.

**Page inspection**: `Ctrl+Alt+F1` or **Inspect page** in the user menu opens a pane docked beside the page, in the same plane
(`Shell/PageInspector`, it does not cover the page and follows the selected row as it changes) with the page being viewed (name, type, table, extension and version, who extends it and the
table extensions of its table), the applied filters and the fields of the current record with their value (in a list, the
selected row if there is only one; those from table extensions, with the extension that adds them; system fields at the
end). A link opens *Fields* filtered by that table.

Permissions: these are normal tables for security purposes. The **PAGE INSPECTION** system permission set ("Page inspection and
metadata", `PageInspectionPermissions`) grants reading the metadata tables and opening their pages; `SUPER` includes it. Without permission to
read *Page Information* inspection is not offered (neither the shortcut nor the menu entry).
