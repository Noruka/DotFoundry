namespace DotFoundry.Metadata;

/// <summary>Un problema en la declaración de un objeto. El código coincide con el del analizador de Roslyn.</summary>
public sealed record MetadataError(string Code, string Message, string? Object = null)
{
    public override string ToString() => Object is null ? $"{Code}: {Message}" : $"{Code} ({Object}): {Message}";
}

public sealed class MetadataException(IReadOnlyList<MetadataError> errors)
    : Exception($"The metadata has {errors.Count} error(s):{Environment.NewLine}{string.Join(Environment.NewLine, errors)}")
{
    public IReadOnlyList<MetadataError> Errors { get; } = errors;
}

/// <summary>Códigos compartidos entre el compilador de metadatos y el analizador.</summary>
public static class MetadataErrorCodes
{
    public const string TableWithoutId = "DF0001";
    public const string FieldWithoutId = "DF0002";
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
    // Disposición de páginas como árbol de elementos con nombre (25/11/2026), tramo DF0022–DF0028.
    /// <summary>Dos elementos de la página con el mismo nombre, o uno que se llama como una zona.</summary>
    public const string DuplicateElementName = "DF0022";
    /// <summary>Un ancla (<c>AddAfter</c>, <c>AddBefore</c>, <c>AddFirst</c>, <c>AddLast</c>, <c>Modify</c>) que no existe en la página.</summary>
    public const string UnknownElementAnchor = "DF0023";
    /// <summary>Un elemento donde no cabe: un campo fuera de un grupo, la tabla fuera de una lista, un grupo en un panel lateral…</summary>
    public const string ElementNotAllowed = "DF0024";
    /// <summary><c>Span</c> fuera de 1–12, o en un elemento que no está dentro de una fila.</summary>
    public const string InvalidElementSpan = "DF0025";
    /// <summary><c>FromPart</c> hacia una subpágina que no existe, que no es una lista o que es ella misma, o con enlaces que no son de esa subpágina.</summary>
    public const string InvalidFromPart = "DF0026";
    /// <summary>Una tabla sin DataPerCompany se relaciona con la clave de una tabla por empresa (la clave incluye la empresa).</summary>
    public const string RelationAcrossCompanies = "DF0030";
    /// <summary>El control pedido con <c>Control(...)</c> no sirve para el tipo .NET del campo.</summary>
    public const string InvalidControl = "DF0040";
    /// <summary>Las opciones del control (Range, Mask, Style) no son coherentes con el campo o el control.</summary>
    public const string InvalidControlOptions = "DF0041";

    // Fase 3 (extensibilidad), tramo DF0050+.
    /// <summary>Una extensión de tabla mal declarada: la tabla no existe, lleva [Key], repite un campo o choca con otra extensión.</summary>
    public const string InvalidTableExtension = "DF0050";
    /// <summary>Una extensión de página coloca un campo que no es de la tabla ni de sus extensiones, o junto a uno que la página no muestra.</summary>
    public const string InvalidPageExtension = "DF0051";
    /// <summary>Un suscriptor de eventos con una firma o un destino inválidos.</summary>
    public const string InvalidEventSubscriber = "DF0052";

    /// <summary>Un suscriptor de acción sobre una página o acción que no existe, o con un parámetro que no se puede dar (03/12/2026).</summary>
    public const string InvalidActionSubscriber = "DF0190";

    /// <summary>
    /// Un trigger de página (<c>IOnOpenPage</c>, <c>IOnNewRecord&lt;T&gt;</c>, <c>IOnQueryClosePage&lt;T&gt;</c>) con otra tabla
    /// que la de la página, o en un tipo de página que no lo admite (FactBox, API, diagrama, calendario, kanban, Gantt).
    /// </summary>
    public const string InvalidPageTrigger = "DF0200";
    /// <summary>Un <c>AssistEdit</c> con un método que no existe o no encaja, o en un campo de solo lectura, variable o calculado.</summary>
    public const string InvalidAssistEdit = "DF0201";
    /// <summary>Un <c>[PageState]</c> sin get y set públicos, estático, que también es <c>[PageVariable]</c> o fuera de una página.</summary>
    public const string InvalidPageState = "DF0202";
    /// <summary>Un <c>Visible("Método")</c> o <c>Editable("Método")</c> con un método que no existe o no es <c>bool M()</c> ni <c>bool M(T)</c>.</summary>
    public const string InvalidPageCondition = "DF0203";

    // Asistentes y diarios (03/12/2026, punto 4.5 del repaso; tramo DF0220–DF0229).
    /// <summary>El estado de un asistente no es una tabla virtual sin origen (<c>TableSource</c>).</summary>
    public const string InvalidWizardState = "DF0220";
    /// <summary>Un asistente sin pasos, con dos pasos con el mismo caption, público, con acciones, subpáginas o FactBoxes.</summary>
    public const string InvalidWizard = "DF0221";
    /// <summary>Un paso sin campos ni texto, o un campo repetido en el asistente, de sistema u obsoleto.</summary>
    public const string InvalidWizardStep = "DF0222";
    /// <summary><c>Batch</c> sobre un campo que no es de la clave de la línea, sin <c>[TableRelation]</c> a la tabla de lotes, o con lotes de clave compuesta.</summary>
    public const string InvalidWorksheetBatch = "DF0223";
    /// <summary>Un diario cuya clave no se puede rellenar, con <c>PerUser</c> sobre un campo sin <c>[UserCode]</c>, con ficha o sobre una tabla virtual.</summary>
    public const string InvalidWorksheet = "DF0224";

    // Buscador, drill-down y lookup con la lista completa (03/12/2026, puntos 4.1–4.3 del repaso; tramo DF0140–DF0149).
    /// <summary><c>SearchIn</c> con un campo que la lupa no puede buscar (calculado, <c>[Media]</c>, JSON, variable o de otra tabla).</summary>
    public const string InvalidSearchField = "DF0140";
    /// <summary><c>[Table(DrillDownPage = …)]</c> que no es una lista (<c>ListPage</c>) de esa tabla.</summary>
    public const string InvalidDrillDownPage = "DF0141";
    /// <summary><c>[Table(LookupPage = …)]</c> que no es una lista (<c>ListPage</c>) de esa tabla.</summary>
    public const string InvalidLookupPage = "DF0142";
    /// <summary>Más de un paso de instalación por extensión, o uno que no se puede construir.</summary>
    public const string InvalidLifecycle = "DF0053";
    /// <summary>Un job sin [Job], con nombre repetido o con una expresión cron inválida.</summary>
    public const string InvalidJob = "DF0054";
    /// <summary>Un conjunto de permisos sin [PermissionSet], con código repetido o sobre objetos que no existen.</summary>
    public const string InvalidPermissionSet = "DF0055";

    // Diagramas (10/10/2026), tramo DF0060+.
    /// <summary>Un diagrama mal declarado: sin título, sin campo clave único, o con un campo que no es de la tabla.</summary>
    public const string InvalidDiagram = "DF0060";
    /// <summary>Los enlaces del diagrama apuntan a una tabla que no existe o a campos que no tienen el tipo del campo clave del nodo.</summary>
    public const string InvalidDiagramLink = "DF0061";

    // Inserción en línea y campos autoincrementales (11/10/2026), tramo DF0070+.
    /// <summary>Un <c>[AutoIncrement]</c> fuera de la clave primaria, en un tipo que no es <c>int</c> o repetido en la misma tabla.</summary>
    public const string InvalidAutoIncrement = "DF0070";
    /// <summary>Un <c>[Page(DelayedInsert = true)]</c> en una página que no es lista ni ficha, o en una lista que no deja rellenar su clave.</summary>
    public const string InvalidDelayedInsert = "DF0071";

    // Plataforma SaaS (15/10/2026), tramo DF0080+.
    /// <summary>Una tabla de configuración (<c>SetupTable</c>) que declara su propia clave: la clave es siempre <c>PrimaryKey</c>.</summary>
    public const string InvalidSetupTable = "DF0080";
    /// <summary>Un <c>[NumberSeries]</c> fuera de un campo de texto de la clave, o que apunta a algo que no es un campo de texto de una tabla de configuración.</summary>
    public const string InvalidNumberSeries = "DF0081";
    /// <summary>
    /// Un filtro con la sintaxis de filtros que no se entiende para su campo (<c>[FlowFilter(Filter = …)]</c>, un widget, un
    /// diagrama o una vista de lista), o un campo FlowFilter mal declarado o colocado como columna o campo de ficha.
    /// </summary>
    public const string InvalidFilter = "DF0082";

    /// <summary>
    /// Condición <c>Enabled</c>/<c>Visible</c> de una acción que no es un método público <c>bool M(TEntity)</c> de la misma clase.
    /// </summary>
    public const string InvalidActionCondition = "DF0083";

    /// <summary>
    /// Variable de página mal declarada: sin <c>[PageVariable]</c>, de un tipo no admitido, con el nombre de un campo de la
    /// tabla, en el panel de filtros, de otra página, o una página que la muestra sin calcularla (<c>IAfterGetRecord</c>).
    /// </summary>
    public const string InvalidPageVariable = "DF0084";

    /// <summary>Un <c>[Media]</c> en un campo que no es <c>Guid?</c>, o que además es clave, calculado, FlowFilter o relación.</summary>
    public const string InvalidMedia = "DF0085";

    /// <summary>
    /// Página API mal declarada: sin <c>[ApiPage]</c> completo, con nombres que no son camelCase, campos repetidos o que no
    /// existen, un conjunto repetido en la misma versión, partes que no son páginas API de la misma versión o con enlaces
    /// incoherentes, o un <c>[ServiceEnabled]</c> en una acción que no actúa sobre una fila.
    /// </summary>
    public const string InvalidApiPage = "DF0086";

    /// <summary>Un <c>[UserCode]</c> en un campo que no es texto, o junto con <c>[TableRelation]</c>.</summary>
    public const string InvalidUserCode = "DF0087";

    /// <summary>
    /// Página pública (<c>[Page(Access = PageAccess.Public)]</c>) que no es una ficha ni una lista, o con acciones, subpáginas,
    /// FactBoxes o adjuntos; una lista pública editable o con ficha. Ver docs/extensiones.md, «Páginas públicas».
    /// </summary>
    public const string InvalidPublicPage = "DF0088";

    /// <summary>
    /// Página de calendario (<c>CalendarPage&lt;T&gt;</c>) con un inicio, fin, duración, título, color o recurso que no es un
    /// campo de la tabla o no tiene el tipo que toca. Ver docs/extensiones.md, «Calendario, kanban y Gantt».
    /// </summary>
    public const string InvalidCalendar = "DF0089";

    /// <summary>Página de kanban con una columna que no es un enumerado ni una relación, un orden que no es entero o campos que no son de la tabla.</summary>
    public const string InvalidKanban = "DF0090";

    /// <summary>Página de Gantt con fechas de tipos distintos, un avance que no es numérico, sin clave para el padre o las dependencias, o enlaces de otro tipo.</summary>
    public const string InvalidGantt = "DF0091";

    /// <summary>
    /// Solo del analizador (punto 17): un error para el usuario (<c>PlatformException</c> y derivadas) con el mensaje
    /// escrito tal cual en vez de pasar por <c>Translations.T</c>. Aviso, no error. Ver docs/idiomas.md.
    /// </summary>
    public const string UntranslatedMessage = "DF0092";

    /// <summary>
    /// Tabla virtual (<c>[Table(…, Type = TableType.Virtual)]</c>, 15/10/2026) con lo que necesita una tabla de PostgreSQL:
    /// campos calculados o FlowFilter, <c>[Media]</c>, autoincrementales, series numéricas, extensiones de tabla, adjuntos, o
    /// usada por una página API, un diagrama, un calendario, un kanban, un Gantt o un widget. Ver docs/extensiones.md, «Tablas virtuales».
    /// </summary>
    public const string InvalidVirtualTable = "DF0100";

    /// <summary>Acción con más de un <c>ActionFile</c>, con un tamaño máximo que no es positivo, o con <c>Accept</c>/<c>MaxFileSize</c> sin recibir archivo.</summary>
    public const string InvalidActionFile = "DF0101";

    /// <summary>
    /// Clave secundaria mal declarada (<c>[Index]</c> o <c>[Unique]</c>): sin campos, con un campo que no es columna de la
    /// propia tabla (un calculado, un FlowFilter, uno de sistema salvo SystemId, uno de otra extensión) o repetido, el mismo
    /// índice dos veces, o en una tabla virtual. Ver docs/datos.md, «Claves secundarias».
    /// </summary>
    public const string InvalidIndex = "DF0110";

    /// <summary>
    /// <c>OpensCard</c> mal declarado: en una página que no es una lista, junto a <c>CardPage</c>, hacia algo que no es una
    /// ficha instalada, o con un campo que no es de la tabla o no tiene el tipo de la clave de la ficha. Ver docs/extensiones.md.
    /// </summary>
    public const string InvalidOpensCard = "DF0111";

    /// <summary>
    /// Opciones de una acción mal declaradas: el parámetro es una fila de una tabla que no es virtual (o de una extensión de
    /// tabla), o la acción recibe más de unas opciones. Las opciones son una tabla virtual sin origen
    /// (no se guarda en ningún sitio). Ver docs/extensiones.md, «Acciones que piden datos».
    /// </summary>
    public const string InvalidActionOptions = "DF0112";

    /// <summary>
    /// Un campo JSON (<c>JsonDocument</c>, columna <c>jsonb</c>) como clave, relación, calculado, FlowFilter, único o en una
    /// clave secundaria: un documento no se compara entero; se filtra por sus claves (<c>Campo/clave</c>). Ver docs/datos.md.
    /// </summary>
    public const string InvalidJsonField = "DF0113";

    /// <summary>
    /// <c>[IndirectPermission]</c> sobre un tipo que no es una tabla instalada (03/12/2026), o sin ningún permiso. Ver
    /// docs/seguridad.md, «Permisos en el código».
    /// </summary>
    public const string InvalidIndirectPermission = "DF0124";

    /// <summary><c>[assembly: OutboundHost]</c> con algo que no es un host (esquema, ruta, puerto o un comodín que no es <c>*.</c> delante).</summary>
    public const string InvalidOutboundHost = "DF0127";

    /// <summary>
    /// <c>[MaxLength]</c> en un campo que no es texto o con una longitud que no es positiva. Ver docs/datos.md, «Propiedades de campo».
    /// </summary>
    public const string InvalidMaxLength = "DF0130";

    /// <summary>
    /// <c>[MinValue]</c>/<c>[MaxValue]</c> en un campo que no es numérico ni fecha, con un valor que no encaja con su tipo, o con
    /// el mínimo mayor que el máximo. Ver docs/datos.md, «Propiedades de campo».
    /// </summary>
    public const string InvalidValueLimit = "DF0131";

    /// <summary><c>[DecimalPlaces]</c> fuera de <c>decimal</c>/<c>double</c>, con el mínimo mayor que el máximo o con más de 18 decimales.</summary>
    public const string InvalidDecimalPlaces = "DF0132";

    /// <summary><c>[NotBlank]</c> en un campo que no es texto (o es calculado o FlowFilter), o <c>[BlankZero]</c> en uno que no es numérico.</summary>
    public const string InvalidFieldRule = "DF0133";

    /// <summary>El <c>Range</c> de un campo en una página se sale del <c>[MinValue]</c>/<c>[MaxValue]</c> de la tabla.</summary>
    public const string PageRangeOutsideTable = "DF0134";

    /// <summary>
    /// Un informe sin <c>[Report("nombre")]</c>, con un nombre que no vale o repetido en el entorno, sin constructor sin
    /// parámetros o cuyo <c>Dataset</c>/<c>Pdf</c>/<c>Excel</c> falla al declararse. Ver docs/informes.md.
    /// </summary>
    public const string InvalidReport = "DF0250";

    /// <summary>
    /// Un nivel del dataset de un informe sobre algo que no es una tabla instalada, una tabla repetida, un enlace con el padre
    /// que no son igualdades entre columnas del mismo tipo, un <c>Take</c> que no es positivo o un dataset vacío.
    /// </summary>
    public const string InvalidReportDataItem = "DF0251";

    /// <summary>
    /// Un diseño PDF o Excel que usa una tabla que no está en el dataset (o no en ese sitio), una columna que no es del nivel,
    /// un total sobre algo que no es un número, una imagen que no es <c>[Media]</c>, un cuerpo vacío o un nombre de hoja que no vale.
    /// </summary>
    public const string InvalidReportLayout = "DF0252";

    /// <summary>Una columna calculada de un informe sin nombre, con un nombre repetido o de un campo, o con un tipo que no se puede pintar ni exportar.</summary>
    public const string InvalidReportCompute = "DF0253";

    /// <summary><c>RequestFilters</c>, <c>OrderBy</c> o <c>Columns</c> de un nivel con algo que no es un campo de su tabla que se pueda filtrar, ordenar o mostrar.</summary>
    public const string InvalidReportField = "DF0254";

    /// <summary>Las opciones de un informe no son una tabla virtual (sin ser una extensión de tabla) ni <c>NoReportOptions</c>.</summary>
    public const string InvalidReportOptions = "DF0255";

    /// <summary><c>[PageReport]</c> con algo que no es un informe instalado, en una página que no es lista ni ficha, o con un dataset cuyo primer nivel no es la tabla de la página.</summary>
    public const string InvalidPageReport = "DF0256";

    /// <summary>
    /// <c>[Page(ExcelExport = true)]</c> o <c>[Page(ExcelImport = true)]</c> en una página que no es <c>ListPage</c> ni
    /// <c>ListPartPage</c>, o en una pública: exportar e importar Excel son acciones de lista (20/11/2026). Ver docs/extensiones.md.
    /// </summary>
    public const string InvalidExcelPage = "DF0257";

    /// <summary><c>[Table(CopyWithCompany = false)]</c> en una tabla que no es por empresa (compartida o virtual): «Copy company» no la toca nunca.</summary>
    public const string InvalidCopyWithCompany = "DF0258";

    /// <summary>
    /// Una dependencia de <c>[assembly: Extension(Dependencies = …)]</c> mal escrita (ni <c>id</c> ni <c>id&gt;=X.Y</c>), repetida o
    /// de la propia extensión. Ver docs/extensiones.md, «Dependencias y versiones».
    /// </summary>
    public const string InvalidDependency = "DF0290";

    /// <summary>La extensión depende de otra que no está en el modelo o que tiene una versión menor que la mínima pedida.</summary>
    public const string MissingDependency = "DF0291";

    /// <summary>Dos o más extensiones dependen unas de otras en ciclo.</summary>
    public const string DependencyCycle = "DF0292";

    /// <summary>
    /// Total de lista mal declarado: <c>Total()</c> en un campo que no es numérico, en una variable de página, en un campo de
    /// un grupo o del panel de filtros, o en una página que no es una lista; <c>ShowCount()</c> fuera de una lista. Ver
    /// docs/extensiones.md, «Totales».
    /// </summary>
    public const string InvalidTotal = "DF0320";
    /// <summary><c>Hidden()</c> y <c>Locked()</c> en el mismo campo, o <c>Hidden()</c> en la clave o en un campo obligatorio.</summary>
    public const string InvalidPersonalization = "DF0321";
    /// <summary><c>Control(FieldControl.Preview)</c> o <c>list.Preview(campo)</c> en un campo que no es <c>[Media]</c>.</summary>
    public const string InvalidPreview = "DF0322";
    /// <summary>Un gráfico agrupado por periodos (<c>GroupBy(campo, DatePeriod.X)</c>) o un indicador con <c>Period</c> sobre un campo que no es una fecha.</summary>
    public const string InvalidDatePeriod = "DF0323";
    /// <summary><c>Compare</c> sin <c>Period</c>, o <c>Series</c> en un gráfico de tarta o de anillo.</summary>
    public const string InvalidComparison = "DF0324";
    /// <summary>Un <c>ValueWidget&lt;T&gt;</c> con un <c>T</c> que no es <c>int</c>, <c>long</c>, <c>decimal</c>, <c>double</c> ni <c>TimeSpan</c>.</summary>
    public const string InvalidValueWidget = "DF0325";
    /// <summary><c>PageAccess.Embedded</c> en una página que no es ficha ni diagrama, o sobre una tabla de configuración.</summary>
    public const string InvalidEmbeddedPage = "DF0326";

    // Campos computed (03/12/2026, punto 2.1 del repaso): tramo DF0150–DF0159.
    /// <summary>Un <c>[Computed]</c> sin definición en <c>IComputedFields&lt;T&gt;.Computed</c>, una definición de una propiedad sin <c>[Computed]</c>, o el método falla.</summary>
    public const string MissingComputedDefinition = "DF0150";
    /// <summary>Un campo computed definido dos veces, o <c>[Computed]</c> junto a <c>[FlowField]</c>, <c>[FlowFilterField]</c>, <c>[Key]</c> o <c>[TableRelation]</c>.</summary>
    public const string InvalidComputedField = "DF0151";
    /// <summary>La expresión <c>Sql</c> de un computed no se puede traducir a SQL (lo comprueba la validación del paquete).</summary>
    public const string UntranslatableComputed = "DF0152";
    /// <summary><c>Sql</c> en una tabla virtual, un computed en una extensión de tabla, o una expresión <c>Sql</c> que usa un campo que solo existe en memoria.</summary>
    public const string ComputedNotAllowedHere = "DF0153";
    /// <summary>Un computed de memoria donde hace falta SQL: un filtro, un orden, un total o un FlowFilter.</summary>
    public const string MemoryComputedInQuery = "DF0154";
    /// <summary>Campos computed <c>Sql</c> que dependen unos de otros en círculo.</summary>
    public const string ComputedCycle = "DF0155";
    /// <summary><c>IComputedFields&lt;T&gt;</c> con un <c>T</c> que no es la propia tabla.</summary>
    public const string InvalidComputedFieldsType = "DF0156";

    // Relaciones condicionales y renombrar registros (03/12/2026, puntos 2.3 y 2.5 del repaso): tramo DF0180–DF0189.
    /// <summary>Un <c>When</c> de <c>[TableRelation]</c> mal escrito: no es <c>Campo=filtro</c>, el campo no existe o no se guarda, es el propio campo, o el filtro no se entiende.</summary>
    public const string InvalidRelationCondition = "DF0180";
    /// <summary>Un <c>Filter</c> de <c>[TableRelation]</c> mal escrito: el campo no existe en la tabla relacionada, el filtro no se entiende o <c>FIELD(...)</c> no nombra un campo de la fila del mismo tipo.</summary>
    public const string InvalidRelationFilter = "DF0181";
    /// <summary>Varias <c>[TableRelation]</c> en un campo y más de una sin <c>When</c>: no se sabe cuál vale.</summary>
    public const string AmbiguousRelations = "DF0182";
    /// <summary>Una relación condicional con <c>OnDelete</c> distinto de <c>Restrict</c>, o en un campo de la clave.</summary>
    public const string InvalidConditionalRelation = "DF0183";
    /// <summary><c>[Table(AllowRename = true)]</c> en una tabla que no se puede renombrar: virtual, de configuración, con clave autoincremental o sin <c>[Key]</c>.</summary>
    public const string InvalidAllowRename = "DF0184";

    // Consultas declarativas (03/12/2026, punto 3.5 del repaso): tramo DF0270–DF0279, sin regla en el analizador.
    /// <summary>La fila de una consulta: sin <c>[Query]</c> o mal nombrada, propiedades que no se pueden escribir, de un tipo no admitido, o usada por dos consultas.</summary>
    public const string InvalidQueryRow = "DF0270";
    /// <summary>Un elemento de datos: sin <c>From</c>, tabla no instalada o de una extensión de la que no se depende, virtual, extensión de tabla u otra consulta.</summary>
    public const string InvalidQueryDataItem = "DF0271";
    /// <summary>Una unión: sin <c>On</c> (salvo <c>Cross</c>), con <c>On</c> en un <c>Cross</c>, campos de tipos distintos o que no son columnas.</summary>
    public const string InvalidQueryJoin = "DF0272";
    /// <summary>Una columna: propiedad sin columna o con dos, origen que no es columna de su tabla, tipo que no encaja, <c>Left</c> no anulable, parte de fecha de algo que no es fecha.</summary>
    public const string InvalidQueryColumn = "DF0273";
    /// <summary>Un filtro fijo con la sintaxis de filtros mal escrita para su campo, o un campo de filtro no anulable o de otro tipo.</summary>
    public const string InvalidQueryFilter = "DF0274";
    /// <summary>Un orden sobre algo que no es columna o un <c>Top</c> que no es positivo.</summary>
    public const string InvalidQueryOrder = "DF0275";
    /// <summary>Una página sobre una consulta que no es lista, API de solo lectura, subpágina de lista o FactBox (o con inserción en línea, ficha o edición).</summary>
    public const string InvalidQueryPage = "DF0276";
    /// <summary>En ejecución: añadir, borrar o guardar la fila de una consulta (es de solo lectura). No es del compilador.</summary>
    public const string QueryIsReadOnly = "DF0277";
    /// <summary>Un drill-down hacia algo que no es una lista instalada, junto a una ficha, o con campos que no encajan.</summary>
    public const string InvalidQueryDrillDown = "DF0278";

    /// <summary><c>[EmailAccountCode]</c> en un campo que no es texto (03/12/2026, correo saliente).</summary>
    public const string InvalidEmailAccountField = "DF0240";

    // Cola de trabajos (03/12/2026, punto 3.3 del repaso): tramo DF0260–DF0269.

    /// <summary><c>[JobParameter]</c> sin nombre, con un nombre repetido o con caracteres que no valen.</summary>
    public const string InvalidJobParameter = "DF0260";

    /// <summary><c>MaxAttempts</c> menor que 1, o <c>RerunDelaySeconds</c> o <c>TimeoutMinutes</c> negativos.</summary>
    public const string InvalidJobRetry = "DF0261";

    /// <summary><c>Category</c> que no es un código válido (mayúsculas, cifras y guiones, hasta 20).</summary>
    public const string InvalidJobCategory = "DF0262";

    // Enumerados extensibles (13/11/2026): tramo DF0170–DF0179.
    /// <summary>Un <c>ExtensibleEnum</c> mal declarado: la clase no es <c>sealed</c>, un valor no es un campo <c>public static readonly</c> con su propio <c>Value(ordinal)</c>, o no se puede leer.</summary>
    public const string InvalidEnumValue = "DF0170";
    /// <summary>Dos valores del mismo enumerado con el mismo ordinal (también de dos extensiones distintas).</summary>
    public const string DuplicateEnumOrdinal = "DF0171";
    /// <summary>Dos valores del mismo enumerado con el mismo nombre.</summary>
    public const string DuplicateEnumName = "DF0172";
    /// <summary><c>[ExtendsEnum]</c> sobre una clase que no es estática o hacia un tipo que no es un <c>ExtensibleEnum</c> de una extensión instalada.</summary>
    public const string InvalidEnumExtension = "DF0173";
    /// <summary><c>[Implements]</c>/<c>[Implementation]</c> incoherentes: la clase no implementa la interfaz, no se puede crear, o un valor no tiene implementación ni hay <c>Default</c>.</summary>
    public const string InvalidEnumImplementation = "DF0174";
    /// <summary>Una columna o un límite de kanban con un valor de un enumerado extensible que no está en el entorno.</summary>
    public const string UnknownEnumValue = "DF0175";
    /// <summary>
    /// <c>ChangeLog()</c> en una página cuya tabla no tiene registro de cambios: virtual, extensión de tabla o con
    /// <c>[NoChangeLog]</c>. Ver docs/extensiones.md, «Registro de cambios».
    /// </summary>
    public const string InvalidChangeLogPart = "DF0280";
    /// <summary><c>[NoChangeLog]</c> donde no hace nada: una tabla virtual o un campo que no se guarda (calculado o FlowFilter).</summary>
    public const string InvalidNoChangeLog = "DF0281";
}
