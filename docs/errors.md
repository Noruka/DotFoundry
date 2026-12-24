# `DF` error codes

**English** · [Español](es/errors.md)

Declaration errors in an extension carry a `DFxxxx` code. `MetadataCompiler` produces them when it compiles the
model (at startup, when validating a package and when installing it: the message appears in the package report or stops
startup), and some are also produced by the Roslyn analyzer (`DotFoundry.Sdk.Analyzers`) while the extension is being
written in the IDE.

The constants are in `src/DotFoundry.Metadata/MetadataErrors.cs` (`MetadataErrorCodes`); the analyzer rules, in
`src/DotFoundry.Sdk.Analyzers` and in `AnalyzerReleases.Unshipped.md`.

Until 2026-11-25 the codes were `WKxxxx` (and for a few hours `NFxxxx`): with the move to DotFoundry the prefix changed
and the number was kept (`WK0088` and `NF0088` are now `DF0088`).

## Catalog

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0001` | — | Retired: a table without `[Table]` takes its name from the class; not reused | — |
| `DF0002` | — | Retired: a field without `[Field]` takes its name from the property; not reused | — |
| `DF0003` | `InvalidId` | A physical table, field or schema name that is not snake_case (`^[a-z][a-z0-9_]*$`), declared or taken from the C# name; see [Physical names](data.md#physical-names) | Yes |
| `DF0004` | `DuplicateTableId` | Two tables with the same `schema.name` | — |
| `DF0005` | `DuplicateFieldId` | Two fields with the same physical name in a table | — |
| `DF0006` | `DuplicateTypeName` | Two objects (tables, table or page extensions, pages, widgets, Role Centers, reports, queries…) with the same class name in the environment, whatever the namespace: prefix them with the extension's name; see [Physical names](data.md#physical-names) | — |
| `DF0007` | `PageWithoutTable` | A page that cannot be constructed or has no valid table | — |
| `DF0008` | `AssemblyWithoutExtension` | An assembly with tables or pages but without `[assembly: Extension(...)]` | — |
| `DF0009` | `TableWithoutKey` | A table without `[Key]` | — |
| `DF0010` | `UnsupportedFieldType` | A field of a .NET type the platform does not know how to store | — |
| `DF0011` | `InvalidAction` | A page action with an invalid signature or name (not public, static, generic, duplicated...); an unknown icon is `DF0480` | — |
| `DF0012` | `ExtendsUnknownPage` | `[ExtendsPage]` on a page that is not installed | — |
| `DF0013` | `InvalidRelation` | A relation to a table that is not installed, to a field that does not exist or is not stored, with different types, or without a target field when the key has several fields | — |
| `DF0014` | `InvalidFlowField` | Inconsistent FlowField (`Sum`, `Count`… in `IComputedFields<T>`): source table not installed, source that is not a stored field, property type that does not match the method, a condition part that is not a comparison with a row field or a constant, a constant list, `Matches` or `MatchesFilter`, or a FlowField filtering by a FlowField that itself filters by a calculated field | — |
| `DF0015` | `WidgetWithoutTable` | A Role Center widget that cannot be constructed or has no table | — |
| `DF0016` | `RoleCenterWithoutWidget` | A Role Center that cannot be constructed or places a widget that does not exist | — |
| `DF0020` | `InvalidPagePart` | A part or FactBox that is not an installed page of the right type | — |
| `DF0021` | `InvalidPartLink` | A part `.Link(...)` between fields that do not exist or are not compatible | — |
| `DF0022` | `DuplicateElementName` | Two elements of a page layout with the same name (give one another name with `.Name("…")`) | — |
| `DF0023` | `UnknownElementAnchor` | A page extension that places, moves or modifies something next to an element the page does not have | — |
| `DF0024` | `ElementNotAllowed` | An element where it does not fit: groups, rows or tabs in a side panel, the table outside the content of a list or repeated, anything other than the table in a `ListPart`, something that is not a field inside a group | — |
| `DF0025` | `InvalidElementSpan` | A `Span` outside 1 to 12, or on an element that is not inside a row | — |
| `DF0026` | `InvalidFromPart` | `FromPart` to a part that does not exist, is not a `ListPart` or is the page itself, or with a `Link` against fields that are not from its table | — |
| `DF0027` | `InvalidElementMove` | A page extension `Move` that does not say where, moves the same element twice, next to or into itself, or a field between a group and the list's columns | — |
| `DF0028` | `InvalidElementModification` | A page extension `Modify` that sets `ReadOnly`, `Importance`, `Width`, `Help` or `ToolTip` on something that is not a field or column | — |
| `DF0030` | `RelationAcrossCompanies` | A shared table (`DataPerCompany = false`) relates to the business key of a per-company table; it must go through `SystemId` (does not apply to virtual tables) | — |
| `DF0040` | `InvalidControl` | The control requested with `Control(...)` does not suit the field type | — |
| `DF0041` | `InvalidControlOptions` | Inconsistent control options (`Range`, `Mask`, `Style`) | — |
| `DF0050` | `InvalidTableExtension` | Badly declared table extension: table does not exist, has `[Key]`, duplicated field, a clash with another extension, or a field with the name of a field of the table or of another of its extensions (the analyzer flags the latter against the table) | Yes |
| `DF0051` | `InvalidPageExtension` | Page extension that places a field from outside the table or next to one the page does not show | — |
| `DF0052` | `InvalidEventSubscriber` | Event subscriber with an invalid signature or target | — |
| `DF0053` | `InvalidLifecycle` | More than one install step per extension, or one that cannot be constructed | — |
| `DF0054` | `InvalidJob` | Job without `[Job]`, with a duplicated name or an invalid cron | — |
| `DF0055` | `InvalidPermissionSet` | Permission set without `[PermissionSet]`, with a duplicated code or on objects that do not exist | — |
| `DF0060` | `InvalidDiagram` | Diagram without a title, without a single key field, or with fields that are not from the table | — |
| `DF0061` | `InvalidDiagramLink` | Diagram links to a table that does not exist or with fields that do not have the type of the node key | — |
| `DF0070` | `InvalidAutoIncrement` | `[AutoIncrement]` outside the primary key, on a type that is not `int`, or repeated in the table | Yes |
| `DF0071` | `InvalidDelayedInsert` | `[Page(DelayedInsert = true)]` on a page that is neither a list nor a card, or on a list that does not let you fill in its key | Yes |
| `DF0080` | `InvalidSetupTable` | A setup table (`SetupTable`) declares its own `[Key]`: its only key is `PrimaryKey` | Yes |
| `DF0081` | `InvalidNumberSeries` | `[NumberSeries]` outside a text field of the key, or pointing at something that is not a text field of an installed `SetupTable` | Yes |
| `DF0082` | `InvalidFilter` | A filter that cannot be parsed or does not fit the field type (`MatchesFilter("…")` in a FlowField, `Where(field, "…")` of a widget, a diagram or a view), a `[FlowFilterField]` that is not nullable, placed as a column or card field, or a view without a caption, duplicated or on a field that does not exist | — |
| `DF0083` | `InvalidActionCondition` | `[PageAction(Enabled = …)]` or `Visible = …` that does not name a public `bool M()` or `bool M(TEntity)` method of the same class, or a `bool M(TEntity)` on an action that does not act on a row | — |
| `DF0084` | `InvalidPageVariable` | Page variable without `[PageVariable]`, from another page, of an unsupported type, with the name of a table field, as a filter field, or a page that shows variables without implementing `IAfterGetRecord<T>` (or with another table) | — |
| `DF0085` | `InvalidMedia` | `[Media]` on a field that is not `Guid?`, or that is also a key, calculated, FlowFilter or relation | — |
| `DF0086` | `InvalidApiPage` | API page without `[ApiPage]`, with names that are not camelCase, a version that is not `vX.Y` or `beta`, `PageSize` outside 1–1000, a field that is not from the table or is duplicated, entity set or entity duplicated on the same route, a part that is not an API page of the same route or has no links, or a `[ServiceEnabled]` action that does not act on a row | — |
| `DF0087` | `InvalidUserCode` | `[UserCode]` on a field that is not text, with `[TableRelation]`, or on a FlowFilter field | — |
| `DF0088` | `InvalidPublicPage` | Public page that is not a simple card or list: a setup page, with actions, parts or attachments, or a list with a card, editing or `DelayedInsert` | — |
| `DF0089` | `InvalidCalendar` | Calendar whose title, fields, color, filters or resource are not table fields, whose start is not a date (or a `DateOnly` and a `TimeOnly`), whose end does not have the start's type (or `TimeOnly` with a separate time) or whose duration is not `int` | — |
| `DF0090` | `InvalidKanban` | Kanban whose columns come from a field that is neither an enum nor has `[TableRelation]`, or is calculated; columns or limits that are not enum values, or a sort field that is not `int` | — |
| `DF0091` | `InvalidGantt` | Gantt whose start and end are not dates of the same type, with a non-numeric progress, without a key to link tasks when there is a parent or dependencies, or with a parent or a dependency table whose fields do not have the key type | — |
| `DF0092` | `UntranslatedMessage` | Analyzer only, warning: an exception for the user (`PlatformException` and derived types) with the message written as is (literal, interpolated or concatenated) instead of `T("…", arguments)`; see [Languages](languages.md) | ✓ |
| `DF0100` | `InvalidVirtualTable` | Virtual table (`[Table(…, Type = TableType.Virtual)]`) with something only a PostgreSQL table has: calculated or FlowFilter fields, `[Media]`, auto-increments, number series, table extensions or attachments, or used by an API page, a diagram, a calendar, a kanban, a Gantt or a widget; see [Virtual tables](sdk/virtual-tables.md#virtual-tables-and-sources) | — |
| `DF0101` | `InvalidActionFile` | Action with more than one `ActionFile` parameter, with a `MaxFileSize` that is not positive, or with `Accept`/`MaxFileSize` without receiving a file | — |
| `DF0110` | `InvalidIndex` | Secondary key (`[Index]`, `[Unique]`) without fields, with a field that is not a table column or is duplicated, the same index twice, or on a virtual table; see [Secondary keys](data.md#secondary-keys) | — |
| `DF0111` | `InvalidOpensCard` | `list.OpensCard<T>(field)` outside a list, together with `CardPage<T>()`, toward something that is not an installed card, or with a field that does not have the type of the card key; see [Addresses](sdk/pages.md#addresses-navigation-and-saving) | — |
| `DF0112` | `InvalidActionOptions` | An action receives a row from a table that is not virtual (nor its own table), from a table extension, or more than one set of options; see [Actions that ask for data](sdk/actions.md#actions-that-ask-for-data) | — |
| `DF0113` | `InvalidJsonField` | A JSON field (`JsonDocument`, `jsonb`) as a key, relation, calculated, FlowFilter, `[Unique]` or in an `[Index]`; it is filtered by its keys; see [JSON fields](data.md#json-fields-jsonb) | — |
| `DF0130` | `InvalidMaxLength` | `[MaxLength]` on a field that is not text or with a length that is not positive; see [Field properties](data.md#field-properties) | ✓ |
| `DF0131` | `InvalidValueLimit` | `[MinValue]`/`[MaxValue]` on a field that is neither numeric nor a date, with a value that does not fit its type (a `double` with decimals on an integer, a text that cannot be parsed) or with the minimum greater than the maximum | ✓ |
| `DF0132` | `InvalidDecimalPlaces` | `[DecimalPlaces]` outside `decimal`/`double`, with the minimum greater than the maximum or with more than 18 decimals | ✓ |
| `DF0133` | `InvalidFieldRule` | `[NotBlank]` on a field that is not text or that is calculated or FlowFilter, `[BlankZero]` on one that is not numeric, or `[Secret]` on one that is not stored text (calculated, FlowFilter, key, relation or in a virtual table) or published on an API page; see [Secret fields](data.md#secret-fields) | ✓ |
| `DF0134` | `PageRangeOutsideTable` | The `Range(min, max)` of a field on a page goes beyond the table's `[MinValue]`/`[MaxValue]` | — |
| `DF0135` | `TestFieldWithName` | Analyzer only: `TestField` called with the field name as an argument (`TestField(Code, nameof(Code))`); the name comes from the expression, see [Data access](sdk/data-access.md) | ✓ |
| `DF0170` | `InvalidEnumValue` | An `ExtensibleEnum` that is not a sealed class, does not derive from `ExtensibleEnum` of itself or has no parameterless constructor, or a value that is not `public static readonly`, is null or reuses another; see [Extensible enums](sdk/enums.md) | ✓ |
| `DF0171` | `DuplicateEnumOrdinal` | Two values of the same enum with the same ordinal in an environment (from the same extension or from two) | — |
| `DF0172` | `DuplicateEnumName` | Two values of the same enum with the same name in an environment | — |
| `DF0173` | `InvalidEnumExtension` | `[ExtendsEnum]` on a class that is not static, on a type that is not an `ExtensibleEnum` (a C# `enum` is closed) or on an enum that does not belong to an installed extension | ✓ |
| `DF0174` | `InvalidEnumImplementation` | `[Implements]` with something that is not an interface or a `Default`/`UnknownValue` that does not implement it, `[Implementation]` with an abstract class or one that implements none of the declared interfaces, or a value without an implementation or `Default` | — |
| `DF0175` | `UnknownEnumValue` | A page (the columns or limits of a kanban) that names a value no installed extension declares | — |
| `DF0250` | `InvalidReport` | A report without `[Report("name")]`, with an invalid name (lowercase letters, digits, `-`, `_`, up to 50) or duplicated in the environment, without a parameterless constructor, or whose `Dataset`/`Pdf`/`Excel` fails when declared; see [Reports](reports.md) | ✓ |
| `DF0251` | `InvalidReportDataItem` | A dataset level on something that is not an installed table, a duplicated table, a link with the parent that is not equalities between columns of the same type, a `Take` that is not positive, or an empty dataset | — |
| `DF0252` | `InvalidReportLayout` | A PDF or Excel layout with a table that is not in the dataset (or not in that place), a column that is not from the level, a total on something that is not a number, an image that is not `[Media]`, an empty body or an invalid sheet name | — |
| `DF0253` | `InvalidReportCompute` | A computed column without a name, with a duplicated name or the name of a field, or of a type that cannot be rendered or exported | — |
| `DF0254` | `InvalidReportField` | `RequestFilters`, `OrderBy` or `Columns` with something that is not a field of the level's table that can be filtered, sorted or shown | — |
| `DF0255` | `InvalidReportOptions` | A report's options are neither a virtual table (that is not a table extension) nor `NoReportOptions` | — |
| `DF0256` | `InvalidPageReport` | `[PageReport]` with something that is not an installed report, on a page that is neither a list nor a card, or with a dataset whose first level is not the page's table | — |
| `DF0257` | `InvalidExcelPage` | `[Page(ExcelExport = true)]` or `ExcelImport = true` on a page that is not an internal list (`ListPage`/`ListPartPage`); see [Excel from lists](sdk/excel-copy-company.md#excel-from-lists) | ✓ |
| `DF0258` | `InvalidCopyWithCompany` | `[Table(CopyWithCompany = false)]` on a table that is not per company (`DataPerCompany = false`) or is virtual; see [Copy company](sdk/excel-copy-company.md#copy-company) | ✓ |
| `DF0280` | `InvalidChangeLogPart` | `ChangeLog()` on a page whose table has no change log (virtual, table extension or with `[NoChangeLog]`) or that is neither a list nor a card; see [Change log](sdk/change-log.md) | — |
| `DF0281` | `InvalidNoChangeLog` | `[NoChangeLog]` where it does nothing: a virtual table or a field without a column (calculated or FlowFilter) | ✓ |
| `DF0290` | `InvalidDependency` | A dependency in `[assembly: Extension(Dependencies = …)]` that is neither `id` nor `id>=X.Y` (2 to 4 numbers), is duplicated or names the extension itself; see [Dependencies and versions](sdk/create-extension.md#dependencies-and-versions) | ✓ |
| `DF0291` | `MissingDependency` | A dependency that is not installed or whose version is older than the declared minimum | — |
| `DF0292` | `DependencyCycle` | Extensions that depend on each other in a circle (reported once per cycle, with its path) | — |
| `DF0320` | `InvalidTotal` | `Total()` on a column that is not numeric, on a page variable, on a group field or a filter panel field, or on a page that is not a list; `ShowCount()` outside a list; see [List totals](sdk/lists.md#list-totals) | — |
| `DF0321` | `InvalidPersonalization` | `Hidden()` together with `Locked()` on a column or a field, or `Hidden()` on a key field or a `[Required]` one (they are always shown); see [Personalizing a page](sdk/icons-personalization.md#personalize-a-page) | — |
| `DF0322` | `InvalidPreview` | `Control(FieldControl.Preview)` or `list.Preview(field)` on a field that is not `[Media]`, or `Preview()` on a public page; see [PDF and image preview](sdk/files.md#pdf-and-image-preview) | — |
| `DF0323` | `InvalidDatePeriod` | `GroupBy(field, DatePeriod.X)` of a chart or `Period(field, …)` of an indicator on a field that is not a date (`DateOnly`, `DateTime`, `DateTimeOffset`) or is not from the table; see [Charts and indicators by period](sdk/role-centers.md#charts-and-cues-by-period-and-value-widgets) | — |
| `DF0324` | `InvalidComparison` | `Compare` without `Period`, or `Series` on a pie or donut chart (or on a field that is not from the table) | — |
| `DF0325` | `InvalidValueWidget` | `ValueWidget<T>` with a `T` that is not `int`, `long`, `decimal`, `double` or `TimeSpan` | — |
| `DF0326` | `InvalidEmbeddedPage` | `PageAccess.Embedded` on a page that is neither a card nor a diagram, or on a setup table; see [Embedded pages](sdk/public-embedded-pages.md#embedded-pages) | — |
| `DF0460` | `InvalidUsageCategory` | `[Page<X>]` or `[Report<X>(name)]` with an `X` that does not derive from `UsageCategoryDefinition`, is abstract or is not in an installed extension; see [Extension usage categories](sdk/icons-personalization.md#usage-categories) | — |
| `DF0600` | `InvalidIsolatedSubscriber` | `Isolated = true` on a subscriber of a "before" event (`OnBeforeInsert`, `OnBeforeModify`, `OnBeforeDelete`, `OnBeforeRename`, `OnBeforeValidate`, `ActionEvent.OnBefore`) or of `OnAfterValidate`, where throwing is how a subscriber rejects; see [Isolated subscribers](sdk/events.md#isolated-subscribers) | — |
| `DF0610` | `InvalidTelemetryEndpoint` | `[assembly: Extension(Telemetry = …)]` that is not an absolute `https` address or carries a user name, a query or a fragment; `TelemetryHeaders` that are not `name=value` pairs separated by commas, repeat a name, or come without `Telemetry`; see [Telemetry](telemetry.md#for-extension-developers) | — |
| `DF0640` | `InvalidShortcutKey` | A `[PageAction(ShortcutKey = …)]` that is not modifiers (`Ctrl`, `Shift`, `Alt`) plus a supported key, a letter, digit or editing key without `Ctrl` or `Alt`, `Shift` with a digit, or a shortcut the browser or the platform already use; see [Keyboard shortcuts](sdk/actions.md#keyboard-shortcuts) | — |
| `DF0641` | `DuplicateShortcutKey` | Two actions of a page with the same `ShortcutKey`, counting those its page extensions add | — |
| `DF0650` | `InvalidNewDialog` | `card.NewDialog(…)` names a field that is not on the card; see [Creating in a dialog](sdk/pages.md#creating-in-a-dialog-newdialog) | — |

## Ranges

Each development takes the next free range of ten:

| Range | Area |
| --- | --- |
| `DF0001`–`DF0010` | Metadata core (MVP) |
| `DF0011`–`DF0016` | Phase 2: actions, relations and calculated fields, widgets and Role Centers |
| `DF0020`–`DF0029` | Parts and FactBoxes; `DF0022`–`DF0028`, page layout as an element tree (2026-11-25) |
| `DF0030`–`DF0039` | Multi-company |
| `DF0040`–`DF0049` | Blueprint controls |
| `DF0050`–`DF0059` | Phase 3, extensibility |
| `DF0060`–`DF0069` | Diagrams |
| `DF0070`–`DF0079` | Auto-increments and inline insertion |
| `DF0080`–`DF0099` | SaaS platform (2026-10-15): setup, number series, filters, table extensions, dynamic pages, API, public pages, calendar, kanban and Gantt |
| `DF0100`–`DF0109` | System screens as pages (2026-10-15): virtual tables and actions with a file |
| `DF0110`–`DF0119` | Data and actions for product extensions (2026-10-19): secondary keys, `jsonb` fields, actions with a dialog, API |
| `DF0120`–`DF0129` | Extension security (2026-12-03): who installs them, forbidden APIs, broken references and internal services; runtime errors, below |
| `DF0130`–`DF0139` | Table field properties (2026-11-12): `[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]`, `TestField` |
| `DF0140`–`DF0149` | Search, drill-down and lookup (2026-12-03, items 4.1–4.3 of the review): `DF0140`–`DF0142`; see below |
| `DF0150`–`DF0159` | Computed fields (2026-12-03, item 2.1 of the review): `DF0150`–`DF0156`; see below |
| `DF0160`–`DF0169` | Reserved by range for the threads of the base system review (2026-11-12) |
| `DF0170`–`DF0179` | Extensible enums (item 2.2 of the review, 2026-11-20): `DF0170`–`DF0175` |
| `DF0180`–`DF0189` | Relations with conditions and renaming records (2026-12-03, items 2.3 and 2.5 of the review; relations in code 2026-12-19): `DF0180`–`DF0187`; see below |
| `DF0190`–`DF0199` | Transactions and events (2026-12-03, items 2.6 and 3.1 of the review): action subscribers, `CommitAsync` and `ForUpdate`; see below |
| `DF0200`–`DF0209` | Dialogs and page triggers (2026-12-03, items 3.2 and 4.4 of the review): `DF0200`–`DF0203` from the compiler, `DF0204`–`DF0206` when asking; see below |
| `DF0210`–`DF0219` | Reserved by range for the threads of the base system review (2026-11-12) |
| `DF0220`–`DF0229` | Wizards and journals (2026-12-03, item 4.5 of the review): `DF0220`–`DF0224`; see below |
| `DF0230`–`DF0239` | Reserved by range for the threads of the base system review (2026-11-12) |
| `DF0240`–`DF0249` | Outgoing email (2026-12-03): `DF0240` from the compiler, the rest at runtime; see below |
| `DF0250`–`DF0259` | Reports (2026-11-13): `DF0250`–`DF0256`; `DF0257`/`DF0258` Excel from lists and copy company (2026-11-20); `DF0259` free |
| `DF0260`–`DF0269` | Job queue ([job-queue.md](job-queue.md)) |
| `DF0270`–`DF0279` | Declarative queries (2026-12-03, item 3.5 of the review): `DF0270`–`DF0278`; see below |
| `DF0280`–`DF0289` | Change log (2026-11-20): `DF0280` FactBox on a page without a change log, `DF0281` `[NoChangeLog]` with no effect |
| `DF0290`–`DF0299` | Extension lifecycle (2026-11-13): dependencies with a minimum version and cycles |
| `DF0300`–`DF0309` | Extension test kit (2026-11-13, item 5.3 of the review): `DotFoundry.Testing` errors, below |
| `DF0310`–`DF0319` | Reserved for the threads of the base system review (`$batch` API and webhooks) |
| `DF0320`–`DF0329` | Totals, personalization, preview, charts by period and embedded pages (2026-11-13) |
| `DF0330`–`DF0339` | Organization membership: runtime errors, below |
| `DF0340`–`DF0349` | `dotnet dotfoundry new` wizard (2026-11-25): tool errors, below |
| `DF0350`–`DF0359` | Admin center (2026-11-26): runtime errors, below |
| `DF0360`–`DF0369` | Identity with any OpenID Connect provider (`Oidc` mode, 2026-11-26): runtime errors, below; `DF0365`–`DF0369` reserved |
| `DF0370`–`DF0379` | NuGet extension galleries (2026-12-03): runtime errors, below; `DF0378`/`DF0379` free |
| `DF0380`–`DF0389` | Hardening (2026-12-03): subscriber loops, unexpected errors, limits, jobs, API and backups; runtime errors, below |
| `DF0390`–`DF0399` | Sign-in and public address (2026-12-03): runtime errors, below |
| `DF0400`–`DF0409` | Instance branding (2026-12-04): runtime errors, below |
| `DF0410`–`DF0419` | Extension API allow-list (2026-12-08): runtime errors, below; `DF0413`–`DF0419` free |
| `DF0420`–`DF0429` | Organization quotas (2026-12-08): runtime errors, below |
| `DF0430`–`DF0439` | Debugging and symbol feed (2026-12-08): runtime errors, below |
| `DF0440`–`DF0449` | Container per environment (2026-12-08): runtime errors, below |
| `DF0450`–`DF0459` | Live debugging (2026-12-08): runtime errors, below |
| `DF0460`–`DF0469` | Extension usage categories (2026-12-16): `DF0460` |
| `DF0470`–`DF0479` | Free |
| `DF0480`–`DF0489` | Icons (2026-12-16): typed built-in icons and extension icons; see below |
| `DF0490`–`DF0499` | Metadata tables (2026-12-16): runtime errors, below; `DF0491`–`DF0499` free |
| `DF0500`–`DF0509` | Free |
| `DF0510`–`DF0519` | File stores (2026-12-16): extension stores, migrations and the private network allow-list; see below |
| `DF0520`–`DF0529` | Developer publish (2026-12-19): runtime and tool errors, below; `DF0525`–`DF0529` free |
| `DF0530`–`DF0539` | Transactional resilience (2026-12-19): transient database failures, job retries and idempotent API requests; runtime errors, below; `DF0535`–`DF0539` free |
| `DF0540`–`DF0549` | Validation rules (2026-12-21): `IValidations<T>` and `IPageValidations<T>`, `DF0540`–`DF0543`; see below |
| `DF0550`–`DF0559` | Instance email, account recovery, passkeys, API client credentials and sign-in settings (2026-12-20): runtime errors, below; `DF0559` free |
| `DF0560`–`DF0569` | Collected errors (2026-12-20): errors with record, field and actions, collected and fixed; see below |
| `DF0570`–`DF0579` | Notifications (2026-12-20): page notices and user notifications; see below |
| `DF0580`–`DF0589` | Field help and lookups (2026-12-20): the tooltip analyzer and lookups and modal cards from code; see below |
| `DF0590`–`DF0599` | Breaking changes (2026-12-20): comparing an extension with its previous version; see below; `DF0598`–`DF0599` free |
| `DF0600`–`DF0609` | Protected execution (2026-12-20): protected work, isolated subscribers and actions without commits; see below |
| `DF0610`–`DF0619` | Telemetry (2026-12-20): the publisher endpoint, the extension's own events and the staff's consent; see below; `DF0614`–`DF0619` free |
| `DF0620`–`DF0629` | MCP server (2026-12-20): tool calls of the environment's MCP server; see below; `DF0624`–`DF0629` free |
| `DF0630`–`DF0639` | Security hardening (2026-12-21): replaced security services, credential throttling, developer token proofs, isolated sandboxes, worker networks, embedded links and trusted proxies; see below; `DF0637`–`DF0639` free |
| `DF0640`–`DF0649` | Temporary tables, progress windows and action shortcuts (2026-12-21): `DF0640`–`DF0641` from the compiler, `DF0642`–`DF0644` at runtime; see below; `DF0645`–`DF0649` free |
| `DF0650`–`DF0659` | New records in a dialog (2026-12-22): `DF0650` from the compiler; `DF0651`–`DF0659` free |
| `DF0660`–`DF0669` | Active sessions (2026-12-24): closing sessions; see below; `DF0662`–`DF0669` free |
| `DF0670`– | Free: the next development that needs codes |

## Test kit (`DF0300`–`DF0309`)

They are produced not by the compiler but by the `DotFoundry.Testing` test kit ([Extension testing](extension-testing.md)):
they come in a `DotFoundryTestException` (with the `Code` property) that fails the test with a message saying what is
missing. The constants are in `src/DotFoundry.Testing/DotFoundryTestException.cs` (`DotFoundryTestErrors`).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0300` | `DatabaseUnavailable` | There is no PostgreSQL for the test (`DOTFOUNDRY_TEST_PG` empty and no `UseConnectionString`): the test is **skipped** with this message, it does not fail |
| `DF0301` | `ExtensionInvalid` | The extension does not compile as a model (the message carries the compiler's `DF` errors) or its `.nupkg` does not pass *Extensions* validation |
| `DF0302` | `DependencyMissing` | The extension depends on another one (`Dependencies` of `[Extension]`) that was not added with `AddExtension` |
| `DF0303` | `PageUnknown` | The page is not in the model, is not of the requested type (a list opened as a card) or the action did not ask to open that page |
| `DF0304` | `FieldNotOnPage` | The field is not on the page or is hidden for the row (its `Visible` or its group's) |
| `DF0305` | `FieldNotEditable` | The field cannot be edited on the page: `ReadOnly`, calculated, variable, auto-increment, key of an already inserted row, or its `Editable` rule on the saved row |
| `DF0306` | `ActionUnavailable` | The page does not have that action, or it is hidden or disabled for the row or the selection; or a notice has no button with that caption, or the button does not run code |
| `DF0307` | `ActionDenied` | Whoever acts in the session cannot run the page or the action, or cannot insert or modify the row |
| `DF0308` | `ActionOptionsMissing` | The action asks for options (its dialog) and the test did not fill them in |
| `DF0309` | `RecordNotFound` | The row does not exist for the session (another company, filtered) or no row in the list meets the `Select` condition |

## Organization membership (`DF0330`–`DF0339`)

Not produced by the compiler: it appears in the message of a denied permission (`PermissionDeniedException`). The
constant is in `src/DotFoundry.Runtime/Environments/EnvironmentMembership.cs` (`MembershipErrors`).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0330` | `NotMember` | The person is not a member of the organization of the environment's customer (or the organization is blocked): they can do nothing in it |
| `DF0331`–`DF0337` | — | Retired with extension licensing; not reused |

## Admin center (`DF0350`–`DF0359`)

They are not produced by the compiler: they appear in the message of a denied permission or a business error in the
[Admin center](admin-center.md) and in the security screens. The constants are in
`src/DotFoundry.Runtime/Environments/AdminCenter.cs` (`AdminCenterErrors`).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0350` | `NoAccess` | Whoever acts cannot enter the Admin center (they are neither platform staff nor owner of any organization) |
| `DF0351` | `NotYourOrganization` | The organization does not belong to whoever acts, or the operation is for platform staff only (creating or deleting organizations, roles and shared sets) |
| `DF0352` | `StaffOnlyBySuper` | A technician tries to change or delete a super administrator or another technician |
| `DF0353` | `LastOwner` | Removing, demoting or deleting the person would leave the organization without an owner |
| `DF0354` | `ManagedByProvider` | With external organizations (Oidc mode with `Claims:Organizations`), people and their organizations (members, names, blocks, sign-ups) are changed in the identity provider. Formerly `ManagedByHub` |
| `DF0355` | `ProductionDelete` | An owner tries to delete a production environment |
| `DF0356` | `PlatformRole` | An attempt to assign a platform role (`Administrator`, `Technician`, `Anonymous`) in an organization or an environment |
| `DF0357` | `ClientEnvironment` | An API client of one organization requests an environment of another (403), or is given one that is not from its own |

## OIDC identity (`DF0360`–`DF0369`)

They are not produced by the compiler: they appear when the host starts, on the sign-in screen (`/account/login?failed=DF036x`)
or in the security screens with [any OpenID Connect provider](security.md#external-identity-any-openid-connect-provider).
The constants are in `src/DotFoundry.Security/Services/ExternalUsers.cs` (`IdentityErrors`).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0360` | `OidcMisconfigured` | `DotFoundry:Identity:Mode=Oidc` without `Oidc:Authority` or without `Oidc:ClientId`, or with an authority that is not `https://` outside development: the host does not start |
| `DF0361` | `ProviderUnavailable` | The provider configuration could not be read, the code exchange failed, or the `id_token` could not be validated |
| `DF0362` | `UserNotAllowed` | With `NewUsers=Existing` there is no user with that email, the email domain is not in `AllowedEmailDomains`, or the user is blocked |
| `DF0363` | `SubjectConflict` | The email is already linked to another identity (another `sub`), a user with that email exists but the provider does not consider it verified, or the token carries no identifier or email |
| `DF0364` | `ExternalPasswords` | An attempt to set a local password with external sign-in (Oidc) |
| `DF0365`–`DF0369` | — | Reserved |

## Extension wizard (`DF0340`–`DF0349`)

They are produced not by the compiler but by the `dotnet dotfoundry new` tool ([Creating an extension](sdk/create-extension.md)):
they appear in the console as `error DF0340: …` and the command ends with exit code 1 (2 with `DF0347`). The constants are in
`tools/DotFoundry.Cli/CliErrors.cs` (`CliErrors`). An invalid answer to a question is not an error: the question is asked again.

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0340` | `InvalidName` | The project name is not a C# namespace (`Contoso.Sales`), or the display name, the publisher or the description are empty |
| `DF0341` | `InvalidId` | The id is not lowercase letters and digits separated by `.`, `-` or `_`, is longer than 63 characters, or belongs to the platform (`dotfoundry.*`) |
| `DF0342` | `InvalidVersion` | The extension version or the `--dotfoundry-version` one is not `major.minor.patch` (with an optional fourth number) |
| `DF0343` | `OutputNotEmpty` | The target folder already exists and has something in it |
| `DF0344` | `TemplateFailed` | The template is not next to the tool, `dotnet` could not be run, or `dotnet new` failed (the message carries its output) |
| `DF0345` | `InvalidSource` | The package source (`new --source`, `check --source`) is neither an http(s) address nor an existing folder |
| `DF0346` | `MissingName` | Without questions (`--yes` or redirected input) no name was given |
| `DF0347` | `InvalidArguments` | Unknown command or option, an option without its value, a misspelled `true`/`false`, or a second name |
| `DF0348` | `CheckFailed` | `dotnet dotfoundry check`: no extension project found (none or several), the build failed, or the assembly does not exist, is not .NET, or has no `[Extension]` (model errors come out with their own `DF` code) |
| `DF0349` | `SymbolsFailed` | `dotnet dotfoundry symbols`: no API client (`--client-id`/`DOTFOUNDRY_CLIENT_ID` and `DOTFOUNDRY_CLIENT_SECRET`), the instance cannot be reached or rejects the client, or the project folder does not exist |

## Extension security (`DF0120`–`DF0129`)

They are produced not by the compiler but by the platform when uploading, validating or running an extension (`ExtensionSecurityErrors`,
`src/DotFoundry.Runtime/Extensions/ExtensionSecurityErrors.cs`; see [security.md](security.md#extensions-trusted-code)).

| Code | Constant | When |
| --- | --- | --- |
| `DF0120` | `AdministratorsOnly` | Someone who is not platform staff (`Administrator`) uploads, validates, installs, updates, uninstalls or deletes a package, or installs it from a gallery |
| `DF0121` | `ForbiddenApi` | Validation finds in the package an API outside the extension allow-list ([security](security.md#extension-api-allow-list)): direct database access (Npgsql, EF Core), files, processes, environment variables, threads, assembly loading, reflection that invokes, unsafe or native code; an assembly in the package with a reserved name (`System.*`, `Microsoft.*`, `DotFoundry.*`, a library the host provides) or an extension id starting with `dotfoundry.` |
| `DF0122` | `BrokenReference` | The package calls a type or member that does not exist in what is installed: an incompatible change in the extension it depends on or in the SDK; validation rejects it instead of failing at runtime |
| `DF0123` | `HostServiceNotAllowed` | Extension code asks the container for an internal platform service that is not in the SDK |
| `DF0124` | `MetadataErrorCodes.InvalidIndirectPermission` | From the metadata compiler (2026-12-03): `[IndirectPermission]` on a type that is not an installed table, or without any permission. See [security.md](security.md#permissions-in-code) |
| `DF0125` | `SuperuserConnection` | Warning on startup (2026-12-08): the platform connects to PostgreSQL as a superuser, which ignores the environment database roles. The host starts and the Admin center shows it on every environment; a later version will refuse it. See [deployment](deployment.md#database-user) |
| `DF0126` | `OutboundErrors.Denied` | An `IOutboundHttp` call without HTTPS, with a user in the address, or to a private, loopback or cloud metadata address, also after DNS resolution or a redirect (`OutboundRequestDeniedException`) |
| `DF0127` | — | Retired with the declared outbound hosts (`[assembly: OutboundHost]`); not reused |
| `DF0128` | `ControlPlanePackage` | A package is uploaded or installed in the control plane (`admin`), or one registered there would be loaded: packages only run inside an environment |
| `DF0129` | `EnvironmentRoleFailed` | The environment's own database role could not be created or applied on startup; the environment runs with the platform's connection and the Admin center shows the reason |

A read or write without permission from code is still a `PermissionDeniedException`, without a code, as in the UI.

## Transactions and events (`DF0190`–`DF0199`)

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0190` | `MetadataErrorCodes.InvalidActionSubscriber` | An action subscriber (`[EventSubscriber<Page>(nameof(Action), ActionEvent.X)]`) on a page that is not installed, an action that does not exist on it, with `Field`, with a row from another table, or with a parameter the dispatcher cannot supply | — |
| `DF0192` | `TransactionAnalyzer.CommitInsideSave` | Warning: `CommitAsync` inside a table hook (`OnInsertAsync`, `OnModifyAsync`, `OnDeleteAsync`...), a validation rule or reaction (`Validations`) or a table event subscriber; at runtime it is refused with `PlatformException` | Yes, warning |
| `DF0193` | `TransactionAnalyzer.ForUpdateOnAggregate` / `LockingInterceptor.ForUpdateOnAggregate` | `ForUpdate()` followed by `Count`, `Sum`, `Any`, `GroupBy`, `Distinct` or another aggregate: a warning while writing and a `PlatformException` with the code at runtime | Yes, warning |

`DF0191` and `DF0194`–`DF0199` remain free in the range. An exhausted lock wait (`DotFoundry:Data:LockTimeout`), a deadlock
and a `CommitAsync` where it does not belong are `PlatformException` without a code ([Other errors](#other-runtime-errors)).

## Search, drill-down and lookup (`DF0140`–`DF0149`)

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0140` | `InvalidSearchField` | `list.SearchIn(…)` with a field that is not from the page's table or that the search box cannot search (calculated, page variable, FlowFilter, `[Media]`, JSON); see [Search, drill-down and lookup](sdk/lists.md#search-drill-down-and-lookup) | — |
| `DF0141` | `InvalidDrillDownPage` | `[Table(DrillDownPage = typeof(X))]` where `X` is not a `ListPage` of that same table | — |
| `DF0142` | `InvalidLookupPage` | `[Table(LookupPage = typeof(X))]` where `X` is not a `ListPage` of that same table | — |

`DF0143`–`DF0149` remain free. They come from the compiler and have no analyzer rule.

## Wizards and journals (`DF0220`–`DF0229`)

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0220` | `InvalidWizardState` | The state of a `WizardPage<T>` is not a virtual table (`[Table("…", Type = TableType.Virtual)]`) or has a `TableSource`: a wizard's state lives only in memory; see [Wizards](sdk/wizards-journals.md#wizards-wizardpaget) | — |
| `DF0221` | `InvalidWizard` | A wizard without steps, with two steps with the same caption, public or embedded, with page actions (`[PageAction]`) or with parts and FactBoxes | — |
| `DF0222` | `InvalidWizardStep` | A step without fields or text, a field in two steps, or a system or obsolete field in a step | — |
| `DF0223` | `InvalidWorksheetBatch` | `Batch<TBatch>(…)` of a journal on a field that is not part of the line key, without `[TableRelation<TBatch>]`, or with a batch table whose key has more than one field; see [Journals](sdk/wizards-journals.md#journals-worksheetpaget) | — |
| `DF0224` | `InvalidWorksheet` | A journal on a virtual table or a query, that opens a card (`CardPage`/`OpensCard`), with `PerUser` on a field that is not `[UserCode]`, or with a key field that nobody fills in (not the batch, not the user, not `[AutoIncrement]`, not an editable column) | — |

`DF0225`–`DF0229` remain free. They come from the compiler and have no analyzer rule.

## Computed fields (`DF0150`–`DF0159`)

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0150` | `MissingComputedDefinition` | A `[Computed]` without a definition in `IComputedFields<T>.Computed` (or the table does not implement the interface), a definition without `Sql`/`Value`/`ValueAsync`/`Batch`, a definition for a property without `[Computed]`, or the `Computed` method throws; see [Computed fields](sdk/computed-fields.md) | — |
| `DF0151` | `InvalidComputedField` | A computed field defined twice, or `[Computed]` together with `[Key]`, `[FlowFilterField]` or `[TableRelation]` | — |
| `DF0152` | `UntranslatableComputed` / `ComputedChecks.Untranslatable` | The `Sql` expression uses something that is not a table field or passes the whole row to a method (compiler), or EF Core does not translate it to SQL (package validation) | — |
| `DF0153` | `ComputedNotAllowedHere` | `Sql` on a virtual table, computed fields in a table extension, or a `Sql` expression that uses an in-memory computed field | — |
| `DF0154` | `MemoryComputedInQuery` | An in-memory computed field where SQL is needed: a list total or the source or a filter of a FlowField (compiler); filtering, sorting or querying by it (`ListQueryException` in the list, `PlatformException` in a query from code) | — |
| `DF0155` | `ComputedCycle` | `Sql` computed fields that depend on each other in a circle | — |
| `DF0156` | `InvalidComputedFieldsType` | `IComputedFields<T>` with a `T` that is not the table itself | — |

`DF0157`–`DF0159` remain free. An in-memory computed field that fails while reading a list is not an error: it keeps its
default value and the list warns once ("'...' could not be calculated..."); from `CalcFieldsAsync` the exception propagates.

## Relations with conditions and renaming (`DF0180`–`DF0189`)

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0180` | `InvalidRelationCondition` | A relation's `When` uses something other than stored fields of the row, constants and the allowed operators, or the relation's own field; see [Relations with conditions and filters](sdk/relations.md#relations-with-conditions-and-filters) | — |
| `DF0181` | `InvalidRelationFilter` | A relation's `Where` uses something other than stored fields of the row and of the related table, constants and the allowed operators | — |
| `DF0182` | `AmbiguousRelations` | Several relations on a field and more than one without `When` | — |
| `DF0183` | `InvalidConditionalRelation` | A relation without a foreign key (conditional, `LookupOnly()`, or to a field that is not unique) with `OnDelete` `Cascade` or `SetNull`; `OnDelete = None` on a foreign key; or a conditional relation on a key field | — |
| `DF0184` | `InvalidAllowRename` | `[Table(AllowRename = true)]` on a table that cannot be renamed: virtual, setup, with an auto-increment key or without `[Key]`; see [Renaming records](sdk/relations.md#renaming-records) | — |
| `DF0185` | `InvalidRelationDeclaration` | `ITableRelations<T>` whose `T` is not the table; a line for a property that is not a field or without `To<T>()`; a field with both `[TableRelation]` and a line in `Relations`; `Base<T>()` outside a table extension of `T`; or `Relations` throws | — |
| `DF0186` | `InvalidAddedRelation` | A table extension adds a branch to a field that is not `Extensible()`, or a branch without `When`; or an `Extensible()` field has a branch without `When` | — |
| `DF0187` | `UnindexedRelationTarget` | Warning in the package validation: the framework checks a relation against a field of the related table that no index starts with | — |

`DF0188`–`DF0189` remain free. A value that does not meet the active relation or its `Where` is a `FieldValidationException`
next to the field; deleting (or changing the value of) a row that a relation without a foreign key references, renaming
in a table that does not allow it, or to a key that already exists are `PlatformException` without a code.

## Declarative queries (`DF0270`–`DF0279`)

They appear when compiling the model (validating or installing the extension), except `DF0277`, which is a runtime error.
None has an analyzer rule. Guide in [Queries](queries.md).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0270` | `InvalidQueryRow` | The query has no `[Query("name")]` or the name is not snake_case; its `Build` throws; the row is used by another query, is in another assembly, or has a property without a public `set` or of a type that cannot be a column; a `QueryRow` no query uses | — |
| `DF0271` | `InvalidQueryDataItem` | No `From`, two `From`, more than 8 tables, or a table that is not installed, is virtual, a table extension or another query | — |
| `DF0272` | `InvalidQueryJoin` | A `Join` without `On` (except `Cross`), a `Cross` with `On`, or an `On` with fields that are not columns or of different types | — |
| `DF0273` | `InvalidQueryColumn` | A row property without a column or with two; a source that is not a column of its table (calculated, JSON, from a table extension); types that do not fit (`Sum` of something that is not a number, `Count` that is not `int`/`long`, a date part of something that is not a date); a column that can be empty (`Left` join or nullable field) in a non-nullable type | — |
| `DF0274` | `InvalidQueryFilter` | A fixed filter (`Where` of a table or a column) with filter syntax badly written for its field, on something that is not filtered in SQL, or a filter field that is not nullable or of a different type than the field it filters | — |
| `DF0275` | `InvalidQueryOrder` | `OrderBy` of something that is not a column, or a `Top` that is not positive | — |
| `DF0276` | `InvalidQueryPage` | A card, diagram, calendar, kanban or Gantt on a query row; or a list with a card, `DelayedInsert`, attachments, change log or public access | — |
| `DF0277` | `QueryIsReadOnly` | At runtime: adding, deleting or saving a query row (`IDataContext.Add/Remove`, `TableService`) | — |
| `DF0278` | `InvalidQueryDrillDown` | A `DrillDown` on something that is not a list, together with a card (`CardPage`/`OpensCard`), toward something that is not an installed list, without `Link`, or with fields that do not exist or do not fit | — |

`DF0279` remains free. Writing to a query through the API responds 405, without a code.

## Outgoing email (`DF0240`–`DF0249`)

`DF0240` appears when compiling the model; the rest, when enqueuing or sending (in the last error of the outbox email).
None has an analyzer rule. Guide in [Outgoing email](email.md).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0240` | `MetadataErrorCodes.InvalidEmailAccountField` | `[EmailAccountCode]` on a field that is not text | — |
| `DF0241` | `EmailErrors.NoAccount` | Enqueuing without a mailbox and without a default mailbox in the environment | — |
| `DF0242` | `EmailErrors.AccountNotAvailable` | Enqueuing in a mailbox that does not exist or is disabled | — |
| `DF0243` | `EmailErrors.InvalidAddress` | A recipient or `ReplyTo` that is not a valid address, or an email without recipients | — |
| `DF0244` | `EmailErrors.AttachmentsTooLarge` | The attachments of an email exceed `DotFoundry:Email:MaxAttachmentBytes` (25 MB) | — |
| `DF0245` | `EmailErrors.AccountMisconfigured` | When sending: the mailbox is missing the SMTP server or the Graph tenant, client or secret | — |
| `DF0246` | `EmailErrors.SecretUnreadable` | When sending: the password or secret cannot be decrypted (the Data Protection keys were lost); it must be entered again | — |
| `DF0247` | `EmailErrors.SendFailed` | When sending: the server rejected the email or did not respond; the text carries its response | — |

`DF0248` and `DF0249` remain free.

## Job queue (`DF0260`–`DF0269`)

`DF0260`–`DF0262` appear when compiling the model; `DF0263` and `DF0264`, when preparing, running or looking up an entry
(on the page, in `IJobQueue` or in the last error of the entry). None has an analyzer rule. Guide in
[Job queue](job-queue.md).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0260` | `MetadataErrorCodes.InvalidJobParameter` | A `[JobParameter]` with a name that does not start with a letter, with characters other than letters, digits, `_` and `-`, longer than 50, or duplicated | — |
| `DF0261` | `MetadataErrorCodes.InvalidJobRetry` | `[Job]` with `MaxAttempts` less than 1, or negative `RerunDelaySeconds` or `TimeoutMinutes` | — |
| `DF0262` | `MetadataErrorCodes.InvalidJobCategory` | `[Job(Category = …)]` that is not uppercase letters, digits and hyphens (up to 20) | — |
| `DF0263` | `JobQueueErrors.EntryNotRunnable` | The entry cannot be prepared or run: the job is not installed, the company is missing in a per-company job (or present in an environment-level one), a recurring entry without days or cron, an invalid cron or time zone, an empty required parameter, or the entry has already expired | — |
| `DF0264` | `JobQueueErrors.EntryNotFound` | `IJobQueue` with the id of an entry that does not exist | — |

`DF0265`–`DF0269` remain free.

## Dialogs and page triggers (`DF0200`–`DF0209`)

`DF0200`–`DF0203` appear when compiling the model; `DF0204`–`DF0206`, when asking the user (`PlatformException` with the
code in the message). None has an analyzer rule. Guide in [Dialogs and page triggers](dialogs-triggers.md).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0200` | `MetadataErrorCodes.InvalidPageTrigger` | `IOnOpenPage`, `IOnNewRecord<T>` or `IOnQueryClosePage<T>` on a FactBox, an API page, a diagram, a calendar, a kanban or a Gantt, or with a table other than the page's | — |
| `DF0201` | `MetadataErrorCodes.InvalidAssistEdit` | `.AssistEdit("M")` without a `void`/`Task M(T, PageContext)` in the class, on a page type that does not edit, or on a read-only, variable, calculated or auto-increment field | — |
| `DF0202` | `MetadataErrorCodes.InvalidPageState` | `[PageState]` that is static, without public `get` and `set`, that is also `[PageVariable]`, or outside a page class | — |
| `DF0203` | `MetadataErrorCodes.InvalidPageCondition` | `.Visible("M")` or `.Editable("M")` without a `bool M()` or `bool M(T)` in the class that places them | — |
| `DF0204` | `DialogErrors.NoUser` | A question is asked with no user present (the API, a job, a webhook, a test without answers); the message states the question | — |
| `DF0205` | `DialogErrors.AfterWrite` | A question is asked after writing to the database within the transaction | — |
| `DF0206` | `DialogErrors.NoAnswer` | The question went unanswered (`DotFoundry:Dialogs:Timeout`, 10 minutes) or the tab was closed: whatever was waiting for it is rolled back | — |

`DF0207`–`DF0209` remain free.

## Hardening (`DF0380`–`DF0389`)

Runtime errors that protect the platform from an extension or a client that gets out of hand
(`HardeningErrors`, `src/DotFoundry.Data/HardeningErrors.cs`). The code goes at the end of the message.

| Code | Constant | When |
| --- | --- | --- |
| `DF0380` | `SaveCascade` | The "after" subscribers of a save keep changing rows after 10 consecutive rounds: the transaction is rolled back |
| `DF0381` | `UnexpectedError` | An unexpected exception in extension code (action, trigger, page variable): the page stays open and the notice carries the id to look it up in the log |
| `DF0382` | `ConcurrentChange` | Another session changed the record while an action was modifying it |
| `DF0383` | `DatabaseError` | A database error in an action (constraint, type, timeout) that no rule translates |
| `DF0384` | `TooManyRows` | A bulk operation (deleting the selection or everything matching the filter) affects more than `TableService.MaxBulkRows` (10,000) rows |
| `DF0385` | `JobOverlap` | No longer raised (2026-12-03): with the [job queue](job-queue.md) an entry in process is not picked up again, so it does not overlap with itself |
| `DF0386` | `JobTimeout` | An extension job exceeded the maximum time of its entry (`[Job(TimeoutMinutes = …)]`, 60 by default) and was canceled |
| `DF0387` | `RateLimited` | An API client exceeded `DotFoundry:Api:RequestsPerMinute` (600): 429 with `Retry-After` |
| `DF0388` | `SnapshotFailed` | The database of a production environment could not be copied before updating an extension: the update is not done |

## Sign-in and public address (`DF0390`–`DF0399`)

`AuthenticationErrors` (`src/DotFoundry.Security/Services/SignInProtection.cs`; see [security.md](security.md)).

| Code | Constant | When |
| --- | --- | --- |
| `DF0390` | `TooManyAttempts` | Too many failed attempts from the same IP address (20 in 15 minutes): wait a few minutes |
| `DF0391` | `InvalidTwoFactorCode` | The two-step verification code (or the recovery code) is not correct |
| `DF0392` | `MustChangePassword` | The password was set by an administrator and must be changed before signing in |
| `DF0393` | `InvalidPublicUrl` | `DotFoundry:PublicUrl` is not an absolute http(s) address: the host does not start |
| `DF0394` | `ClientRevoked` | An API client's token is no longer valid: the client was deleted or its roles or environments changed after it was issued (403) |

## Instance email and account recovery (`DF0550`–`DF0559`)

`SystemEmailErrors` (`src/DotFoundry.Runtime/Email/SystemEmailService.cs`), `AccountRecoveryErrors`
(`src/DotFoundry.Security/Services/AccountRecovery.cs`), `PasskeyErrors` (`src/DotFoundry.Security/Services/AccountPasskeys.cs`) and `ApiCredentialErrors` (`src/DotFoundry.Security/Services/ApiClientService.cs`); see [Instance email](email.md#instance-email) and
[Forgotten passwords and welcome links](security.md#forgotten-passwords-and-welcome-links).

| Code | Constant | When |
| --- | --- | --- |
| `DF0550` | `NotConfigured` | A system email has to be sent (a reset link from a user card, a template test) and the instance has no enabled email account with a valid sender |
| `DF0551` | `InvalidTemplate` | Saving a system email template with an empty subject or body, or with a placeholder the template does not have |
| `DF0552` | `LinkInvalid` | A password reset or welcome link that was already used, expired, is incomplete or belongs to a blocked user |
| `DF0553` | `Throttled` | Too many "Forgot your password?" requests for the same address (5 an hour) or from the same IP address (20 an hour): ignored and logged; the screen answers as always |
| `DF0554` | `PasskeyErrors.Rejected` | A passkey could not be used: the browser request was cancelled, the passkey belongs to another site or account or is not registered, or the account is locked ([Passkeys](security.md#passkeys)) |
| `DF0555` | `PasskeyErrors.Limit` | Adding an eleventh passkey to an account, a passkey name longer than 100 characters, or using a passkey while passkeys are turned off in *Sign-in Settings* |
| `DF0556` | `ApiCredentialErrors.Inactive` | An API client used the secret of a credential that was revoked or has expired: the token request gets `invalid_client`, and a token it got earlier gets 403 ([Credentials and rotation](security.md#credentials-and-rotation)) |
| `DF0557` | `ApiCredentialErrors.Limit` | Adding an eleventh active credential to an API client, or one that lasts longer than the maximum in *Sign-in Settings* (two years by default) |
| `DF0558` | `SignInSettingsErrors.ProviderMfaMissing` | With an external provider and *Require a Second Factor at the Provider* on, the provider's token has no accepted `amr` value: the sign-in screen says so ([Sign-in settings](security.md#sign-in-settings)) |

## Instance branding (`DF0400`–`DF0409`)

`BrandingErrors` (`src/DotFoundry.Runtime/Branding/BrandingErrors.cs`): saving the Admin center *Branding* page; see
[ui.md](ui.md#branding-from-the-admin-center).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0400` | `InvalidBranding` | An icon that is not a Lucide icon, a color that is not `#rrggbb`, or a tab icon address that is neither a host file (`/…`) nor `https` |
| `DF0401` | `InvalidThemeVariables` | The theme variables cannot be read or contain something other than `--name: value` declarations in `:root` or `.dark` blocks with plain values (no other selectors, rules or `url(`) |

## Extension API allow-list (`DF0410`–`DF0419`)

`ExtensionSecurityErrors` (`src/DotFoundry.Runtime/Extensions/ExtensionSecurityErrors.cs`); see
[security](security.md#extension-api-allow-list). `DF0121` is also an analyzer warning in `DotFoundry.Sdk.Analyzers`: the
same allow-list, while writing the extension.

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0410` | `LibraryConsentRequired` | A library the package brings uses APIs outside the allow-list: the package waits in *Needs consent* until platform staff consent for that version (also a `dotnet dotfoundry check` warning) |
| `DF0411` | `InvalidAllowedApi` | An entry of `DotFoundry:Extensions:AllowedApis` is not `namespace:`, `type:` or `member:` followed by a name: the host does not start |
| `DF0412` | `UnrestrictedMode` | Startup warning: the instance runs with `DotFoundry:Extensions:Unrestricted`, so allow-list findings are only warnings |

## Organization quotas (`DF0420`–`DF0429`)

`QuotaErrors` (`src/DotFoundry.Runtime/Quotas/QuotaOptions.cs`); only with `DotFoundry:Quotas:Enabled`, see [quotas.md](quotas.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0420` | `EnvironmentLimit` | Creating or copying an environment beyond the production or sandbox environments of the organization's plan |
| `DF0421` | `ReadOnly` | Saving a new or changed record of an extension table, or uploading a file, in an organization over its storage after the grace period |
| `DF0422` | `TierNotAllowed` | An owner chooses a tier larger than their plan's largest |
| `DF0423` | `RateLimited` | An environment received more requests in a minute than its plan allows: 429 with `Retry-After` |
| `DF0424` | `Unknown` | The plan or tier does not exist |

## Debugging and symbol feed (`DF0430`–`DF0439`)

`SymbolFeedErrors` (`src/DotFoundry.Runtime/Extensions/Symbols/SymbolFeedErrors.cs`); see [debugging.md](debugging.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0430` | `MissingSymbols` | Warning in the validation report: an assembly of the package has no symbols (neither an embedded PDB nor a matching `.pdb`); the package is still valid |
| `DF0431` | `FeedNotAllowed` | The API client may not use the environment's symbol feed: none of its roles can open the Symbol packages page (403) |

`DebugErrors` (`src/DotFoundry.Runtime/Debugging/DebuggingOptions.cs`) and the tool (`CliErrors`):

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0432` | `NotAvailable` | Debugging is turned off on the instance (`DotFoundry:Debugging:Enabled`), or the debug session is not open in this process |
| `DF0433` | `NotAllowed` | The user cannot open Debug sessions, debugs other users, clients or jobs without Active sessions, is platform staff without the owner's consent, or asks for another user's debug header |
| `DF0434` | `DebugModeOff` | A debug session in a production environment that is not in debug mode |
| `DF0435` | `NotInstrumented` | Logged warning: an assembly of a package has no symbols or could not be instrumented; it runs but is not recorded |
| `DF0436` | `SnapshotNotYours` | Downloading the snapshot of a debug session someone else opened |
| `DF0437` | `HeaderIgnored` | Logged warning: a request carried a `DotFoundry-Debug` header that does not belong to its caller; it is not recorded |
| `DF0438` | `TooManySessions` | The environment already has `MaxSessionsPerEnvironment` open debug sessions |
| `DF0439` | `DebugFailed` | `dotnet dotfoundry debug`: the snapshot does not exist, cannot be read or has an unknown format |

## Container per environment (`DF0440`–`DF0449`)

`HostingErrors` (`src/DotFoundry.Runtime/Hosting/HostingOptions.cs`); see [hosting.md](hosting.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0440` | `NoProvider` | An environment is created in, or moved to, a container but `DotFoundry:Hosting:Provider` is not set |
| `DF0441` | `StartFailed` | The provider (Docker) could not inspect, create, start, stop or remove an environment's container; the message carries Docker's answer |
| `DF0442` | `NotReady` | An environment's container did not answer within `DotFoundry:Hosting:StartTimeout`: the request gets 503 with `Retry-After` |
| `DF0443` | `WorkerConfiguration` | A process started as an environment's container without `DotFoundry:Hosting:Database`, or its environment does not exist or is not active: it does not start |
| `DF0444` | `NoImage` | The Docker provider has neither a template container it can inspect nor `DotFoundry:Hosting:Docker:Image` |
| `DF0445` | `MoveNotAllowed` | Moving an environment by someone who is not platform staff, an environment that is not active, or to where it already runs |

## Live debugging (`DF0450`–`DF0459`)

`LiveDebugErrors` (`src/DotFoundry.Runtime/Debugging/DebuggingOptions.cs`); see [debugging.md](debugging.md#live-debugging-in-a-sandbox).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0450` | `NotSandbox` | A live debug session asked for, or a debugger attaching to one, outside a sandbox environment |
| `DF0451` | `TooManyStops` | Logged warning (and shown in the debugger): an execution did not stop because `LiveStopsPerEnvironment` or `LiveStopsPerInstance` executions are already stopped |
| `DF0452` | `AttachRejected` | A debugger could not attach: wrong environment, unknown or closed session, wrong token, a session that is not live, or another debugger already attached |

## Icons (`DF0480`–`DF0489`)

`MetadataErrorCodes` and the SDK analyzer (`IconAnalyzer`, `ExtensionIconsGenerator`); see [Icons](sdk/icons-personalization.md#icons).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0480` | `UnknownIcon` | An icon that is neither a built-in icon (`Icon`) nor an icon of the extension or of one it references (`ExtensionIcons`), or an extension icon on a wizard step, which only draws built-in icons | ✓ (constant values) |
| `DF0481` | `IconAsText` | Analyzer only, warning: a valid icon written as text (`Icon = "check"`) instead of its constant; the fix writes `Icon.Check` | ✓ |
| `DF0482` | `InvalidIconFile` | An `Icons/*.svg` file whose name is not lowercase words joined by hyphens, icons in a project without `[assembly: Extension]`, or a file that is not usable SVG: not XML, a DTD, a root that is not `<svg>`, an invalid `viewBox`, larger than 64 KB or with nothing left to draw once sanitized | ✓ (file names) |

## Metadata tables (`DF0490`–`DF0499`)

`MetadataErrorCodes` (`src/DotFoundry.Metadata/MetadataErrors.cs`); see [Metadata tables](sdk/virtual-tables.md#metadata-tables).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0490` | `VirtualTableNotQueryable` | At runtime: `IDataContext.Query<T>()` over a virtual table that is not a metadata table (its rows only come from its `TableSource`, through its page) |

## File stores (`DF0510`–`DF0519`)

`FileStoreErrors` (`src/DotFoundry.Runtime/Storage/FileStoreErrors.cs`) at runtime and `MetadataErrorCodes` for
`DF0515`; see [File storage](file-storage.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0510` | `Unavailable` | A file's store, or the one being chosen, is not installed in the environment (its extension was removed) or cannot run in this process |
| `DF0511` | `InvalidSettings` | A store's settings are missing, a value does not fit its type, or the store does not answer with them (*Test connection*, choosing it) |
| `DF0512` | `InUse` | Uninstalling or updating an extension would remove a store that the environment uses or that still holds files |
| `DF0513` | `MigrationRunning` | Changing the store of an environment whose previous file migration is still pending or running |
| `DF0514` | `VerificationFailed` | During a migration, a file does not match the size and SHA-256 of its row, before or after copying it; it stays where it is |
| `DF0515` | `InvalidFileStore` | Compiler: a `FileStoreHandler<TSettings>` whose settings type has no public parameterless constructor or a property that is not `string`, `bool`, `int`, `long` or `decimal` |
| `DF0516` | `InvalidPrivateAddress` | A private network allow-list entry that is not an IP address, a CIDR range or a host name, or that includes loopback or link-local addresses |
| `DF0517` | `NotHere` | Copying an environment whose files are in an extension store that only runs where the environment is loaded |

## Developer publish (`DF0520`–`DF0529`)

`DF0520` and `DF0521` are the instance's (`DeveloperPublishErrors`, `src/DotFoundry.Runtime/Extensions/Development`);
`DF0522`–`DF0524` are `dotnet dotfoundry` errors (`CliErrors`), shown as `error DF0522: …` with exit code 1. See
[Publishing to a sandbox from the editor](developer-publish.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0520` | `NotSandbox` | Publishing from the command line, its approval screen or a developer token for an environment that is not a sandbox |
| `DF0521` | `TokenRejected` | A developer token that is unknown, expired, revoked, for another environment, or whose owner is locked or no longer a platform administrator; or a browser sign-in code that is unknown, expired, already used or does not match its PKCE verifier |
| `DF0522` | `PublishFailed` | `dotnet dotfoundry publish`: no target, a wrong `dotfoundry.json`, `dotnet pack` failed, the instance cannot be reached or refuses, or publishing was not allowed in the browser |
| `DF0523` | `PackageRejected` | `dotnet dotfoundry publish`: the check found errors (nothing is uploaded), or the sandbox did not install the package (validation errors, failed install, or libraries waiting for consent) |
| `DF0524` | `InvalidTarget` | `dotnet dotfoundry new`: `--dev-url` is not an http(s) address or `--dev-environment` is not `organization/environment` |

## Transactional resilience (`DF0530`–`DF0539`)

Runtime codes (`ResilienceErrors`, `src/DotFoundry.Runtime`). See [the API](sdk/api-pages.md#busy-database-and-repeated-requests)
and [the job queue](job-queue.md#attempts-timeout-and-categories).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0530` | `Transient` | A lock held by another session for longer than the lock timeout, a deadlock, a serialization failure or a statement timeout: nothing was saved and the same work may succeed if repeated. The API answers 503 with `Retry-After` |
| `DF0531` | `JobRetried` | In the server log: a job run hit a transient failure before committing anything and runs again without using an attempt |
| `DF0532` | `IdempotencyMismatch` | An `Idempotency-Key` sent again with another method, address or body (422) |
| `DF0533` | `IdempotencyTooLarge` | A repeated `Idempotency-Key` whose first response was larger than 1 MB and was not kept (409): the request was done; read the result with `GET` |
| `DF0534` | `IdempotencyInvalid` | An `Idempotency-Key` that is empty, longer than 255 characters or not printable ASCII (400) |

## Validation rules (`DF0540`–`DF0549`)

Compiler codes (`MetadataErrorCodes`). See [Validation rules](sdk/validations.md).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0540` | `InvalidValidations` | A rule or reaction in `Validations` names something that is not a stored, non-system field of the table, `Base<T>()` names a table the extension does not extend or is used on a page, or `Validations` throws | — |
| `DF0541` | `PageContextInTableValidations` | A table's rule or reaction uses the `PageContext` overloads of `MustAsync` or `OnChange`, which only exist on a page | — |
| `DF0542` | `EmptyValidationRule` | `RuleFor(...)` without any check | — |
| `DF0543` | `PageValidationsNotEditable` | `IPageValidations<T>` on a page whose fields cannot be edited (only cards, lists, list parts and worksheets can have it) | — |

`DF0544`–`DF0549` remain free. A broken rule at runtime is a `FieldValidationException` on a field change and a
`CollectedErrorsException` (`DF0560`) on save, with the rule's message.

## Protected execution (`DF0600`–`DF0609`)

`DF0600` comes from the compiler (catalog above). Runtime codes (`ProtectedExecutionErrors`, `src/DotFoundry.Data`). See
[Errors and protected work](sdk/protected-work-errors.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0601` | `CommitInProtectedWork` | `CommitAsync` inside protected work (`TryRunAsync` or an isolated subscriber): the block could no longer be undone if it failed |
| `DF0602` | `CommitNotAllowed` | `CommitAsync` inside an action with `NoCommit = true`, its subscribers or whatever they call |
| `DF0603` | `IsolatedSubscriberFailed` | In the server log, as a warning: an isolated subscriber failed and what it did was undone; the save or the action went on. The entry names the subscriber, its extension and the error |

## Collected errors (`DF0560`–`DF0569`)

`DF0560` and `DF0561` are in `UserErrorCodes` (`DotFoundry.Sdk`), `DF0562` in `DotFoundryTestErrors`
(`DotFoundry.Testing`). See [Errors and protected work](sdk/protected-work-errors.md#collecting-errors-instead-of-stopping).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0560` | `Collected` | A run that collects errors ended with more than one: nothing was saved; the message says how many and quotes the first one, and the side panel (or the API's `details`) lists them all |
| `DF0561` | `ActionUnavailable` | An error's button can no longer run: the fix's extension is not installed or was updated since the error, or the page it opens is not installed |
| `DF0562` | `ActionDidNotFail` | Test kit: `InvokeFailingAsync` ran an action that succeeded |

## Notifications (`DF0570`–`DF0579`)

Runtime codes in `NotificationErrors` (`DotFoundry.Sdk`), thrown as `PlatformException`. See
[Notifications](sdk/notifications.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0570` | `ActionUnavailable` | A notice's button can no longer run: the handler's extension or the page it opens is not installed |
| `DF0571` | `UnknownUser` | `INotifications.SendAsync` to a user code that does not exist |
| `DF0572` | `TooLong` | A user notification whose message is longer than 500 characters or whose detail is longer than 2,000 |
| `DF0573` | `InvalidPage` | A user notification that opens a page that is not installed, a card without a saved record, or a list with a filter on a field its table does not have |

## Field help and lookups (`DF0580`–`DF0589`)

`DF0580` comes from the analyzer only (`MetadataErrorCodes.MissingToolTip`); `DF0581`–`DF0584` are in `DialogErrors`
(`DotFoundry.Sdk`), thrown as `PlatformException` by a lookup or a modal card. See
[Picking rows and opening a card from code](dialogs-triggers.md#picking-rows-and-opening-a-card-from-code).

| Code | Constant | When it fires | Analyzer |
| --- | --- | --- | --- |
| `DF0580` | `MissingToolTip` | Analyzer only, information: a table field without `[ToolTip]`; it never fails a build | ✓ |
| `DF0581` | `InvalidDialogPage` | `LookupAsync`, `LookupManyAsync` or `RunModalAsync` with a page that is not installed in the environment or is not over a stored table, or a table without a list | — |
| `DF0582` | `UnknownLookupField` | A lookup filter names a field the page's table does not have | — |
| `DF0583` | `UnsavedModalRecord` | `RunModalAsync` with a record that is new or has unsaved changes | — |
| `DF0584` | `DialogPageDenied` | The user is not allowed to open the page of a lookup or a modal card | — |

## Breaking changes (`DF0590`–`DF0599`)

`CompatibilityErrors` (`src/DotFoundry.Metadata`). `dotnet dotfoundry check` writes them as errors, or as warnings when the
major version goes up; package validation lists them as `WARN` when it updates an installed version. See
[Breaking changes between versions](sdk/breaking-changes.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0590` | `DataChange` | A table or stored field of the previous version disappears, changes its type (other than a growing integer), gets shorter, stops accepting no value, becomes required or calculated; the primary key or `DataPerCompany` change; or it goes to `[Obsoleted(Removed)]` without having been `Pending` in the previous version. Always an error |
| `DF0591` | `EnumValueRemoved` | A value of the extension's own enum disappears without having been `[Obsoleted]`, or changes its ordinal (always an error) |
| `DF0592` | `EventChanged` | An integration event disappears, or one of its properties disappears or changes its type |
| `DF0593` | `PageChanged` | A page disappears, or one of its named elements, group fields, columns or actions |
| `DF0594` | `ApiChanged` | An API page disappears, or one of its properties or actions; a property changes its type or becomes read-only; insert, modify or delete is turned off |
| `DF0595` | `PublicApiChanged` | A public type or member (protected, if the type can be derived from) disappears or changes its signature |
| `DF0596` | `VersionTooLow` | There are `DF0591`–`DF0595` changes and the major version does not go up (the minor one before 1.0) |
| `DF0597` | `BaselineUnavailable` | `check` cannot read the source, download the previous version or compile it with this platform: a warning, or an error with `--baseline` |

## Telemetry (`DF0610`–`DF0619`)

`DF0610` comes from the compiler (catalog above). Runtime codes in `TelemetryErrors` (`src/DotFoundry.Runtime`). See
[Telemetry](telemetry.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0611` | `InvalidEventId` | `ITelemetry<T>.LogEvent` with an id that is empty, longer than 64 characters, has characters other than letters, digits, `-`, `_` and `.`, or starts with `DFT` (the platform's signals). Thrown as `ArgumentException`: a programming error |
| `DF0612` | `InvalidDimension` | `LogEvent` with more than 30 dimensions, or a dimension name that does not start with a letter, has characters other than letters, digits, `_` and `.`, is longer than 64 characters or starts with `dotfoundry.` |
| `DF0613` | `PublisherNotAllowed` | In the server log, once per process and extension: the extension declares a publisher endpoint that platform staff have not allowed in the Admin center, so nothing is sent there |

## MCP server (`DF0620`–`DF0629`)

Runtime codes in `McpErrors` (`src/DotFoundry.Runtime`). See [MCP server](mcp.md). Except `DF0620`, they come back as the
tool's result (`isError: true`), so that the agent reads them and corrects the call.

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0620` | `UnknownTool` | `tools/call` names a tool the server does not have: a JSON-RPC error (`-32602`), not a tool result |
| `DF0621` | `InvalidArguments` | An argument that the tool does not take, a missing `id` or `record`, an `id` that is not a uuid, or an argument of the wrong type (a negative `top`, an object that is not one) |
| `DF0622` | `CompanyRequired` | The environment has several companies (or none) and the call has no `company` |
| `DF0623` | `UnknownCompany` | `company` is neither the name, the display name nor the id of a company of the environment; the message lists them |

## Security hardening (`DF0630`–`DF0639`)

Runtime codes in `SecurityHardeningErrors` (`src/DotFoundry.Runtime/Security`). See [Security](security.md),
[Publishing to a sandbox from the editor](developer-publish.md) and [Container per environment](hosting.md).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0630` | `SecurityReplaced` | At startup: a registration after `AddDotFoundrySecurity` replaced the current user, the permissions, the page action authorizer or the Admin center access with something else; the host does not start |
| `DF0631` | `CredentialAttemptsExceeded` | More than 50 rejected credentials (a 401 on any request with credentials, or a refused `/connect/token`) from one address in 15 minutes: 429 with `Retry-After` until the window passes |
| `DF0632` | `DeveloperProofRejected` | A request with a developer token has no valid `DotFoundry-Proof`: missing, too old or from the future, already used, or not signed by the key the token was issued to; 401 |
| `DF0633` | `SandboxNotIsolated` | Publishing from the command line to a sandbox that runs inside the main instance while isolated sandboxes are required (the default when the instance starts environment containers); 403 |
| `DF0634` | `WorkerNetworkUnsafe` | An environment container would join a network that reaches the Docker API (the configured one, or every network of the main instance); it is not started |
| `DF0635` | `EmbedLinkUsed` | In the server log: an embedded page link was opened again; the second opening shows nothing |
| `DF0636` | `DefaultProxyNetworks` | In the server log at startup in production: forwarded headers are trusted from every private network because `DotFoundry:Proxy:KnownNetworks` is not set |

## Temporary tables, progress windows and shortcuts (`DF0640`–`DF0649`)

`DF0640` and `DF0641` come from the compiler (catalog above). `DF0642` and `DF0643` are in `TemporaryTableErrors` and
`DF0644` in `DialogErrors` (`DotFoundry.Sdk`), thrown as `PlatformException`. See [Temporary tables](sdk/temporary-tables.md),
[Progress windows](sdk/progress-windows.md) and [Keyboard shortcuts](sdk/actions.md#keyboard-shortcuts).

| Code | Constant | When it fires |
| --- | --- | --- |
| `DF0642` | `DuplicateKey` | A row added to a temporary table (`Add`, `AddRange`, `CopyFromAsync`) with a key that is already there |
| `DF0643` | `RowNotFound` | `Get` on a temporary table with a key that is not there |
| `DF0644` | `ProgressCancelled` | The user pressed *Cancel* on a progress window and the code updated it or called `ThrowIfCancelled`; the work is rolled back |

## Active sessions (`DF0660`–`DF0669`)

They come from closing sessions in [Active sessions](environments.md#active-sessions). The constants are in
`src/DotFoundry.Runtime/Debugging/SessionControl.cs` (`SessionErrors`). The code goes at the end of the message.

| Code | Constant | When |
| --- | --- | --- |
| `DF0660` | `Closed` | Someone closed the session while it was working: a page action, an API call (403, `SessionClosed`) or a job run. What it had not committed is discarded |
| `DF0661` | `OwnSession` | Someone tries to close the session they are using |

## Adding a code

1. Add the constant to `MetadataErrorCodes` with its `<summary>` and use it in `MetadataCompiler`.
2. If the error can be detected while writing code, add the rule in `DotFoundry.Sdk.Analyzers` and in
   `AnalyzerReleases.Unshipped.md`, with the same code.
3. Add the row to the table above and, if you open a range, to the ranges table.
4. Cover the error with a test in `tests/DotFoundry.Tests` (`MetadataCompilerTests` or the one for the area; `AnalyzerTests` for the
   analyzer).

## Other runtime errors

They carry no `DF` code, but they are worth knowing:

| Exception | Where | What it means |
| --- | --- | --- |
| `MetadataException` | `MetadataCompiler` | List of `DF` errors |
| `DestructiveSchemaChangeException` | `SchemaSynchronizer` | A destructive schema change without `[Obsoleted]` ([data.md](data.md#schema-synchronization)) |
| `FieldValidationException` | Hooks, `TableService` | A value rejected in a field; the UI shows it next to the field |
| `PlatformException` | Business code, `TableService` | Business error that rolls back the transaction and is shown on the page |
| `PermissionDeniedException` | `IPermissions`, `TableService` | An RBAC permission is missing |
| `DbUpdateConcurrencyException` | `TableService.SaveAsync` | Another session changed the row (`xmin`) |
| `PlatformException` "…is being updated in a transaction done by another session" | `TableService`, `UserErrors` | Another session has held the row locked longer than the maximum wait (`55P03`) or there is a deadlock (`40P01`) |
| `PlatformException` "You cannot commit…" | `IDataContext.CommitAsync` | Committing inside a save, a field validation or a shared API transaction |
| `PartlyCommittedException` | `PageActionRunner` | The action failed after a `CommitAsync`: what was committed stays and the page reloads |

## Extension galleries (`DF0370`–`DF0379`)

They are not produced by the compiler: they appear when configuring a gallery in the Admin center, when reading it or when
installing from it (`PackageFeedErrors`, `PackageFeedException`; see [galleries.md](galleries.md)). The code goes at the end of the message.

| Code | Constant | When |
| --- | --- | --- |
| `DF0370` | `NotNuGetV3` | The address is not a NuGet v3 service index: it does not return JSON, lacks the registration or download resource, or has no search and is asked to list |
| `DF0371` | `Unreachable` | The gallery does not respond, takes longer than `Timeout`, returns an error, or its name resolves to a private network without `AllowPrivateNetworks` |
| `DF0372` | `Unauthorized` | The gallery asks for credentials it does not have or rejects the stored ones (401 or 403): expired token or no permission to read packages |
| `DF0373` | `PackageNotFound` | The package or the version is not in the gallery |
| `DF0374` | `IncompatibleSdk` | The package does not depend on `DotFoundry.Sdk` (it is not an extension), is not built for `net10.0`, or requires an SDK version this platform does not have |
| `DF0375` | `FeedNotAvailable` | The gallery does not exist, is disabled or belongs to another organization |
| `DF0376` | `InvalidFeed` | The gallery data is invalid: name, address (not `https`, private network, with credentials inside) or an organization that does not exist |
| `DF0377` | `SecretUnreadable` | The stored password cannot be decrypted (the Data Protection keys changed): it must be entered again |
