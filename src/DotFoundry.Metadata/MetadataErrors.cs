namespace DotFoundry.Metadata;

/// <summary>A problem in an object's declaration. The code matches the Roslyn analyzer's.</summary>
public sealed record MetadataError(string Code, string Message, string? Object = null)
{
    public override string ToString() => Object is null ? $"{Code}: {Message}" : $"{Code} ({Object}): {Message}";
}

public sealed class MetadataException(IReadOnlyList<MetadataError> errors)
    : Exception($"The metadata has {errors.Count} error(s):{Environment.NewLine}{string.Join(Environment.NewLine, errors)}")
{
    public IReadOnlyList<MetadataError> Errors { get; } = errors;
}

/// <summary>Codes shared by the metadata compiler and the analyzer.</summary>
public static class MetadataErrorCodes
{
    public const string InvalidId = "DF0003";
    public const string DuplicateTableId = "DF0004";
    public const string DuplicateFieldId = "DF0005";
    public const string DuplicateTypeName = "DF0006";
    public const string PageWithoutTable = "DF0007";
    public const string AssemblyWithoutExtension = "DF0008";
    public const string TableWithoutKey = "DF0009";
    public const string UnsupportedFieldType = "DF0010";
    public const string InvalidAction = "DF0011";
    public const string ExtendsUnknownPage = "DF0012";
    public const string InvalidRelation = "DF0013";
    public const string InvalidFlowField = "DF0014";
    public const string WidgetWithoutTable = "DF0015";
    public const string RoleCenterWithoutWidget = "DF0016";
    public const string InvalidPagePart = "DF0020";
    public const string InvalidPartLink = "DF0021";
    // Page layout as a tree of named elements: DF0022–DF0028.
    /// <summary>Two page elements with the same name, or one named like a zone.</summary>
    public const string DuplicateElementName = "DF0022";
    /// <summary>An anchor (<c>AddAfter</c>, <c>AddBefore</c>, <c>AddFirst</c>, <c>AddLast</c>, <c>Move</c>, <c>Modify</c>) that does not exist on the page.</summary>
    public const string UnknownElementAnchor = "DF0023";
    /// <summary>An element where it does not fit: a field outside a group, the table outside a list, a group in a side pane…</summary>
    public const string ElementNotAllowed = "DF0024";
    /// <summary><c>Span</c> outside 1–12, or on an element that is not inside a row.</summary>
    public const string InvalidElementSpan = "DF0025";
    /// <summary><c>FromPart</c> pointing to a part that does not exist, is not a list or is the element itself, or with links that are not that part's.</summary>
    public const string InvalidFromPart = "DF0026";
    /// <summary>A <c>Move</c> without a place, of the same element twice, next to or into itself, or of a field between a group and the list's columns.</summary>
    public const string InvalidElementMove = "DF0027";
    /// <summary>A <c>Modify</c> that sets a field option (<c>ReadOnly</c>, <c>Importance</c>, <c>Width</c>, <c>Help</c>, <c>ToolTip</c>) on something that is not a field.</summary>
    public const string InvalidElementModification = "DF0028";
    /// <summary>A table without DataPerCompany relates to the key of a per-company table (whose key includes the company).</summary>
    public const string RelationAcrossCompanies = "DF0030";
    /// <summary>The control requested with <c>Control(...)</c> does not support the field's .NET type.</summary>
    public const string InvalidControl = "DF0040";
    /// <summary>The control options (Range, Mask, Style) are inconsistent with the field or the control.</summary>
    public const string InvalidControlOptions = "DF0041";

    // Extensibility: DF0050+.
    /// <summary>An invalid table extension: the table does not exist, it has [Key], repeats a field or clashes with another extension.</summary>
    public const string InvalidTableExtension = "DF0050";
    /// <summary>A page extension places a field that is not in the table or its extensions, or next to one the page does not show.</summary>
    public const string InvalidPageExtension = "DF0051";
    /// <summary>An event subscriber with an invalid signature or target.</summary>
    public const string InvalidEventSubscriber = "DF0052";

    /// <summary>An action subscriber on a page or action that does not exist, or with a parameter that cannot be supplied.</summary>
    public const string InvalidActionSubscriber = "DF0190";

    /// <summary>
    /// <c>Isolated = true</c> on a subscriber of an event where throwing is how it rejects: a "before" table or action event
    /// or <c>OnBeforeValidate</c>.
    /// </summary>
    public const string InvalidIsolatedSubscriber = "DF0600";

    /// <summary>
    /// A page trigger (<c>IOnOpenPage</c>, <c>IOnNewRecord&lt;T&gt;</c>, <c>IOnQueryClosePage&lt;T&gt;</c>) for a table other
    /// than the page's, or on a page kind that does not support it (FactBox, API, diagram, calendar, kanban, Gantt).
    /// </summary>
    public const string InvalidPageTrigger = "DF0200";
    /// <summary>An <c>AssistEdit</c> whose method does not exist or does not match, or on a read-only, variable or calculated field.</summary>
    public const string InvalidAssistEdit = "DF0201";
    /// <summary>A <c>[PageState]</c> without public get and set, static, also <c>[PageVariable]</c>, or outside a page.</summary>
    public const string InvalidPageState = "DF0202";
    /// <summary>A <c>Visible("Method")</c> or <c>Editable("Method")</c> whose method does not exist or is neither <c>bool M()</c> nor <c>bool M(T)</c>.</summary>
    public const string InvalidPageCondition = "DF0203";

    // Wizards and worksheets: DF0220–DF0229.
    /// <summary>The wizard state is not a virtual table without a source (<c>TableSource</c>).</summary>
    public const string InvalidWizardState = "DF0220";
    /// <summary>A wizard without steps, with two steps with the same caption, public, or with actions, parts or FactBoxes.</summary>
    public const string InvalidWizard = "DF0221";
    /// <summary>A step without fields or text, or a field that is repeated in the wizard, a system field or obsolete.</summary>
    public const string InvalidWizardStep = "DF0222";
    /// <summary><c>Batch</c> on a field outside the line's key, without <c>[TableRelation]</c> to the batch table, or with a composite batch key.</summary>
    public const string InvalidWorksheetBatch = "DF0223";
    /// <summary>A worksheet whose key cannot be filled, with <c>PerUser</c> on a field without <c>[UserCode]</c>, with a card page or on a virtual table.</summary>
    public const string InvalidWorksheet = "DF0224";

    // Search, drill-down and lookup with the full list: DF0140–DF0149.
    /// <summary><c>SearchIn</c> with a field the search box cannot search (calculated, <c>[Media]</c>, JSON, variable or from another table).</summary>
    public const string InvalidSearchField = "DF0140";
    /// <summary><c>[Table(DrillDownPage = …)]</c> that is not a list (<c>ListPage</c>) of that table.</summary>
    public const string InvalidDrillDownPage = "DF0141";
    /// <summary><c>[Table(LookupPage = …)]</c> that is not a list (<c>ListPage</c>) of that table.</summary>
    public const string InvalidLookupPage = "DF0142";
    /// <summary>More than one install step per extension, or one that cannot be constructed.</summary>
    public const string InvalidLifecycle = "DF0053";
    /// <summary>A job without [Job], with a duplicate name or an invalid cron expression.</summary>
    public const string InvalidJob = "DF0054";
    /// <summary>A permission set without [PermissionSet], with a duplicate code or on objects that do not exist.</summary>
    public const string InvalidPermissionSet = "DF0055";

    // Diagrams: DF0060+.
    /// <summary>An invalid diagram: no title, no unique key field, or a field that is not in the table.</summary>
    public const string InvalidDiagram = "DF0060";
    /// <summary>The diagram links point to a table that does not exist or to fields whose type differs from the node's key field.</summary>
    public const string InvalidDiagramLink = "DF0061";

    // Delayed insert and auto-increment fields: DF0070+.
    /// <summary>An <c>[AutoIncrement]</c> outside the primary key, on a type other than <c>int</c>, or repeated in the same table.</summary>
    public const string InvalidAutoIncrement = "DF0070";
    /// <summary>A <c>[Page(DelayedInsert = true)]</c> on a page that is neither a list nor a card, or on a list whose key cannot be filled.</summary>
    public const string InvalidDelayedInsert = "DF0071";

    // Platform: DF0080+.
    /// <summary>A setup table (<c>SetupTable</c>) that declares its own key: the key is always <c>PrimaryKey</c>.</summary>
    public const string InvalidSetupTable = "DF0080";
    /// <summary>A <c>[NumberSeries]</c> outside a text key field, or pointing to something that is not a text field of a setup table.</summary>
    public const string InvalidNumberSeries = "DF0081";
    /// <summary>
    /// A filter whose syntax cannot be parsed for its field (<c>MatchesFilter(…)</c> in a FlowField, a widget, a diagram or a list
    /// view), or a FlowFilter field that is declared incorrectly or placed as a list column or card field.
    /// </summary>
    public const string InvalidFilter = "DF0082";

    /// <summary>
    /// An action's <c>Enabled</c>/<c>Visible</c> condition that is not a public <c>bool M(TEntity)</c> method of the same class.
    /// </summary>
    public const string InvalidActionCondition = "DF0083";

    /// <summary>
    /// An invalid page variable: without <c>[PageVariable]</c>, of an unsupported type, named like a table field, in the
    /// filter pane, from another page, or a page that shows it without computing it (<c>IAfterGetRecord</c>).
    /// </summary>
    public const string InvalidPageVariable = "DF0084";

    /// <summary>A <c>[Media]</c> on a field that is not <c>Guid?</c>, or that is also a key, calculated, FlowFilter or relation.</summary>
    public const string InvalidMedia = "DF0085";

    /// <summary>
    /// An invalid API page: incomplete <c>[ApiPage]</c>, names that are not camelCase, duplicate or missing fields, a duplicate
    /// entity set in the same version, parts that are not API pages of the same version or have inconsistent links, or a
    /// <c>[ServiceEnabled]</c> on an action that does not act on a row.
    /// </summary>
    public const string InvalidApiPage = "DF0086";

    /// <summary>A <c>[UserCode]</c> on a field that is not text, or combined with <c>[TableRelation]</c>.</summary>
    public const string InvalidUserCode = "DF0087";

    /// <summary>
    /// A public page (<c>[Page(Access = PageAccess.Public)]</c>) that is neither a card nor a list, or has actions, parts,
    /// FactBoxes or attachments; a public list that is editable or has a card page. See docs/sdk/public-embedded-pages.md.
    /// </summary>
    public const string InvalidPublicPage = "DF0088";

    /// <summary>
    /// A calendar page (<c>CalendarPage&lt;T&gt;</c>) whose start, end, duration, title, color or resource is not a field of
    /// the table or has the wrong type. See docs/sdk/diagrams-planning.md.
    /// </summary>
    public const string InvalidCalendar = "DF0089";

    /// <summary>A kanban page whose column is neither an enum nor a relation, whose order is not an integer, or with fields outside the table.</summary>
    public const string InvalidKanban = "DF0090";

    /// <summary>A Gantt page with dates of different types, non-numeric progress, no key for the parent or dependencies, or links of another type.</summary>
    public const string InvalidGantt = "DF0091";

    /// <summary>
    /// Analyzer only: a user-facing error (<c>PlatformException</c> and derived types) whose message is a literal instead of
    /// going through <c>Translations.T</c>. A warning, not an error. See docs/languages.md.
    /// </summary>
    public const string UntranslatedMessage = "DF0092";

    /// <summary>
    /// A virtual table (<c>[Table(…, Type = TableType.Virtual)]</c>) using something that needs a PostgreSQL table: calculated
    /// or FlowFilter fields, <c>[Media]</c>, auto-increment, number series, table extensions, attachments, or used by an API
    /// page, a diagram, a calendar, a kanban, a Gantt or a widget. See docs/sdk/virtual-tables.md.
    /// </summary>
    public const string InvalidVirtualTable = "DF0100";

    /// <summary>An action with more than one <c>ActionFile</c>, a non-positive maximum size, or <c>Accept</c>/<c>MaxFileSize</c> without receiving a file.</summary>
    public const string InvalidActionFile = "DF0101";

    /// <summary>
    /// An invalid secondary key (<c>[Index]</c> or <c>[Unique]</c>): no fields, a field that is not a column of the table itself
    /// (calculated, FlowFilter, a system field other than SystemId, one from another extension) or repeated, the same index
    /// twice, or on a virtual table. See docs/data.md, "Secondary keys".
    /// </summary>
    public const string InvalidIndex = "DF0110";

    /// <summary>
    /// An invalid <c>OpensCard</c>: on a page that is not a list, combined with <c>CardPage</c>, pointing to something that is
    /// not an installed card, or with a field outside the table or not of the card key's type. See docs/sdk/pages.md.
    /// </summary>
    public const string InvalidOpensCard = "DF0111";

    /// <summary>
    /// Invalid action options: the parameter is a row of a non-virtual table (or of a table extension), or the action takes
    /// more than one options parameter. Options are a virtual table without a source (never stored).
    /// See docs/sdk/actions.md, "Actions that ask for data".
    /// </summary>
    public const string InvalidActionOptions = "DF0112";

    /// <summary>
    /// A JSON field (<c>JsonDocument</c>, <c>jsonb</c> column) used as a key, relation, calculated, FlowFilter, unique or in a
    /// secondary key: a document is not compared as a whole; filter by its keys (<c>Field/key</c>). See docs/data.md.
    /// </summary>
    public const string InvalidJsonField = "DF0113";

    /// <summary>
    /// <c>[IndirectPermission]</c> on a type that is not an installed table, or without any permission. See
    /// docs/security.md, "Permissions in code".
    /// </summary>
    public const string InvalidIndirectPermission = "DF0124";

    /// <summary>
    /// <c>[MaxLength]</c> on a non-text field or with a non-positive length. See docs/data.md, "Field properties".
    /// </summary>
    public const string InvalidMaxLength = "DF0130";

    /// <summary>
    /// <c>[MinValue]</c>/<c>[MaxValue]</c> on a field that is neither numeric nor a date, with a value that does not fit its
    /// type, or with the minimum greater than the maximum. See docs/data.md, "Field properties".
    /// </summary>
    public const string InvalidValueLimit = "DF0131";

    /// <summary><c>[DecimalPlaces]</c> outside <c>decimal</c>/<c>double</c>, with the minimum greater than the maximum, or with more than 18 decimals.</summary>
    public const string InvalidDecimalPlaces = "DF0132";

    /// <summary><c>[NotBlank]</c> on a non-text field (or a calculated or FlowFilter one), or <c>[BlankZero]</c> on a non-numeric one.</summary>
    public const string InvalidFieldRule = "DF0133";

    /// <summary>A field's <c>Range</c> on a page falls outside the table's <c>[MinValue]</c>/<c>[MaxValue]</c>.</summary>
    public const string PageRangeOutsideTable = "DF0134";

    /// <summary>
    /// A report without <c>[Report("name")]</c>, with an invalid name or one repeated in the environment, without a
    /// parameterless constructor, or whose <c>Dataset</c>/<c>Pdf</c>/<c>Excel</c> fails when declared. See docs/reports.md.
    /// </summary>
    public const string InvalidReport = "DF0250";

    /// <summary>
    /// A report dataset item on something that is not an installed table, a repeated table, a parent link that is not
    /// equalities between columns of the same type, a non-positive <c>Take</c>, or an empty dataset.
    /// </summary>
    public const string InvalidReportDataItem = "DF0251";

    /// <summary>
    /// A PDF or Excel layout that uses a table not in the dataset (or not at that position), a column not in the item, a total
    /// over something that is not a number, an image that is not <c>[Media]</c>, an empty body, or an invalid sheet name.
    /// </summary>
    public const string InvalidReportLayout = "DF0252";

    /// <summary>A report computed column without a name, with a duplicate name or a field's name, or of a type that cannot be rendered or exported.</summary>
    public const string InvalidReportCompute = "DF0253";

    /// <summary>An item's <c>RequestFilters</c>, <c>OrderBy</c> or <c>Columns</c> with something that is not a filterable, sortable or displayable field of its table.</summary>
    public const string InvalidReportField = "DF0254";

    /// <summary>The report options are neither a virtual table (that is not a table extension) nor <c>NoReportOptions</c>.</summary>
    public const string InvalidReportOptions = "DF0255";

    /// <summary><c>[PageReport]</c> with something that is not an installed report, on a page that is neither a list nor a card, or with a dataset whose first item is not the page's table.</summary>
    public const string InvalidPageReport = "DF0256";

    /// <summary>
    /// <c>[Page(ExcelExport = true)]</c> or <c>[Page(ExcelImport = true)]</c> on a page that is neither <c>ListPage</c> nor
    /// <c>ListPartPage</c>, or on a public one: Excel export and import are list actions. See docs/sdk/excel-copy-company.md.
    /// </summary>
    public const string InvalidExcelPage = "DF0257";

    /// <summary><c>[Table(CopyWithCompany = false)]</c> on a table that is not per company (shared or virtual): "Copy company" never touches it.</summary>
    public const string InvalidCopyWithCompany = "DF0258";

    /// <summary>
    /// A malformed dependency in <c>[assembly: Extension(Dependencies = …)]</c> (neither <c>id</c> nor <c>id&gt;=X.Y</c>),
    /// repeated, or on the extension itself. See docs/sdk/create-extension.md, "Dependencies and versions".
    /// </summary>
    public const string InvalidDependency = "DF0290";

    /// <summary>The extension depends on one that is not in the model or whose version is lower than the required minimum.</summary>
    public const string MissingDependency = "DF0291";

    /// <summary>Two or more extensions depend on each other in a cycle.</summary>
    public const string DependencyCycle = "DF0292";

    /// <summary>
    /// An invalid list total: <c>Total()</c> on a non-numeric field, a page variable, a field in a group or the filter pane,
    /// or on a page that is not a list; <c>ShowCount()</c> outside a list. See docs/sdk/lists.md, "List totals".
    /// </summary>
    public const string InvalidTotal = "DF0320";
    /// <summary><c>Hidden()</c> and <c>Locked()</c> on the same field, or <c>Hidden()</c> on the key or a mandatory field.</summary>
    public const string InvalidPersonalization = "DF0321";
    /// <summary><c>Control(FieldControl.Preview)</c> or <c>list.Preview(field)</c> on a field that is not <c>[Media]</c>.</summary>
    public const string InvalidPreview = "DF0322";
    /// <summary>A chart grouped by period (<c>GroupBy(field, DatePeriod.X)</c>) or a cue with <c>Period</c> on a field that is not a date.</summary>
    public const string InvalidDatePeriod = "DF0323";
    /// <summary><c>Compare</c> without <c>Period</c>, or <c>Series</c> on a pie or doughnut chart.</summary>
    public const string InvalidComparison = "DF0324";
    /// <summary>A <c>ValueWidget&lt;T&gt;</c> whose <c>T</c> is not <c>int</c>, <c>long</c>, <c>decimal</c>, <c>double</c> or <c>TimeSpan</c>.</summary>
    public const string InvalidValueWidget = "DF0325";
    /// <summary><c>PageAccess.Embedded</c> on a page that is neither a card nor a diagram, or on a setup table.</summary>
    public const string InvalidEmbeddedPage = "DF0326";

    // Computed fields: DF0150–DF0159.
    /// <summary>A <c>[Computed]</c> without a definition in <c>IComputedFields&lt;T&gt;.Computed</c>, a definition for a property without <c>[Computed]</c>, or the method fails.</summary>
    public const string MissingComputedDefinition = "DF0150";
    /// <summary>A computed field defined twice, or <c>[Computed]</c> combined with <c>[FlowFilterField]</c>, <c>[Key]</c> or <c>[TableRelation]</c>.</summary>
    public const string InvalidComputedField = "DF0151";
    /// <summary>A computed field's <c>Sql</c> expression cannot be translated to SQL (checked by package validation).</summary>
    public const string UntranslatableComputed = "DF0152";
    /// <summary><c>Sql</c> on a virtual table, a computed field in a table extension, or a <c>Sql</c> expression using an in-memory-only field.</summary>
    public const string ComputedNotAllowedHere = "DF0153";
    /// <summary>An in-memory computed field where SQL is required: a filter, a sort, a total or a FlowFilter.</summary>
    public const string MemoryComputedInQuery = "DF0154";
    /// <summary><c>Sql</c> computed fields that depend on each other in a cycle.</summary>
    public const string ComputedCycle = "DF0155";
    /// <summary><c>IComputedFields&lt;T&gt;</c> whose <c>T</c> is not the table itself.</summary>
    public const string InvalidComputedFieldsType = "DF0156";

    // Relations with conditions and filters, and record rename: DF0180–DF0189.
    /// <summary>A relation's <c>When</c> uses something other than stored fields of the row, constants and the allowed operators, or the field itself.</summary>
    public const string InvalidRelationCondition = "DF0180";
    /// <summary>A relation's <c>Where</c> uses something other than stored fields of the row and of the related table, constants and the allowed operators.</summary>
    public const string InvalidRelationFilter = "DF0181";
    /// <summary>Several relations on one field and more than one without <c>When</c>: it is ambiguous which applies.</summary>
    public const string AmbiguousRelations = "DF0182";
    /// <summary>
    /// A relation without a foreign key (conditional, lookup only, or to a field that is not unique) with <c>OnDelete</c>
    /// <c>Cascade</c> or <c>SetNull</c>; <c>OnDelete = None</c> on a foreign key; or a conditional relation on a key field.
    /// </summary>
    public const string InvalidConditionalRelation = "DF0183";
    /// <summary><c>[Table(AllowRename = true)]</c> on a table that cannot be renamed: virtual, setup, with an auto-increment key or without <c>[Key]</c>.</summary>
    public const string InvalidAllowRename = "DF0184";
    /// <summary>
    /// <c>ITableRelations&lt;T&gt;</c> whose <c>T</c> is not the table, a relation for a property that is not a field, without
    /// <c>To&lt;T&gt;()</c>, a field with both <c>[TableRelation]</c> and a declared relation, <c>Base&lt;T&gt;()</c> outside a
    /// table extension of <c>T</c>, or the <c>Relations</c> method fails.
    /// </summary>
    public const string InvalidRelationDeclaration = "DF0185";
    /// <summary>
    /// A branch a table extension adds to a field whose relation is not <c>Extensible()</c>, or without <c>When</c>; or an
    /// <c>Extensible()</c> field with a branch without <c>When</c> (an added one would never apply).
    /// </summary>
    public const string InvalidAddedRelation = "DF0186";
    /// <summary>Warning: the framework checks a relation against a field of the related table that no index starts with.</summary>
    public const string UnindexedRelationTarget = "DF0187";

    // Declarative queries: DF0270–DF0279, no analyzer rule.
    /// <summary>A query row: without <c>[Query]</c> or badly named, non-writable properties, of an unsupported type, or used by two queries.</summary>
    public const string InvalidQueryRow = "DF0270";
    /// <summary>A data item: without <c>From</c>, a table that is not installed or from an extension not depended on, virtual, a table extension or another query.</summary>
    public const string InvalidQueryDataItem = "DF0271";
    /// <summary>A join: without <c>On</c> (except <c>Cross</c>), with <c>On</c> on a <c>Cross</c>, fields of different types or that are not columns.</summary>
    public const string InvalidQueryJoin = "DF0272";
    /// <summary>A column: property with no column or two, a source that is not a column of its table, mismatched type, non-nullable <c>Left</c>, date part of something that is not a date.</summary>
    public const string InvalidQueryColumn = "DF0273";
    /// <summary>A fixed filter with malformed filter syntax for its field, or a filter field that is non-nullable or of another type.</summary>
    public const string InvalidQueryFilter = "DF0274";
    /// <summary>A sort on something that is not a column, or a non-positive <c>Top</c>.</summary>
    public const string InvalidQueryOrder = "DF0275";
    /// <summary>A page on a query that is not a list, read-only API, list part or FactBox (or has delayed insert, a card page or editing).</summary>
    public const string InvalidQueryPage = "DF0276";
    /// <summary>At runtime: adding, deleting or saving a query row (queries are read-only). Not a compiler error.</summary>
    public const string QueryIsReadOnly = "DF0277";
    /// <summary>A drill-down to something that is not an installed list, combined with a card page, or with mismatched fields.</summary>
    public const string InvalidQueryDrillDown = "DF0278";

    /// <summary><c>[EmailAccountCode]</c> on a field that is not text.</summary>
    public const string InvalidEmailAccountField = "DF0240";

    // Job queue: DF0260–DF0269.

    /// <summary><c>[JobParameter]</c> without a name, with a duplicate name or with invalid characters.</summary>
    public const string InvalidJobParameter = "DF0260";

    /// <summary><c>MaxAttempts</c> less than 1, or negative <c>RerunDelaySeconds</c> or <c>TimeoutMinutes</c>.</summary>
    public const string InvalidJobRetry = "DF0261";

    /// <summary><c>Category</c> that is not a valid code (uppercase letters, digits and hyphens, up to 20).</summary>
    public const string InvalidJobCategory = "DF0262";

    // Extensible enums: DF0170–DF0179.
    /// <summary>An invalid <c>ExtensibleEnum</c>: the class is not <c>sealed</c>, a value is not a <c>public static readonly</c> field with its own <c>Value(ordinal)</c>, or it cannot be read.</summary>
    public const string InvalidEnumValue = "DF0170";
    /// <summary>Two values of the same enum with the same ordinal (also from two different extensions).</summary>
    public const string DuplicateEnumOrdinal = "DF0171";
    /// <summary>Two values of the same enum with the same name.</summary>
    public const string DuplicateEnumName = "DF0172";
    /// <summary><c>[ExtendsEnum]</c> on a class that is not static, or targeting a type that is not an <c>ExtensibleEnum</c> of an installed extension.</summary>
    public const string InvalidEnumExtension = "DF0173";
    /// <summary>Inconsistent <c>[Implements]</c>/<c>[Implementation]</c>: the class does not implement the interface, cannot be created, or a value has no implementation and there is no <c>Default</c>.</summary>
    public const string InvalidEnumImplementation = "DF0174";
    /// <summary>A kanban column or limit with an extensible enum value that is not in the environment.</summary>
    public const string UnknownEnumValue = "DF0175";
    /// <summary>
    /// <c>ChangeLog()</c> on a page whose table has no change log: virtual, a table extension or with
    /// <c>[NoChangeLog]</c>. See docs/sdk/change-log.md.
    /// </summary>
    public const string InvalidChangeLogPart = "DF0280";
    /// <summary><c>[NoChangeLog]</c> where it has no effect: a virtual table or a field that is not stored (calculated or FlowFilter).</summary>
    public const string InvalidNoChangeLog = "DF0281";

    // Usage categories: DF0460–DF0469.
    /// <summary>
    /// <c>[Page&lt;X&gt;]</c> or <c>[Report&lt;X&gt;(name)]</c> with an <c>X</c> that is not a concrete class derived
    /// from <c>UsageCategoryDefinition</c> in an installed extension.
    /// </summary>
    public const string InvalidUsageCategory = "DF0460";

    // Icons: DF0480–DF0482.
    /// <summary>An icon that is neither a built-in one (<c>Icon</c>) nor an icon of an installed extension.</summary>
    public const string UnknownIcon = "DF0480";
    /// <summary>Analyzer only: a valid icon written as text instead of its constant.</summary>
    public const string IconAsText = "DF0481";
    /// <summary>An <c>Icons/*.svg</c> file with an invalid name, or that is not a usable SVG (not XML, a DTD, too big, nothing to draw).</summary>
    public const string InvalidIconFile = "DF0482";

    // Metadata tables: DF0490–DF0499.

    /// <summary>At runtime: <c>IDataContext.Query</c> over a virtual table that is not a metadata table. Not a compiler error.</summary>
    public const string VirtualTableNotQueryable = "DF0490";

    // Field validations: DF0540–DF0549.
    /// <summary>
    /// An <c>IValidations&lt;T&gt;</c> or <c>IPageValidations&lt;T&gt;</c> that is not valid: wrong type argument, a rule
    /// for a property that is not an editable field of the table, <c>Base&lt;T&gt;()</c> outside a table extension of T,
    /// a check that does not fit the field or the method fails.
    /// </summary>
    public const string InvalidValidations = "DF0540";
    /// <summary>A table's validations use an overload with <c>PageContext</c>, which only pages have.</summary>
    public const string PageContextInTableValidations = "DF0541";
    /// <summary>A <c>RuleFor</c> without any check.</summary>
    public const string EmptyValidationRule = "DF0542";
    /// <summary><c>IPageValidations&lt;T&gt;</c> on a page that cannot edit (only lists, list parts, cards and worksheets).</summary>
    public const string PageValidationsNotEditable = "DF0543";

    // File storage providers: DF0510–DF0519 (the runtime codes are in FileStoreErrors).
    /// <summary>
    /// A <c>FileStoreHandler&lt;TSettings&gt;</c> whose settings type has no public parameterless constructor or a public
    /// read/write property of a type other than <c>string</c>, <c>bool</c>, <c>int</c>, <c>long</c> or <c>decimal</c>.
    /// </summary>
    public const string InvalidFileStore = "DF0515";

    // Field help: DF0580.
    /// <summary>Analyzer only (info): a table field without <c>[ToolTip]</c>.</summary>
    public const string MissingToolTip = "DF0580";

    // Extension telemetry: DF0610–DF0619 (the runtime codes are in TelemetryErrors).
    /// <summary>
    /// <c>[assembly: Extension(Telemetry = …)]</c> is not an absolute <c>https</c> address without user name, query or
    /// fragment, or <c>TelemetryHeaders</c> is not a list of <c>name=value</c> pairs.
    /// </summary>
    public const string InvalidTelemetryEndpoint = "DF0610";

    // Keyboard shortcuts of actions: DF0640–DF0641 (DF0642–DF0644 are runtime codes of temporary tables and progress windows).
    /// <summary>
    /// A <c>ShortcutKey</c> that is not modifiers plus a supported key, a letter or digit without <c>Ctrl</c> or <c>Alt</c>,
    /// or a shortcut the browser or the platform already use.
    /// </summary>
    public const string InvalidShortcutKey = "DF0640";
    /// <summary>The same <c>ShortcutKey</c> on two actions of a page, counting those its page extensions add.</summary>
    public const string DuplicateShortcutKey = "DF0641";

    // New records in a dialog: DF0650.
    /// <summary><c>card.NewDialog(…)</c> with a field that is not on the card.</summary>
    public const string InvalidNewDialog = "DF0650";
}
