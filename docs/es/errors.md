# Códigos de error `DF`

[English](../errors.md) · **Español**

Los errores de declaración de una extensión llevan un código `DFxxxx`. Los produce `MetadataCompiler` al compilar el
modelo (al arrancar, al validar un paquete y al instalarlo: el mensaje sale en el informe del paquete o detiene el
arranque) y algunos también el analizador de Roslyn (`DotFoundry.Sdk.Analyzers`) mientras se escribe la extensión en el IDE.

Las constantes están en `src/DotFoundry.Metadata/MetadataErrors.cs` (`MetadataErrorCodes`); las reglas del analizador, en
`src/DotFoundry.Sdk.Analyzers` y en `AnalyzerReleases.Unshipped.md`.

Hasta el 25/11/2026 los códigos eran `WKxxxx` (y unas horas `NFxxxx`): con el paso a DotFoundry cambió el prefijo y se
conservó el número (`WK0088` y `NF0088` son ahora `DF0088`).

## Catálogo

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0001` | — | Retirado: una tabla sin `[Table]` toma el nombre de la clase; no se reutiliza | — |
| `DF0002` | — | Retirado: un campo sin `[Field]` toma el nombre de la propiedad; no se reutiliza | — |
| `DF0003` | `InvalidId` | Un nombre físico de tabla, campo o esquema que no es snake_case (`^[a-z][a-z0-9_]*$`), declarado o sacado del nombre de C#; ver [Nombres físicos](data.md#nombres-físicos) | Sí |
| `DF0004` | `DuplicateTableId` | Dos tablas con el mismo `esquema.nombre` | — |
| `DF0005` | `DuplicateFieldId` | Dos campos con el mismo nombre físico en una tabla | — |
| `DF0006` | `DuplicateTypeName` | Dos objetos (tablas, extensiones de tabla o de página, páginas, widgets, Role Centers, informes, consultas…) con el mismo nombre de clase en el entorno, sea cual sea el namespace: ponles el prefijo de la extensión; ver [Nombres físicos](data.md#nombres-físicos) | — |
| `DF0007` | `PageWithoutTable` | Una página que no se puede construir o sin tabla válida | — |
| `DF0008` | `AssemblyWithoutExtension` | Un ensamblado con tablas o páginas sin `[assembly: Extension(...)]` | — |
| `DF0009` | `TableWithoutKey` | Una tabla sin `[Key]` | — |
| `DF0010` | `UnsupportedFieldType` | Un campo de un tipo .NET que la plataforma no sabe guardar | — |
| `DF0011` | `InvalidAction` | Una acción de página con firma o nombre inválidos (no pública, estática, genérica, repetida…); un icono desconocido es `DF0480` | — |
| `DF0012` | `ExtendsUnknownPage` | `[ExtendsPage]` sobre una página que no está instalada | — |
| `DF0013` | `InvalidRelation` | Una relación a una tabla no instalada, a un campo que no existe o no se guarda, con tipos distintos, o sin campo destino cuando la clave tiene varios campos | — |
| `DF0014` | `InvalidFlowField` | FlowField incoherente (`Sum`, `Count`… en `IComputedFields<T>`): tabla origen no instalada, origen que no es un campo guardado, tipo de propiedad que no encaja con el método, una parte de la condición que no es una comparación con un campo de la fila o una constante, una lista constante, `Matches` o `MatchesFilter`, o un FlowField que filtra por un FlowField que a su vez filtra por un campo calculado | — |
| `DF0015` | `WidgetWithoutTable` | Un widget del Role Center que no se puede construir o sin tabla | — |
| `DF0016` | `RoleCenterWithoutWidget` | Un Role Center que no se puede construir o coloca un widget inexistente | — |
| `DF0020` | `InvalidPagePart` | Una subpágina o FactBox que no es una página instalada del tipo adecuado | — |
| `DF0021` | `InvalidPartLink` | Un `.Link(...)` de subpágina entre campos que no existen o no son compatibles | — |
| `DF0022` | `DuplicateElementName` | Dos elementos de la disposición de una página con el mismo nombre (pon otro con `.Name("…")`) | — |
| `DF0023` | `UnknownElementAnchor` | Una extensión de página que coloca, mueve o modifica junto a un elemento que la página no tiene | — |
| `DF0024` | `ElementNotAllowed` | Un elemento donde no cabe: grupos, filas o pestañas en un panel lateral, la tabla fuera del contenido de una lista o repetida, otra cosa que la tabla en un `ListPart`, algo que no es un campo dentro de un grupo | — |
| `DF0025` | `InvalidElementSpan` | Un `Span` fuera de 1 a 12, o en un elemento que no está dentro de una fila | — |
| `DF0026` | `InvalidFromPart` | `FromPart` a una subpágina que no existe, que no es un `ListPart` o que es la propia, o con un `Link` contra campos que no son de su tabla | — |
| `DF0027` | `InvalidElementMove` | Un `Move` de una extensión de página que no dice dónde, que mueve dos veces el mismo elemento, junto a sí mismo o dentro de sí mismo, o un campo entre un grupo y las columnas de la lista | — |
| `DF0028` | `InvalidElementModification` | Un `Modify` de una extensión de página que pone `ReadOnly`, `Importance`, `Width`, `Help` o `ToolTip` a algo que no es un campo ni una columna | — |
| `DF0030` | `RelationAcrossCompanies` | Una tabla compartida (`DataPerCompany = false`) se relaciona con la clave de negocio de una tabla por empresa; debe ir por `SystemId` (no aplica a las tablas virtuales) | — |
| `DF0040` | `InvalidControl` | El control pedido con `Control(...)` no sirve para el tipo del campo | — |
| `DF0041` | `InvalidControlOptions` | Opciones del control (`Range`, `Mask`, `Style`) incoherentes | — |
| `DF0050` | `InvalidTableExtension` | Extensión de tabla mal declarada: tabla inexistente, con `[Key]`, campo repetido, en choque con otra extensión, o un campo con el nombre de un campo de la tabla o de otra extensión suya (el analizador marca esto último frente a la tabla) | Sí |
| `DF0051` | `InvalidPageExtension` | Extensión de página que coloca un campo ajeno a la tabla o junto a uno que la página no muestra | — |
| `DF0052` | `InvalidEventSubscriber` | Suscriptor de eventos con firma o destino inválidos | — |
| `DF0053` | `InvalidLifecycle` | Más de un paso de instalación por extensión, o uno que no se puede construir | — |
| `DF0054` | `InvalidJob` | Job sin `[Job]`, con nombre repetido o con cron inválido | — |
| `DF0055` | `InvalidPermissionSet` | Conjunto de permisos sin `[PermissionSet]`, con código repetido o sobre objetos que no existen | — |
| `DF0060` | `InvalidDiagram` | Diagrama sin título, sin campo clave único o con campos que no son de la tabla | — |
| `DF0061` | `InvalidDiagramLink` | Enlaces de diagrama a una tabla inexistente o con campos que no tienen el tipo de la clave del nodo | — |
| `DF0070` | `InvalidAutoIncrement` | `[AutoIncrement]` fuera de la clave primaria, en un tipo que no es `int` o repetido en la tabla | Sí |
| `DF0071` | `InvalidDelayedInsert` | `[Page(DelayedInsert = true)]` en una página que no es lista ni ficha, o en una lista que no deja rellenar su clave | Sí |
| `DF0080` | `InvalidSetupTable` | Una tabla de configuración (`SetupTable`) declara su propio `[Key]`: su única clave es `PrimaryKey` | Sí |
| `DF0081` | `InvalidNumberSeries` | `[NumberSeries]` fuera de un campo de texto de la clave, o que apunta a algo que no es un campo de texto de una `SetupTable` instalada | Sí |
| `DF0082` | `InvalidFilter` | Un filtro que no se entiende o no encaja con el tipo del campo (`MatchesFilter("…")` en un FlowField, `Where(campo, "…")` de un widget, un diagrama o una vista), un `[FlowFilterField]` no anulable, puesto como columna o campo de ficha, o una vista sin caption, repetida o sobre un campo que no existe | — |
| `DF0083` | `InvalidActionCondition` | `[PageAction(Enabled = …)]` o `Visible = …` que no nombra un método público `bool M()` o `bool M(TEntity)` de la misma clase, o un `bool M(TEntity)` en una acción que no actúa sobre una fila | — |
| `DF0084` | `InvalidPageVariable` | Variable de página sin `[PageVariable]`, de otra página, de un tipo no admitido, con el nombre de un campo de la tabla, como campo de filtro, o una página que muestra variables sin implementar `IAfterGetRecord<T>` (o con otra tabla) | — |
| `DF0085` | `InvalidMedia` | `[Media]` en un campo que no es `Guid?`, o que además es clave, calculado, FlowFilter o relación | — |
| `DF0086` | `InvalidApiPage` | Página API sin `[ApiPage]`, con nombres que no son camelCase, versión que no es `vX.Y` o `beta`, `PageSize` fuera de 1–1000, un campo que no es de la tabla o repetido, conjunto o entidad repetidos en la misma ruta, una parte que no es página API de la misma ruta o sin enlaces, o una acción `[ServiceEnabled]` que no actúa sobre una fila | — |
| `DF0087` | `InvalidUserCode` | `[UserCode]` en un campo que no es texto, con `[TableRelation]` o en un campo FlowFilter | — |
| `DF0088` | `InvalidPublicPage` | Página pública que no es una ficha o una lista sencilla: de configuración, con acciones, subpáginas o adjuntos, o una lista con ficha, edición o `DelayedInsert` | — |
| `DF0089` | `InvalidCalendar` | Calendario cuyo título, campos, color, filtros o recurso no son campos de la tabla, cuyo inicio no es una fecha (o un `DateOnly` y un `TimeOnly`), cuyo fin no tiene el tipo del inicio (o `TimeOnly` con hora aparte) o cuya duración no es `int` | — |
| `DF0090` | `InvalidKanban` | Kanban cuyas columnas salen de un campo que no es un enumerado ni tiene `[TableRelation]`, o es calculado; columnas o límites que no son valores del enumerado, o un campo de orden que no es `int` | — |
| `DF0091` | `InvalidGantt` | Gantt cuyo inicio y fin no son fechas del mismo tipo, con un avance que no es numérico, sin clave con la que enlazar tareas cuando hay padre o dependencias, o con un padre o una tabla de dependencias cuyos campos no tienen el tipo de la clave | — |
| `DF0092` | `UntranslatedMessage` | Solo del analizador, aviso: una excepción para el usuario (`PlatformException` y derivadas) con el mensaje escrito tal cual (literal, interpolado o concatenado) en vez de `T("…", argumentos)`; ver [Idiomas](languages.md) | ✓ |
| `DF0100` | `InvalidVirtualTable` | Tabla virtual (`[Table(…, Type = TableType.Virtual)]`) con lo que solo tiene una tabla de PostgreSQL: campos calculados o FlowFilter, `[Media]`, autoincrementales, series numéricas, extensiones de tabla o adjuntos, o usada por una página API, un diagrama, un calendario, un kanban, un Gantt o un widget; ver [Tablas virtuales](sdk/virtual-tables.md#tablas-virtuales-y-orígenes) | — |
| `DF0101` | `InvalidActionFile` | Acción con más de un parámetro `ActionFile`, con `MaxFileSize` que no es positivo, o con `Accept`/`MaxFileSize` sin recibir archivo | — |
| `DF0110` | `InvalidIndex` | Clave secundaria (`[Index]`, `[Unique]`) sin campos, con un campo que no es columna de la tabla o repetido, el mismo índice dos veces o en una tabla virtual; ver [Claves secundarias](data.md#claves-secundarias) | — |
| `DF0111` | `InvalidOpensCard` | `list.OpensCard<T>(campo)` fuera de una lista, junto a `CardPage<T>()`, hacia algo que no es una ficha instalada, o con un campo que no tiene el tipo de la clave de la ficha; ver [Direcciones](sdk/pages.md#direcciones-navegación-y-guardado) | — |
| `DF0112` | `InvalidActionOptions` | Una acción recibe una fila de una tabla que no es virtual (ni su propia tabla), de una extensión de tabla, o más de unas opciones; ver [Acciones que piden datos](sdk/actions.md#acciones-que-piden-datos) | — |
| `DF0113` | `InvalidJsonField` | Un campo JSON (`JsonDocument`, `jsonb`) como clave, relación, calculado, FlowFilter, `[Unique]` o en un `[Index]`; se filtra por sus claves; ver [Campos JSON](data.md#campos-json-jsonb) | — |
| `DF0130` | `InvalidMaxLength` | `[MaxLength]` en un campo que no es texto o con una longitud que no es positiva; ver [Propiedades de campo](data.md#propiedades-de-campo) | ✓ |
| `DF0131` | `InvalidValueLimit` | `[MinValue]`/`[MaxValue]` en un campo que no es numérico ni fecha, con un valor que no encaja con su tipo (un `double` con decimales en un entero, un texto que no se lee) o con el mínimo mayor que el máximo | ✓ |
| `DF0132` | `InvalidDecimalPlaces` | `[DecimalPlaces]` fuera de `decimal`/`double`, con el mínimo mayor que el máximo o con más de 18 decimales | ✓ |
| `DF0133` | `InvalidFieldRule` | `[NotBlank]` en un campo que no es texto o que es calculado o FlowFilter, `[BlankZero]` en uno que no es numérico, o `[Secret]` en uno que no es texto guardado (calculado, FlowFilter, clave, relación o en una tabla virtual) o publicado en una página API; ver [Campos secretos](data.md#campos-secretos) | ✓ |
| `DF0134` | `PageRangeOutsideTable` | El `Range(min, max)` de un campo en una página se sale del `[MinValue]`/`[MaxValue]` de la tabla | — |
| `DF0135` | `TestFieldWithName` | Solo analizador: `TestField` llamado con el nombre del campo como argumento (`TestField(Code, nameof(Code))`); el nombre sale de la expresión, ver [Acceso a datos](sdk/data-access.md) | ✓ |
| `DF0170` | `InvalidEnumValue` | Un `ExtensibleEnum` que no es una clase sellada, no deriva de `ExtensibleEnum` de sí mismo o no tiene constructor sin parámetros, o un valor que no es `public static readonly`, es nulo o reutiliza otro; ver [Enumerados extensibles](sdk/enums.md) | ✓ |
| `DF0171` | `DuplicateEnumOrdinal` | Dos valores del mismo enumerado con el mismo ordinal en un entorno (de la misma extensión o de dos) | — |
| `DF0172` | `DuplicateEnumName` | Dos valores del mismo enumerado con el mismo nombre en un entorno | — |
| `DF0173` | `InvalidEnumExtension` | `[ExtendsEnum]` en una clase que no es estática, sobre un tipo que no es un `ExtensibleEnum` (un `enum` de C# es cerrado) o sobre un enumerado que no es de una extensión instalada | ✓ |
| `DF0174` | `InvalidEnumImplementation` | `[Implements]` con algo que no es una interfaz o una `Default`/`UnknownValue` que no la implementa, `[Implementation]` con una clase abstracta o que no implementa ninguna interfaz declarada, o un valor sin implementación ni `Default` | — |
| `DF0175` | `UnknownEnumValue` | Una página (las columnas o límites de un kanban) que nombra un valor que no declara ninguna extensión instalada | — |
| `DF0250` | `InvalidReport` | Un informe sin `[Report("nombre")]`, con un nombre que no vale (minúsculas, cifras, `-`, `_`, hasta 50) o repetido en el entorno, sin constructor sin parámetros o cuyo `Dataset`/`Pdf`/`Excel` falla al declararse; ver [Informes](reports.md) | ✓ |
| `DF0251` | `InvalidReportDataItem` | Un nivel del dataset sobre algo que no es una tabla instalada, una tabla repetida, un enlace con el padre que no son igualdades entre columnas del mismo tipo, un `Take` que no es positivo o un dataset vacío | — |
| `DF0252` | `InvalidReportLayout` | Un diseño PDF o Excel con una tabla que no está en el dataset (o no en ese sitio), una columna que no es del nivel, un total sobre algo que no es un número, una imagen que no es `[Media]`, un cuerpo vacío o un nombre de hoja que no vale | — |
| `DF0253` | `InvalidReportCompute` | Una columna calculada sin nombre, con un nombre repetido o de un campo, o de un tipo que no se puede pintar ni exportar | — |
| `DF0254` | `InvalidReportField` | `RequestFilters`, `OrderBy` o `Columns` con algo que no es un campo de la tabla del nivel que se pueda filtrar, ordenar o mostrar | — |
| `DF0255` | `InvalidReportOptions` | Las opciones de un informe no son una tabla virtual (sin ser extensión de tabla) ni `NoReportOptions` | — |
| `DF0256` | `InvalidPageReport` | `[PageReport]` con algo que no es un informe instalado, en una página que no es lista ni ficha, o con un dataset cuyo primer nivel no es la tabla de la página | — |
| `DF0257` | `InvalidExcelPage` | `[Page(ExcelExport = true)]` o `ExcelImport = true` en una página que no es una lista (`ListPage`/`ListPartPage`) interna; ver [Excel desde las listas](sdk/excel-copy-company.md#excel-desde-las-listas) | ✓ |
| `DF0258` | `InvalidCopyWithCompany` | `[Table(CopyWithCompany = false)]` en una tabla que no es por empresa (`DataPerCompany = false`) o virtual; ver [Copiar empresa](sdk/excel-copy-company.md#copiar-empresa) | ✓ |
| `DF0280` | `InvalidChangeLogPart` | `ChangeLog()` en una página cuya tabla no tiene registro de cambios (virtual, extensión de tabla o con `[NoChangeLog]`) o que no es lista ni ficha; ver [Registro de cambios](sdk/change-log.md) | — |
| `DF0281` | `InvalidNoChangeLog` | `[NoChangeLog]` donde no hace nada: una tabla virtual o un campo sin columna (calculado o FlowFilter) | ✓ |
| `DF0290` | `InvalidDependency` | Una dependencia de `[assembly: Extension(Dependencies = …)]` que no es `id` ni `id>=X.Y` (de 2 a 4 números), repetida o que nombra a la propia extensión; ver [Dependencias y versiones](sdk/create-extension.md#dependencias-y-versiones) | ✓ |
| `DF0291` | `MissingDependency` | Una dependencia que no está instalada o cuya versión es más antigua que la mínima declarada | — |
| `DF0292` | `DependencyCycle` | Extensiones que dependen unas de otras en círculo (se informa una vez por ciclo, con su recorrido) | — |
| `DF0320` | `InvalidTotal` | `Total()` en una columna que no es numérica, en una variable de página, en un campo de grupo o del panel de filtros, o en una página que no es una lista; `ShowCount()` fuera de una lista; ver [Totales de una lista](sdk/lists.md#totales-de-una-lista) | — |
| `DF0321` | `InvalidPersonalization` | `Hidden()` junto a `Locked()` en una columna o un campo, o `Hidden()` en un campo de la clave o `[Required]` (siempre se ven); ver [Personalizar una página](sdk/icons-personalization.md#personalizar-una-página) | — |
| `DF0322` | `InvalidPreview` | `Control(FieldControl.Preview)` o `list.Preview(campo)` en un campo que no es `[Media]`, o `Preview()` en una página pública; ver [Vista previa de PDF e imágenes](sdk/files.md#vista-previa-de-pdf-e-imágenes) | — |
| `DF0323` | `InvalidDatePeriod` | `GroupBy(campo, DatePeriod.X)` de un gráfico o `Period(campo, …)` de un indicador sobre un campo que no es fecha (`DateOnly`, `DateTime`, `DateTimeOffset`) o que no es de la tabla; ver [Gráficos e indicadores por periodo](sdk/role-centers.md#gráficos-e-indicadores-por-periodo-y-widgets-de-valor) | — |
| `DF0324` | `InvalidComparison` | `Compare` sin `Period`, o `Series` en un gráfico de tarta o de anillo (o sobre un campo que no es de la tabla) | — |
| `DF0325` | `InvalidValueWidget` | `ValueWidget<T>` con un `T` que no es `int`, `long`, `decimal`, `double` ni `TimeSpan` | — |
| `DF0326` | `InvalidEmbeddedPage` | `PageAccess.Embedded` en una página que no es ficha ni diagrama, o sobre una tabla de configuración; ver [Páginas incrustadas](sdk/public-embedded-pages.md#páginas-incrustadas) | — |
| `DF0460` | `InvalidUsageCategory` | `[Page<X>]` o `[Report<X>(nombre)]` con una `X` que no deriva de `UsageCategoryDefinition`, es abstracta o no está en una extensión instalada; ver [Categorías de uso propias](sdk/icons-personalization.md#categorías-de-uso) | — |
| `DF0600` | `InvalidIsolatedSubscriber` | `Isolated = true` en un suscriptor de un evento "antes" (`OnBeforeInsert`, `OnBeforeModify`, `OnBeforeDelete`, `OnBeforeRename`, `OnBeforeValidate`, `ActionEvent.OnBefore`) o de `OnAfterValidate`, donde lanzar una excepción es la forma de rechazar de un suscriptor; ver [Suscriptores aislados](sdk/events.md#suscriptores-aislados) | — |
| `DF0610` | `InvalidTelemetryEndpoint` | `[assembly: Extension(Telemetry = …)]` que no es una dirección `https` absoluta o lleva un usuario, una consulta o un fragmento; `TelemetryHeaders` que no son pares `nombre=valor` separados por comas, repiten un nombre o vienen sin `Telemetry`; ver [Telemetría](telemetry.md#para-desarrolladores-de-extensiones) | — |
| `DF0640` | `InvalidShortcutKey` | Un `[PageAction(ShortcutKey = …)]` que no son modificadores (`Ctrl`, `Shift`, `Alt`) más una tecla admitida, una letra, un dígito o una tecla de edición sin `Ctrl` ni `Alt`, `Shift` con un dígito, o un atajo que ya usan el navegador o la plataforma; ver [Atajos de teclado](sdk/actions.md#atajos-de-teclado) | — |
| `DF0641` | `DuplicateShortcutKey` | Dos acciones de una página con el mismo `ShortcutKey`, contando las que añaden sus extensiones de página | — |
| `DF0650` | `InvalidNewDialog` | `card.NewDialog(…)` nombra un campo que no está en la ficha; ver [Crear en un diálogo](sdk/pages.md#crear-en-un-diálogo-newdialog) | — |

## Tramos

Cada desarrollo toma el siguiente tramo libre de diez:

| Tramo | Área |
| --- | --- |
| `DF0001`–`DF0010` | Núcleo de metadatos (MVP) |
| `DF0011`–`DF0016` | Fase 2: acciones, relaciones y calculados, widgets y Role Centers |
| `DF0020`–`DF0029` | Subpáginas y FactBoxes; `DF0022`–`DF0028`, disposición de páginas como árbol de elementos (25/11/2026) |
| `DF0030`–`DF0039` | Multiempresa |
| `DF0040`–`DF0049` | Controles de Blueprint |
| `DF0050`–`DF0059` | Fase 3, extensibilidad |
| `DF0060`–`DF0069` | Diagramas |
| `DF0070`–`DF0079` | Autoincrementales e inserción en línea |
| `DF0080`–`DF0099` | Plataforma SaaS (15/10/2026): configuración, series numéricas, filtros, extensiones de tabla, páginas dinámicas, API, páginas públicas, calendario, kanban y Gantt |
| `DF0100`–`DF0109` | Pantallas de sistema como páginas (15/10/2026): tablas virtuales y acciones con archivo |
| `DF0110`–`DF0119` | Datos y acciones para extensiones de producto (19/10/2026): claves secundarias, campos `jsonb`, acciones con diálogo, API |
| `DF0120`–`DF0129` | Seguridad de las extensiones (03/12/2026): quién las instala, API prohibidas, referencias rotas y servicios internos; errores en tiempo de ejecución, abajo |
| `DF0130`–`DF0139` | Propiedades de campo de la tabla (12/11/2026): `[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]`, `TestField` |
| `DF0140`–`DF0149` | Búsqueda, drill-down y lookup (03/12/2026, puntos 4.1–4.3 del repaso): `DF0140`–`DF0142`; ver abajo |
| `DF0150`–`DF0159` | Campos computed (03/12/2026, punto 2.1 del repaso): `DF0150`–`DF0156`; ver abajo |
| `DF0160`–`DF0169` | Reservados por tramos a los hilos del repaso del sistema base (12/11/2026) |
| `DF0170`–`DF0179` | Enumerados extensibles (punto 2.2 del repaso, 20/11/2026): `DF0170`–`DF0175` |
| `DF0180`–`DF0189` | Relaciones con condiciones y renombrar registros (03/12/2026, puntos 2.3 y 2.5 del repaso; relaciones en código 19/12/2026): `DF0180`–`DF0187`; ver abajo |
| `DF0190`–`DF0199` | Transacciones y eventos (03/12/2026, puntos 2.6 y 3.1 del repaso): suscriptores de acción, `CommitAsync` y `ForUpdate`; ver abajo |
| `DF0200`–`DF0209` | Diálogos y triggers de página (03/12/2026, puntos 3.2 y 4.4 del repaso): `DF0200`–`DF0203` del compilador, `DF0204`–`DF0206` al preguntar; ver abajo |
| `DF0210`–`DF0219` | Reservados por tramos a los hilos del repaso del sistema base (12/11/2026) |
| `DF0220`–`DF0229` | Asistentes y diarios (03/12/2026, punto 4.5 del repaso): `DF0220`–`DF0224`; ver abajo |
| `DF0230`–`DF0239` | Reservados por tramos a los hilos del repaso del sistema base (12/11/2026) |
| `DF0240`–`DF0249` | Correo saliente (03/12/2026): `DF0240` del compilador, el resto en ejecución; ver abajo |
| `DF0250`–`DF0259` | Informes (13/11/2026): `DF0250`–`DF0256`; `DF0257`/`DF0258` Excel desde las listas y copiar empresa (20/11/2026); `DF0259` libre |
| `DF0260`–`DF0269` | Cola de trabajos ([job-queue.md](job-queue.md)) |
| `DF0270`–`DF0279` | Consultas declarativas (03/12/2026, punto 3.5 del repaso): `DF0270`–`DF0278`; ver abajo |
| `DF0280`–`DF0289` | Registro de cambios (20/11/2026): `DF0280` FactBox en una página sin registro, `DF0281` `[NoChangeLog]` sin efecto |
| `DF0290`–`DF0299` | Ciclo de vida de extensiones (13/11/2026): dependencias con versión mínima y ciclos |
| `DF0300`–`DF0309` | Kit de pruebas para extensiones (13/11/2026, punto 5.3 del repaso): errores de `DotFoundry.Testing`, abajo |
| `DF0310`–`DF0319` | Reservados a los hilos del repaso del sistema base (API `$batch` y webhooks) |
| `DF0320`–`DF0329` | Totales, personalización, vista previa, gráficos por periodo y páginas incrustadas (13/11/2026) |
| `DF0330`–`DF0339` | Pertenencia a la organización: errores en tiempo de ejecución, abajo |
| `DF0340`–`DF0349` | Asistente `dotnet dotfoundry new` (25/11/2026): errores de la herramienta, abajo |
| `DF0350`–`DF0359` | Centro de administración (26/11/2026): errores en tiempo de ejecución, abajo |
| `DF0360`–`DF0369` | Identidad con cualquier proveedor OpenID Connect (modo `Oidc`, 26/11/2026): errores en tiempo de ejecución, abajo; `DF0365`–`DF0369` reservados |
| `DF0370`–`DF0379` | Galerías de extensiones NuGet (03/12/2026): errores en tiempo de ejecución, abajo; `DF0378`/`DF0379` libres |
| `DF0380`–`DF0389` | Solidez (03/12/2026): bucles de suscriptores, errores no previstos, límites, jobs, API y copias; errores en tiempo de ejecución, abajo |
| `DF0390`–`DF0399` | Inicio de sesión y dirección pública (03/12/2026): errores en tiempo de ejecución, abajo |
| `DF0400`–`DF0409` | Marca de la instancia (04/12/2026): errores en tiempo de ejecución, abajo |
| `DF0410`–`DF0419` | Lista blanca de API de las extensiones (08/12/2026): errores de ejecución, abajo; `DF0413`–`DF0419` libres |
| `DF0420`–`DF0429` | Cuotas por organización (08/12/2026): errores en tiempo de ejecución, abajo |
| `DF0430`–`DF0439` | Depuración y feed de símbolos (08/12/2026): errores de ejecución, abajo |
| `DF0440`–`DF0449` | Contenedor por entorno (08/12/2026): errores en tiempo de ejecución, abajo |
| `DF0450`–`DF0459` | Depuración en vivo (08/12/2026): errores en tiempo de ejecución, abajo |
| `DF0460`–`DF0469` | Categorías de uso propias de las extensiones (16/12/2026): `DF0460` |
| `DF0470`–`DF0479` | Libre |
| `DF0480`–`DF0489` | Iconos (16/12/2026): iconos de serie tipados e iconos de extensión; ver abajo |
| `DF0490`–`DF0499` | Tablas de metadatos (16/12/2026): errores en tiempo de ejecución, abajo; `DF0491`–`DF0499` libres |
| `DF0500`–`DF0509` | Libre |
| `DF0510`–`DF0519` | Almacenes de ficheros (2026-12-16): almacenes de extensiones, migraciones y lista blanca de red privada; ver abajo |
| `DF0520`–`DF0529` | Publicación de desarrollo (2026-12-19): errores de la instancia y de la herramienta, abajo; `DF0525`–`DF0529` libres |
| `DF0530`–`DF0539` | Resiliencia transaccional (2026-12-19): fallos transitorios de la base de datos, reintentos de jobs y peticiones idempotentes de la API; errores de ejecución, abajo; `DF0535`–`DF0539` libres |
| `DF0540`–`DF0549` | Reglas de validación (2026-12-21): `IValidations<T>` e `IPageValidations<T>`, `DF0540`–`DF0543`; ver abajo |
| `DF0550`–`DF0559` | Correo de la instancia, recuperación de la cuenta, llaves de acceso, credenciales de clientes API y ajustes de inicio de sesión (2026-12-20): errores de ejecución, abajo; `DF0559` libre |
| `DF0560`–`DF0569` | Errores recogidos (2026-12-20): errores con registro, campo y acciones, recogidos y arreglados; ver abajo |
| `DF0570`–`DF0579` | Notificaciones (2026-12-20): avisos de página y notificaciones de usuario; ver abajo |
| `DF0580`–`DF0589` | Ayuda de campos y búsquedas (2026-12-20): el analizador de ayuda emergente y las búsquedas y fichas modales desde código; ver abajo |
| `DF0590`–`DF0599` | Cambios incompatibles (2026-12-20): comparar una extensión con su versión anterior; ver abajo; `DF0598`–`DF0599` libres |
| `DF0600`–`DF0609` | Ejecución protegida (2026-12-20): trabajo protegido, suscriptores aislados y acciones sin commits; ver abajo |
| `DF0610`–`DF0619` | Telemetría (2026-12-20): el destino del publicador, los eventos propios de la extensión y el permiso del personal; ver abajo; `DF0614`–`DF0619` libres |
| `DF0620`–`DF0629` | Servidor MCP (2026-12-20): llamadas a herramientas del servidor MCP del entorno; ver abajo; `DF0624`–`DF0629` libres |
| `DF0630`–`DF0639` | Endurecimiento de seguridad (2026-12-21): servicios de seguridad sustituidos, límite de credenciales, pruebas de los tokens de desarrollo, sandboxes aislados, redes de los contenedores, enlaces incrustados y proxies de confianza; ver abajo; `DF0637`–`DF0639` libres |
| `DF0640`–`DF0649` | Tablas temporales, ventanas de progreso y atajos de acciones (2026-12-21): `DF0640`–`DF0641` del compilador, `DF0642`–`DF0644` en ejecución; ver abajo; `DF0645`–`DF0649` libres |
| `DF0650`–`DF0659` | Registros nuevos en un diálogo (2026-12-22): `DF0650` del compilador; `DF0651`–`DF0659` libres |
| `DF0660`–`DF0669` | Sesiones activas (2026-12-24): cerrar sesiones; ver abajo; `DF0662`–`DF0669` libres |
| `DF0670`– | Libre: el siguiente desarrollo que necesite códigos |

## Kit de pruebas (`DF0300`–`DF0309`)

No los produce el compilador sino el kit de pruebas `DotFoundry.Testing` ([Pruebas de extensiones](extension-testing.md)):
salen en una `DotFoundryTestException` (con la propiedad `Code`) que hace fallar la prueba con un mensaje que dice qué
falta. Las constantes están en `src/DotFoundry.Testing/DotFoundryTestException.cs` (`DotFoundryTestErrors`).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0300` | `DatabaseUnavailable` | No hay PostgreSQL para la prueba (`DOTFOUNDRY_TEST_PG` vacía y sin `UseConnectionString`): la prueba se **salta** con este mensaje, no falla |
| `DF0301` | `ExtensionInvalid` | La extensión no compila como modelo (el mensaje lleva los errores `DF` del compilador) o su `.nupkg` no pasa la validación de *Extensions* |
| `DF0302` | `DependencyMissing` | La extensión depende de otra (`Dependencies` de `[Extension]`) que no se añadió con `AddExtension` |
| `DF0303` | `PageUnknown` | La página no está en el modelo, no es del tipo que se pide (una lista abierta como ficha) o la acción no pidió abrir esa página |
| `DF0304` | `FieldNotOnPage` | El campo no está en la página o está oculto para la fila (su `Visible` o el de su grupo) |
| `DF0305` | `FieldNotEditable` | El campo no se puede editar en la página: `ReadOnly`, calculado, variable, autoincremental, clave de una fila ya insertada o su regla `Editable` sobre la fila guardada |
| `DF0306` | `ActionUnavailable` | La página no tiene esa acción, o está oculta o deshabilitada para la fila o la selección; o un aviso no tiene un botón con ese texto, o el botón no ejecuta código |
| `DF0307` | `ActionDenied` | Quien actúa en la sesión no puede ejecutar la página o la acción, o no puede insertar o modificar la fila |
| `DF0308` | `ActionOptionsMissing` | La acción pide opciones (su diálogo) y la prueba no las rellenó |
| `DF0309` | `RecordNotFound` | La fila no existe para la sesión (otra empresa, filtrada) o ninguna fila de la lista cumple la condición de `Select` |

## Pertenencia a la organización (`DF0330`–`DF0339`)

No lo produce el compilador: sale en el mensaje de un permiso denegado (`PermissionDeniedException`). La constante está en
`src/DotFoundry.Runtime/Environments/EnvironmentMembership.cs` (`MembershipErrors`).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0330` | `NotMember` | La persona no es miembro de la organización del cliente del entorno (o la organización está bloqueada): no puede nada en él |
| `DF0331`–`DF0337` | — | Retirados con las licencias de extensiones; no se reutilizan |

## Centro de administración (`DF0350`–`DF0359`)

No los produce el compilador: salen en el mensaje de un permiso denegado o de un error de negocio en el
[centro de administración](admin-center.md) y en las pantallas de seguridad. Las constantes están en
`src/DotFoundry.Runtime/Environments/AdminCenter.cs` (`AdminCenterErrors`).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0350` | `NoAccess` | Quien actúa no entra en el centro de administración (no es personal de la plataforma ni propietario de ninguna organización) |
| `DF0351` | `NotYourOrganization` | La organización no es de quien actúa, o la operación es solo del personal de la plataforma (crear o borrar organizaciones, roles y conjuntos compartidos) |
| `DF0352` | `StaffOnlyBySuper` | Un técnico intenta cambiar o borrar a un superadministrador o a otro técnico |
| `DF0353` | `LastOwner` | Quitar, rebajar o borrar a la persona dejaría la organización sin propietario |
| `DF0354` | `ManagedByProvider` | Con organizaciones externas (modo Oidc con `Claims:Organizations`), las personas y sus organizaciones (miembros, nombres, bloqueos, altas) se cambian en el proveedor de identidad. Antes `ManagedByHub` |
| `DF0355` | `ProductionDelete` | Un propietario intenta borrar un entorno de producción |
| `DF0356` | `PlatformRole` | Se intenta asignar un rol de la plataforma (`Administrator`, `Technician`, `Anonymous`) en una organización o un entorno |
| `DF0357` | `ClientEnvironment` | Un cliente de la API de una organización pide un entorno de otra (403), o se le da uno que no es de la suya |

## Identidad OIDC (`DF0360`–`DF0369`)

No los produce el compilador: salen al arrancar el host, en la pantalla de inicio de sesión (`/account/login?failed=DF036x`)
o en las pantallas de seguridad con [cualquier proveedor OpenID Connect](security.md#identidad-externa-cualquier-proveedor-openid-connect).
Las constantes están en `src/DotFoundry.Security/Services/ExternalUsers.cs` (`IdentityErrors`).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0360` | `OidcMisconfigured` | `DotFoundry:Identity:Mode=Oidc` sin `Oidc:Authority` o sin `Oidc:ClientId`, o con una autoridad que no es `https://` fuera de desarrollo: el host no arranca |
| `DF0361` | `ProviderUnavailable` | No se pudo leer la configuración del proveedor, falló el canje del código o el `id_token` no se pudo validar |
| `DF0362` | `UserNotAllowed` | Con `NewUsers=Existing` no hay usuario con ese correo, el dominio del correo no está en `AllowedEmailDomains` o el usuario está bloqueado |
| `DF0363` | `SubjectConflict` | El correo ya está enlazado a otra identidad (otro `sub`), existe un usuario con ese correo pero el proveedor no lo da por verificado, o el token no trae identificador o correo |
| `DF0364` | `ExternalPasswords` | Se intenta poner una contraseña local con inicio de sesión externo (Oidc) |
| `DF0365`–`DF0369` | — | Reservados |

## Asistente de extensiones (`DF0340`–`DF0349`)

No los produce el compilador sino la herramienta `dotnet dotfoundry new` ([Crear una extensión](sdk/create-extension.md)):
salen en la consola como `error DF0340: …` y la orden termina con código 1 (2 con `DF0347`). Las constantes están en
`tools/DotFoundry.Cli/CliErrors.cs` (`CliErrors`). Una respuesta no válida a una pregunta no es un error: se vuelve a preguntar.

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0340` | `InvalidName` | El nombre del proyecto no es un espacio de nombres de C# (`Contoso.Sales`), o el nombre visible, el editor o la descripción están vacíos |
| `DF0341` | `InvalidId` | El id no son minúsculas y dígitos separados por `.`, `-` o `_`, pasa de 63 caracteres o es de la plataforma (`dotfoundry.*`) |
| `DF0342` | `InvalidVersion` | La versión de la extensión o la de `--dotfoundry-version` no es `mayor.menor.revisión` (con un cuarto número opcional) |
| `DF0343` | `OutputNotEmpty` | La carpeta de destino ya existe y tiene algo dentro |
| `DF0344` | `TemplateFailed` | La plantilla no está junto a la herramienta, no se pudo ejecutar `dotnet` o `dotnet new` falló (el mensaje lleva su salida) |
| `DF0345` | `InvalidSource` | El origen de paquetes (`new --source`, `check --source`) no es una dirección http(s) ni una carpeta que exista |
| `DF0346` | `MissingName` | Sin preguntas (`--yes` o la entrada redirigida) no se dio el nombre |
| `DF0347` | `InvalidArguments` | Orden u opción desconocida, opción sin su valor, un `true`/`false` mal escrito o un segundo nombre |
| `DF0348` | `CheckFailed` | `dotnet dotfoundry check`: no encuentra el proyecto de la extensión (ninguno o varios), la compilación falla, o el ensamblado no existe, no es de .NET o no tiene `[Extension]` (los errores del modelo salen con su propio código `DF`) |
| `DF0349` | `SymbolsFailed` | `dotnet dotfoundry symbols`: no hay cliente de API (`--client-id`/`DOTFOUNDRY_CLIENT_ID` y `DOTFOUNDRY_CLIENT_SECRET`), no se llega a la instancia o rechaza al cliente, o la carpeta del proyecto no existe |

## Seguridad de las extensiones (`DF0120`–`DF0129`)

No los produce el compilador sino la plataforma al subir, validar o ejecutar una extensión (`ExtensionSecurityErrors`,
`src/DotFoundry.Runtime/Extensions/ExtensionSecurityErrors.cs`; ver [security.md](security.md#extensiones-código-de-confianza)).

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0120` | `AdministratorsOnly` | Alguien que no es del personal de la plataforma (`Administrator`) sube, valida, instala, actualiza, desinstala o borra un paquete, o lo instala desde una galería |
| `DF0121` | `ForbiddenApi` | La validación encuentra en el paquete una API fuera de la lista blanca de las extensiones ([seguridad](security.md#lista-blanca-de-api-de-las-extensiones)): acceso directo a la base de datos (Npgsql, EF Core), archivos, procesos, variables de entorno, hilos, carga de ensamblados, reflexión que invoca, código inseguro o nativo; un ensamblado del paquete con un nombre reservado (`System.*`, `Microsoft.*`, `DotFoundry.*`, una biblioteca que aporta el host) o un id de extensión que empieza por `dotfoundry.` |
| `DF0122` | `BrokenReference` | El paquete llama a un tipo o un miembro que no existe en lo instalado: un cambio incompatible de la extensión de la que depende o del SDK; la validación lo rechaza en vez de fallar al ejecutarse |
| `DF0123` | `HostServiceNotAllowed` | El código de una extensión pide al contenedor un servicio interno de la plataforma que no está en el SDK |
| `DF0124` | `MetadataErrorCodes.InvalidIndirectPermission` | Del compilador de metadatos (03/12/2026): `[IndirectPermission]` sobre un tipo que no es una tabla instalada, o sin ningún permiso. Ver [security.md](security.md#permisos-en-el-código) |
| `DF0125` | `SuperuserConnection` | Aviso al arrancar (08/12/2026): la plataforma se conecta a PostgreSQL como superusuario, que se salta los roles de base de datos de los entornos. El host arranca y el centro de administración lo muestra en todos los entornos; una versión posterior lo rechazará. Ver [despliegue](deployment.md#usuario-de-la-base-de-datos) |
| `DF0126` | `OutboundErrors.Denied` | Una llamada de `IOutboundHttp` sin HTTPS, con usuario en la dirección o a una dirección privada, de loopback o de metadatos de la nube, también tras resolver el DNS o una redirección (`OutboundRequestDeniedException`) |
| `DF0127` | — | Retirado con los hosts salientes declarados (`[assembly: OutboundHost]`); no se reutiliza |
| `DF0128` | `ControlPlanePackage` | Se sube o instala un paquete en el plano de control (`admin`), o se iba a cargar uno registrado ahí: los paquetes solo corren dentro de un entorno |
| `DF0129` | `EnvironmentRoleFailed` | No se pudo crear o aplicar al arrancar el rol de base de datos propio del entorno; el entorno funciona con la conexión de la plataforma y el centro de administración muestra el motivo |

Una lectura o escritura sin permiso desde el código sigue siendo `PermissionDeniedException`, sin código, como en la interfaz.

## Transacciones y eventos (`DF0190`–`DF0199`)

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0190` | `MetadataErrorCodes.InvalidActionSubscriber` | Un suscriptor de acción (`[EventSubscriber<Página>(nameof(Acción), ActionEvent.X)]`) sobre una página que no está instalada, una acción que no existe en ella, con `Field`, con una fila de otra tabla o con un parámetro que el despachador no sabe dar | — |
| `DF0192` | `TransactionAnalyzer.CommitInsideSave` | Aviso: `CommitAsync` dentro de un gancho de tabla (`OnInsertAsync`, `OnModifyAsync`, `OnDeleteAsync`…), de una regla o reacción de validación (`Validations`) o de un suscriptor de evento de tabla; al ejecutar se niega con `PlatformException` | Sí, aviso |
| `DF0193` | `TransactionAnalyzer.ForUpdateOnAggregate` / `LockingInterceptor.ForUpdateOnAggregate` | `ForUpdate()` seguido de `Count`, `Sum`, `Any`, `GroupBy`, `Distinct` u otro agregado: aviso al escribir y `PlatformException` con el código al ejecutar | Sí, aviso |

`DF0191` y `DF0194`–`DF0199` quedan libres en el tramo. Un bloqueo agotado (`DotFoundry:Data:LockTimeout`), un interbloqueo y
un `CommitAsync` donde no toca son `PlatformException` sin código ([Otros errores](#otros-errores-en-tiempo-de-ejecución)).

## Búsqueda, drill-down y lookup (`DF0140`–`DF0149`)

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0140` | `InvalidSearchField` | `list.SearchIn(…)` con un campo que no es de la tabla de la página o que la lupa no puede buscar (calculado, variable de página, FlowFilter, `[Media]`, JSON); ver [Búsqueda, drill-down y lookup](sdk/lists.md#búsqueda-drill-down-y-lookup) | — |
| `DF0141` | `InvalidDrillDownPage` | `[Table(DrillDownPage = typeof(X))]` donde `X` no es una `ListPage` de esa misma tabla | — |
| `DF0142` | `InvalidLookupPage` | `[Table(LookupPage = typeof(X))]` donde `X` no es una `ListPage` de esa misma tabla | — |

`DF0143`–`DF0149` quedan libres. Son del compilador y no tienen regla en el analizador.

## Asistentes y diarios (`DF0220`–`DF0229`)

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0220` | `InvalidWizardState` | El estado de un `WizardPage<T>` no es una tabla virtual (`[Table("…", Type = TableType.Virtual)]`) o tiene un `TableSource`: el estado de un asistente vive solo en memoria; ver [Asistentes](sdk/wizards-journals.md#asistentes-wizardpaget) | — |
| `DF0221` | `InvalidWizard` | Un asistente sin pasos, con dos pasos del mismo caption, público o incrustado, con acciones de página (`[PageAction]`) o con subpáginas y FactBoxes | — |
| `DF0222` | `InvalidWizardStep` | Un paso sin campos ni texto, un campo en dos pasos, o un campo de sistema u obsoleto en un paso | — |
| `DF0223` | `InvalidWorksheetBatch` | `Batch<TLote>(…)` de un diario sobre un campo que no es de la clave de la línea, sin `[TableRelation<TLote>]`, o con una tabla de lotes de clave de más de un campo; ver [Diarios](sdk/wizards-journals.md#diarios-worksheetpaget) | — |
| `DF0224` | `InvalidWorksheet` | Un diario sobre una tabla virtual o una consulta, que abre una ficha (`CardPage`/`OpensCard`), con `PerUser` sobre un campo que no es `[UserCode]`, o con un campo de la clave que no rellena nadie (ni el lote, ni el usuario, ni `[AutoIncrement]`, ni una columna editable) | — |

`DF0225`–`DF0229` quedan libres. Son del compilador y no tienen regla en el analizador.

## Campos computed (`DF0150`–`DF0159`)

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0150` | `MissingComputedDefinition` | Un `[Computed]` sin definición en `IComputedFields<T>.Computed` (o la tabla no implementa la interfaz), una definición sin `Sql`/`Value`/`ValueAsync`/`Batch`, una definición de una propiedad sin `[Computed]`, o el método `Computed` lanza; ver [Campos computed](sdk/computed-fields.md) | — |
| `DF0151` | `InvalidComputedField` | Un computed definido dos veces, o `[Computed]` junto a `[Key]`, `[FlowFilterField]` o `[TableRelation]` | — |
| `DF0152` | `UntranslatableComputed` / `ComputedChecks.Untranslatable` | La expresión `Sql` usa algo que no es un campo de la tabla o pasa la fila entera a un método (compilador), o EF Core no la traduce a SQL (validación del paquete) | — |
| `DF0153` | `ComputedNotAllowedHere` | `Sql` en una tabla virtual, campos computed en una extensión de tabla, o una expresión `Sql` que usa un computed de memoria | — |
| `DF0154` | `MemoryComputedInQuery` | Un computed de memoria donde hace falta SQL: un total de lista o el origen o un filtro de un FlowField (compilador); filtrar, ordenar o consultar por él (`ListQueryException` en la lista, `PlatformException` en una consulta del código) | — |
| `DF0155` | `ComputedCycle` | Computed `Sql` que dependen unos de otros en círculo | — |
| `DF0156` | `InvalidComputedFieldsType` | `IComputedFields<T>` con un `T` que no es la propia tabla | — |

`DF0157`–`DF0159` quedan libres. Un computed de memoria que falla al leer una lista no es un error: se queda con su valor
por defecto y la lista avisa una vez («No se ha podido calcular…»); desde `CalcFieldsAsync` la excepción sigue.

## Relaciones con condiciones y renombrar (`DF0180`–`DF0189`)

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0180` | `InvalidRelationCondition` | El `When` de una relación usa algo que no son campos guardados de la fila, constantes y los operadores admitidos, o el propio campo de la relación; ver [Relaciones con condiciones y filtros](sdk/relations.md#relaciones-con-condiciones-y-filtros) | — |
| `DF0181` | `InvalidRelationFilter` | El `Where` de una relación usa algo que no son campos guardados de la fila y de la tabla relacionada, constantes y los operadores admitidos | — |
| `DF0182` | `AmbiguousRelations` | Varias relaciones en un campo y más de una sin `When` | — |
| `DF0183` | `InvalidConditionalRelation` | Una relación sin clave foránea (condicional, `LookupOnly()` o a un campo que no es único) con `OnDelete` `Cascade` o `SetNull`; `OnDelete = None` en una clave foránea; o una relación condicional en un campo de la clave | — |
| `DF0184` | `InvalidAllowRename` | `[Table(AllowRename = true)]` en una tabla que no se puede renombrar: virtual, de configuración, con clave autoincremental o sin `[Key]`; ver [Renombrar registros](sdk/relations.md#renombrar-registros) | — |
| `DF0185` | `InvalidRelationDeclaration` | `ITableRelations<T>` cuyo `T` no es la tabla; una línea para una propiedad que no es campo o sin `To<T>()`; un campo con `[TableRelation]` y además línea en `Relations`; `Base<T>()` fuera de una extensión de tabla de `T`; o `Relations` lanza una excepción | — |
| `DF0186` | `InvalidAddedRelation` | Una extensión de tabla añade una rama a un campo que no es `Extensible()`, o una rama sin `When`; o un campo `Extensible()` tiene una rama sin `When` | — |
| `DF0187` | `UnindexedRelationTarget` | Aviso en la validación del paquete: el framework comprueba una relación contra un campo de la tabla relacionada por el que no empieza ningún índice | — |

`DF0188`–`DF0189` quedan libres. Un valor que no cumple la relación activa o su `Where` es una `FieldValidationException`
junto al campo; borrar (o cambiar el valor de) una fila que referencia una relación sin clave foránea, renombrar en una
tabla que no lo permite o a una clave que ya existe son `PlatformException` sin código.

## Consultas declarativas (`DF0270`–`DF0279`)

Salen al compilar el modelo (validar o instalar la extensión), salvo `DF0277`, que es de ejecución. Ninguno tiene regla en
el analizador. Guía en [Consultas](queries.md).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0270` | `InvalidQueryRow` | La consulta no lleva `[Query("nombre")]` o el nombre no es snake_case; su `Build` lanza; la fila la usa otra consulta, está en otro ensamblado o tiene una propiedad sin `set` público o de un tipo que no puede ser columna; una `QueryRow` que ninguna consulta usa | — |
| `DF0271` | `InvalidQueryDataItem` | Sin `From`, con dos `From`, más de 8 tablas, o una tabla que no está instalada, es virtual, una extensión de tabla u otra consulta | — |
| `DF0272` | `InvalidQueryJoin` | Un `Join` sin `On` (salvo `Cross`), un `Cross` con `On`, o un `On` con campos que no son columnas o de tipos distintos | — |
| `DF0273` | `InvalidQueryColumn` | Una propiedad de la fila sin columna o con dos; un origen que no es columna de su tabla (calculado, JSON, de extensión de tabla); tipos que no encajan (`Sum` de algo que no es número, `Count` que no es `int`/`long`, una parte de fecha de algo que no es fecha); una columna que puede quedar vacía (unión `Left` o campo anulable) en un tipo no anulable | — |
| `DF0274` | `InvalidQueryFilter` | Un filtro fijo (`Where` de una tabla o de una columna) con la sintaxis de filtros mal escrita para su campo, sobre algo que no se filtra en SQL, o un campo de filtro no anulable o de otro tipo que el campo que filtra | — |
| `DF0275` | `InvalidQueryOrder` | `OrderBy` de algo que no es columna o `Top` que no es positivo | — |
| `DF0276` | `InvalidQueryPage` | Una ficha, diagrama, calendario, kanban o Gantt sobre la fila de una consulta; o una lista con ficha, `DelayedInsert`, adjuntos, registro de cambios o acceso público | — |
| `DF0277` | `QueryIsReadOnly` | En ejecución: añadir, borrar o guardar la fila de una consulta (`IDataContext.Add/Remove`, `TableService`) | — |
| `DF0278` | `InvalidQueryDrillDown` | Un `DrillDown` en algo que no es una lista, junto a una ficha (`CardPage`/`OpensCard`), hacia algo que no es una lista instalada, sin `Link` o con campos que no existen o no encajan | — |

`DF0279` queda libre. Escribir por la API en una consulta responde 405, sin código.

## Correo saliente (`DF0240`–`DF0249`)

`DF0240` sale al compilar el modelo; el resto, al encolar o al enviar (en el último error del correo de la bandeja). Ninguno
tiene regla en el analizador. Guía en [Correo saliente](email.md).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0240` | `MetadataErrorCodes.InvalidEmailAccountField` | `[EmailAccountCode]` en un campo que no es de texto | — |
| `DF0241` | `EmailErrors.NoAccount` | Encolar sin buzón y sin buzón por defecto en el entorno | — |
| `DF0242` | `EmailErrors.AccountNotAvailable` | Encolar en un buzón que no existe o está deshabilitado | — |
| `DF0243` | `EmailErrors.InvalidAddress` | Un destinatario o `ReplyTo` que no es una dirección válida, o un correo sin destinatarios | — |
| `DF0244` | `EmailErrors.AttachmentsTooLarge` | Los adjuntos de un correo pasan de `DotFoundry:Email:MaxAttachmentBytes` (25 MB) | — |
| `DF0245` | `EmailErrors.AccountMisconfigured` | Al enviar: al buzón le falta el servidor SMTP o el inquilino, cliente o secreto de Graph | — |
| `DF0246` | `EmailErrors.SecretUnreadable` | Al enviar: la contraseña o el secreto no se puede descifrar (se perdieron las claves de Data Protection); hay que volver a escribirlo | — |
| `DF0247` | `EmailErrors.SendFailed` | Al enviar: el servidor rechazó el correo o no respondió; el texto lleva su respuesta | — |

`DF0248` y `DF0249` quedan libres.

## Cola de trabajos (`DF0260`–`DF0269`)

`DF0260`–`DF0262` salen al compilar el modelo; `DF0263` y `DF0264`, al preparar, ejecutar o buscar una entrada (en la
página, en `IJobQueue` o en el último error de la entrada). Ninguno tiene regla en el analizador. Guía en
[Cola de trabajos](job-queue.md).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0260` | `MetadataErrorCodes.InvalidJobParameter` | Un `[JobParameter]` con un nombre que no empieza por letra, con caracteres fuera de letras, cifras, `_` y `-`, de más de 50, o repetido | — |
| `DF0261` | `MetadataErrorCodes.InvalidJobRetry` | `[Job]` con `MaxAttempts` menor que 1, o `RerunDelaySeconds` o `TimeoutMinutes` negativos | — |
| `DF0262` | `MetadataErrorCodes.InvalidJobCategory` | `[Job(Category = …)]` que no son mayúsculas, cifras y guiones (hasta 20) | — |
| `DF0263` | `JobQueueErrors.EntryNotRunnable` | La entrada no se puede preparar ni ejecutar: el job no está instalado, falta la empresa en un job por empresa (o sobra en uno del entorno), una recurrente sin días ni cron, un cron o una zona que no valen, un parámetro obligatorio vacío o la entrada ya caducó | — |
| `DF0264` | `JobQueueErrors.EntryNotFound` | `IJobQueue` con el id de una entrada que no existe | — |

`DF0265`–`DF0269` quedan libres.

## Diálogos y triggers de página (`DF0200`–`DF0209`)

`DF0200`–`DF0203` salen al compilar el modelo; `DF0204`–`DF0206`, al preguntar al usuario (`PlatformException` con el código
en el mensaje). Ninguno tiene regla en el analizador. Guía en [Diálogos y triggers de página](dialogs-triggers.md).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0200` | `MetadataErrorCodes.InvalidPageTrigger` | `IOnOpenPage`, `IOnNewRecord<T>` o `IOnQueryClosePage<T>` en un FactBox, una página API, un diagrama, un calendario, un kanban o un Gantt, o con otra tabla que la de la página | — |
| `DF0201` | `MetadataErrorCodes.InvalidAssistEdit` | `.AssistEdit("M")` sin un `void`/`Task M(T, PageContext)` en la clase, en un tipo de página que no edita, o en un campo de solo lectura, variable, calculado o autoincremental | — |
| `DF0202` | `MetadataErrorCodes.InvalidPageState` | `[PageState]` estático, sin `get` y `set` públicos, que también es `[PageVariable]`, o fuera de una clase de página | — |
| `DF0203` | `MetadataErrorCodes.InvalidPageCondition` | `.Visible("M")` o `.Editable("M")` sin un `bool M()` ni `bool M(T)` en la clase que los coloca | — |
| `DF0204` | `DialogErrors.NoUser` | Se pregunta sin un usuario delante (la API, un job, un webhook, una prueba sin respuestas); el mensaje dice la pregunta | — |
| `DF0205` | `DialogErrors.AfterWrite` | Se pregunta después de escribir en la base de datos dentro de la transacción | — |
| `DF0206` | `DialogErrors.NoAnswer` | La pregunta quedó sin respuesta (`DotFoundry:Dialogs:Timeout`, 10 minutos) o se cerró la pestaña: lo que la esperaba se revierte | — |

`DF0207`–`DF0209` quedan libres.

## Solidez (`DF0380`–`DF0389`)

Errores en tiempo de ejecución que protegen a la plataforma de una extensión o un cliente que se desmanda
(`HardeningErrors`, `src/DotFoundry.Data/HardeningErrors.cs`). El código va al final del mensaje.

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0380` | `SaveCascade` | Los suscriptores «después» de un guardado siguen cambiando filas tras 10 vueltas seguidas: la transacción se deshace |
| `DF0381` | `UnexpectedError` | Una excepción no prevista en el código de una extensión (acción, disparador, variable de página): la página sigue abierta y el aviso lleva el id con el que se busca en el registro |
| `DF0382` | `ConcurrentChange` | Otra sesión cambió el registro mientras una acción lo modificaba |
| `DF0383` | `DatabaseError` | Un error de la base de datos en una acción (restricción, tipo, tiempo de espera) que no traduce ninguna regla |
| `DF0384` | `TooManyRows` | Una operación masiva (borrar la selección o todo lo que cumple el filtro) afecta a más de `TableService.MaxBulkRows` (10.000) filas |
| `DF0385` | `JobOverlap` | Ya no sale (03/12/2026): con la [cola de trabajos](job-queue.md) una entrada en proceso no se vuelve a tomar, así que no se solapa consigo misma |
| `DF0386` | `JobTimeout` | Un job de una extensión superó el tiempo máximo de su entrada (`[Job(TimeoutMinutes = …)]`, 60 por defecto) y se canceló |
| `DF0387` | `RateLimited` | Un cliente de la API superó `DotFoundry:Api:RequestsPerMinute` (600): 429 con `Retry-After` |
| `DF0388` | `SnapshotFailed` | No se pudo copiar la base de un entorno de producción antes de actualizar una extensión: la actualización no se hace |

## Inicio de sesión y dirección pública (`DF0390`–`DF0399`)

`AuthenticationErrors` (`src/DotFoundry.Security/Services/SignInProtection.cs`; ver [security.md](security.md)).

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0390` | `TooManyAttempts` | Demasiados intentos fallidos desde la misma dirección IP (20 en 15 minutos): espera unos minutos |
| `DF0391` | `InvalidTwoFactorCode` | El código de la verificación en dos pasos (o el de recuperación) no es correcto |
| `DF0392` | `MustChangePassword` | La contraseña la puso un administrador y hay que cambiarla antes de entrar |
| `DF0393` | `InvalidPublicUrl` | `DotFoundry:PublicUrl` no es una dirección absoluta http(s): el host no arranca |
| `DF0394` | `ClientRevoked` | El token de un cliente de la API ya no vale: el cliente se borró o cambiaron sus roles o entornos después de emitirlo (403) |

## Correo de la instancia y recuperación de la cuenta (`DF0550`–`DF0559`)

`SystemEmailErrors` (`src/DotFoundry.Runtime/Email/SystemEmailService.cs`), `AccountRecoveryErrors`
(`src/DotFoundry.Security/Services/AccountRecovery.cs`), `PasskeyErrors` (`src/DotFoundry.Security/Services/AccountPasskeys.cs`) y `ApiCredentialErrors` (`src/DotFoundry.Security/Services/ApiClientService.cs`); ver [Correo de la instancia](email.md#correo-de-la-instancia) y
[Contraseñas olvidadas y enlaces de bienvenida](security.md#contraseñas-olvidadas-y-enlaces-de-bienvenida).

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0550` | `NotConfigured` | Hay que enviar un correo de sistema (un enlace desde la ficha de un usuario, la prueba de una plantilla) y la instancia no tiene una cuenta de correo activa con un remitente válido |
| `DF0551` | `InvalidTemplate` | Guardar una plantilla de correo de sistema con el asunto o el cuerpo vacíos, o con un marcador que la plantilla no tiene |
| `DF0552` | `LinkInvalid` | Un enlace para restablecer la contraseña o de bienvenida que ya se usó, caducó, está incompleto o es de un usuario bloqueado |
| `DF0553` | `Throttled` | Demasiadas peticiones de «¿Has olvidado tu contraseña?» para la misma dirección (5 por hora) o desde la misma dirección IP (20 por hora): se ignoran y quedan en el registro; la pantalla responde como siempre |
| `DF0554` | `PasskeyErrors.Rejected` | No se pudo usar una llave de acceso: la petición del navegador se canceló, la llave es de otro sitio o de otra cuenta o no está registrada, o la cuenta está bloqueada ([Llaves de acceso](security.md#llaves-de-acceso-passkeys)) |
| `DF0555` | `PasskeyErrors.Limit` | Añadir una undécima llave de acceso a una cuenta, un nombre de llave de más de 100 caracteres, o usar una llave de acceso con las llaves desactivadas en *Sign-in Settings* |
| `DF0556` | `ApiCredentialErrors.Inactive` | Un cliente API usó el secreto de una credencial revocada o caducada: la petición de token recibe `invalid_client`, y un token que obtuvo antes recibe 403 ([Credenciales y rotación](security.md#credenciales-y-rotación)) |
| `DF0557` | `ApiCredentialErrors.Limit` | Añadir una undécima credencial activa a un cliente API, o una que dure más que el máximo de *Sign-in Settings* (dos años por defecto) |
| `DF0558` | `SignInSettingsErrors.ProviderMfaMissing` | Con un proveedor externo y *Require a Second Factor at the Provider* activado, el token del proveedor no trae ningún valor `amr` aceptado: la pantalla de inicio de sesión lo dice ([Ajustes de inicio de sesión](security.md#ajustes-de-inicio-de-sesión)) |

## Marca de la instancia (`DF0400`–`DF0409`)

`BrandingErrors` (`src/DotFoundry.Runtime/Branding/BrandingErrors.cs`): al guardar la página *Branding* del Admin
center; ver [ui.md](ui.md#marca-desde-el-admin-center).

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0400` | `InvalidBranding` | Un icono que no es de Lucide, un color que no es `#rrggbb` o una dirección del icono de pestaña que no es ni un archivo del host (`/…`) ni `https` |
| `DF0401` | `InvalidThemeVariables` | Las variables del tema no se pueden leer o tienen algo distinto de declaraciones `--nombre: valor` en bloques `:root` o `.dark` con valores simples (sin otros selectores, reglas ni `url(`) |

## Lista blanca de API de las extensiones (`DF0410`–`DF0419`)

`ExtensionSecurityErrors` (`src/DotFoundry.Runtime/Extensions/ExtensionSecurityErrors.cs`); ver
[seguridad](security.md#lista-blanca-de-api-de-las-extensiones). `DF0121` también es un aviso del analizador en
`DotFoundry.Sdk.Analyzers`: la misma lista blanca, mientras se escribe la extensión.

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0410` | `LibraryConsentRequired` | Una biblioteca que trae el paquete usa API fuera de la lista blanca: el paquete espera en *Needs consent* hasta que el personal de la plataforma dé su consentimiento para esa versión (también es un aviso de `dotnet dotfoundry check`) |
| `DF0411` | `InvalidAllowedApi` | Una entrada de `DotFoundry:Extensions:AllowedApis` no es `namespace:`, `type:` o `member:` seguido de un nombre: el host no arranca |
| `DF0412` | `UnrestrictedMode` | Aviso al arrancar: la instancia funciona con `DotFoundry:Extensions:Unrestricted`, así que los hallazgos de la lista blanca solo son avisos |

## Cuotas por organización (`DF0420`–`DF0429`)

`QuotaErrors` (`src/DotFoundry.Runtime/Quotas/QuotaOptions.cs`); solo con `DotFoundry:Quotas:Enabled`, ver [quotas.md](quotas.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0420` | `EnvironmentLimit` | Crear o copiar un entorno por encima de los entornos de producción o sandbox del plan de la organización |
| `DF0421` | `ReadOnly` | Guardar un registro nuevo o modificado de una tabla de extensión, o subir un archivo, en una organización por encima de su almacenamiento tras el periodo de gracia |
| `DF0422` | `TierNotAllowed` | Un propietario elige un nivel mayor que el máximo de su plan |
| `DF0423` | `RateLimited` | Un entorno recibió en un minuto más peticiones de las que permite su plan: 429 con `Retry-After` |
| `DF0424` | `Unknown` | El plan o el nivel no existe |

## Depuración y feed de símbolos (`DF0430`–`DF0439`)

`SymbolFeedErrors` (`src/DotFoundry.Runtime/Extensions/Symbols/SymbolFeedErrors.cs`); ver [debugging.md](debugging.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0430` | `MissingSymbols` | Aviso en el informe de validación: un ensamblado del paquete no tiene símbolos (ni PDB incrustado ni un `.pdb` que le corresponda); el paquete sigue siendo válido |
| `DF0431` | `FeedNotAllowed` | El cliente de API no puede usar el feed de símbolos del entorno: ninguno de sus roles puede abrir la página Symbol packages (403) |

`DebugErrors` (`src/DotFoundry.Runtime/Debugging/DebuggingOptions.cs`) y la herramienta (`CliErrors`):

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0432` | `NotAvailable` | La depuración está desactivada en la instancia (`DotFoundry:Debugging:Enabled`), o la sesión de depuración no está abierta en este proceso |
| `DF0433` | `NotAllowed` | El usuario no puede abrir Debug sessions, depura otros usuarios, clientes o trabajos sin Active sessions, es personal de la plataforma sin el consentimiento del propietario, o pide la cabecera de depuración de otro usuario |
| `DF0434` | `DebugModeOff` | Una sesión de depuración en un entorno de producción que no está en modo depuración |
| `DF0435` | `NotInstrumented` | Aviso en el registro: un ensamblado de un paquete no tiene símbolos o no se pudo instrumentar; se ejecuta pero no se graba |
| `DF0436` | `SnapshotNotYours` | Descargar la instantánea de una sesión de depuración que abrió otra persona |
| `DF0437` | `HeaderIgnored` | Aviso en el registro: una petición llevaba una cabecera `DotFoundry-Debug` que no es de quien llama; no se graba |
| `DF0438` | `TooManySessions` | El entorno ya tiene `MaxSessionsPerEnvironment` sesiones de depuración abiertas |
| `DF0439` | `DebugFailed` | `dotnet dotfoundry debug`: la instantánea no existe, no se puede leer o tiene un formato desconocido |

## Contenedor por entorno (`DF0440`–`DF0449`)

`HostingErrors` (`src/DotFoundry.Runtime/Hosting/HostingOptions.cs`); ver [hosting.md](hosting.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0440` | `NoProvider` | Se crea o se mueve un entorno a un contenedor pero `DotFoundry:Hosting:Provider` no está configurado |
| `DF0441` | `StartFailed` | El proveedor (Docker) no pudo inspeccionar, crear, arrancar, detener o eliminar el contenedor de un entorno; el mensaje lleva la respuesta de Docker |
| `DF0442` | `NotReady` | El contenedor de un entorno no respondió dentro de `DotFoundry:Hosting:StartTimeout`: la petición recibe 503 con `Retry-After` |
| `DF0443` | `WorkerConfiguration` | Un proceso arrancado como contenedor de un entorno sin `DotFoundry:Hosting:Database`, o su entorno no existe o no está activo: no arranca |
| `DF0444` | `NoImage` | El proveedor Docker no tiene ni un contenedor plantilla que pueda inspeccionar ni `DotFoundry:Hosting:Docker:Image` |
| `DF0445` | `MoveNotAllowed` | Mover un entorno sin ser personal de la plataforma, un entorno que no está activo, o adonde ya se ejecuta |

## Depuración en vivo (`DF0450`–`DF0459`)

`LiveDebugErrors` (`src/DotFoundry.Runtime/Debugging/DebuggingOptions.cs`); ver [debugging.md](debugging.md#depuración-en-vivo-en-un-sandbox).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0450` | `NotSandbox` | Se pide una sesión de depuración en vivo, o se adjunta un depurador a una, fuera de un entorno sandbox |
| `DF0451` | `TooManyStops` | Aviso en el registro (y en el depurador): una ejecución no se detuvo porque ya hay `LiveStopsPerEnvironment` o `LiveStopsPerInstance` ejecuciones detenidas |
| `DF0452` | `AttachRejected` | Un depurador no pudo adjuntarse: entorno incorrecto, sesión desconocida o cerrada, token incorrecto, una sesión que no es en vivo, u otro depurador ya adjunto |

## Iconos (`DF0480`–`DF0489`)

`MetadataErrorCodes` y el analizador del SDK (`IconAnalyzer`, `ExtensionIconsGenerator`); ver [Iconos](sdk/icons-personalization.md#iconos).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0480` | `UnknownIcon` | Un icono que no es de serie (`Icon`) ni de la extensión o de una que referencia (`ExtensionIcons`), o un icono de extensión en el paso de un asistente, que solo dibuja iconos de serie | ✓ (valores constantes) |
| `DF0481` | `IconAsText` | Solo analizador, aviso: un icono válido escrito como texto (`Icon = "check"`) en lugar de su constante; la corrección escribe `Icon.Check` | ✓ |
| `DF0482` | `InvalidIconFile` | Un archivo `Icons/*.svg` cuyo nombre no son palabras en minúscula unidas por guiones, iconos en un proyecto sin `[assembly: Extension]`, o un archivo que no es un SVG utilizable: no es XML, tiene DTD, la raíz no es `<svg>`, `viewBox` inválido, más de 64 KB o nada que dibujar tras sanearlo | ✓ (nombres de archivo) |

## Tablas de metadatos (`DF0490`–`DF0499`)

`MetadataErrorCodes` (`src/DotFoundry.Metadata/MetadataErrors.cs`); ver [Tablas de metadatos](sdk/virtual-tables.md#tablas-de-metadatos).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0490` | `VirtualTableNotQueryable` | En tiempo de ejecución: `IDataContext.Query<T>()` sobre una tabla virtual que no es de metadatos (sus filas solo vienen de su `TableSource`, a través de su página) |

## Almacenes de ficheros (`DF0510`–`DF0519`)

`FileStoreErrors` (`src/DotFoundry.Runtime/Storage/FileStoreErrors.cs`) en tiempo de ejecución y `MetadataErrorCodes`
para `DF0515`; ver [Almacenamiento de ficheros](file-storage.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0510` | `Unavailable` | El almacén de un fichero, o el que se elige, no está instalado en el entorno (se quitó su extensión) o no puede ejecutarse en este proceso |
| `DF0511` | `InvalidSettings` | Faltan ajustes de un almacén, un valor no encaja con su tipo, o el almacén no responde con ellos (*Probar conexión*, al elegirlo) |
| `DF0512` | `InUse` | Desinstalar o actualizar una extensión quitaría un almacén que el entorno usa o que aún tiene ficheros |
| `DF0513` | `MigrationRunning` | Cambiar el almacén de un entorno cuya migración de ficheros anterior sigue pendiente o en curso |
| `DF0514` | `VerificationFailed` | Durante una migración, un fichero no coincide con el tamaño y el SHA-256 de su fila, antes o después de copiarlo; se queda donde está |
| `DF0515` | `InvalidFileStore` | Compilador: un `FileStoreHandler<TSettings>` cuyo tipo de ajustes no tiene constructor público sin parámetros o tiene una propiedad que no es `string`, `bool`, `int`, `long` o `decimal` |
| `DF0516` | `InvalidPrivateAddress` | Una entrada de la lista blanca de red privada que no es una dirección IP, un rango CIDR ni un nombre de host, o que incluye direcciones de loopback o de enlace local |
| `DF0517` | `NotHere` | Copiar un entorno cuyos ficheros están en un almacén de extensión que solo funciona donde está cargado el entorno |

## Publicación de desarrollo (`DF0520`–`DF0529`)

`DF0520` y `DF0521` son de la instancia (`DeveloperPublishErrors`, `src/DotFoundry.Runtime/Extensions/Development`);
`DF0522`–`DF0524` son errores de `dotnet dotfoundry` (`CliErrors`), que salen como `error DF0522: …` con código de salida
1. Ver [Publicar en un sandbox desde el editor](developer-publish.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0520` | `NotSandbox` | Publicar desde la línea de comandos, su pantalla de aprobación o un token de desarrollo para un entorno que no es un sandbox |
| `DF0521` | `TokenRejected` | Un token de desarrollo desconocido, caducado, revocado, de otro entorno, o cuyo propietario está bloqueado o ya no es administrador de la plataforma; o un código del inicio de sesión en el navegador desconocido, caducado, ya usado o que no corresponde a su verificador PKCE |
| `DF0522` | `PublishFailed` | `dotnet dotfoundry publish`: sin destino, un `dotfoundry.json` incorrecto, `dotnet pack` ha fallado, la instancia no responde o lo rechaza, o no se ha permitido publicar en el navegador |
| `DF0523` | `PackageRejected` | `dotnet dotfoundry publish`: la comprobación ha encontrado errores (no se sube nada), o el sandbox no ha instalado el paquete (errores de validación, instalación fallida o bibliotecas pendientes de consentimiento) |
| `DF0524` | `InvalidTarget` | `dotnet dotfoundry new`: `--dev-url` no es una dirección http(s) o `--dev-environment` no es `organización/entorno` |

## Resiliencia transaccional (`DF0530`–`DF0539`)

Códigos de ejecución (`ResilienceErrors`, `src/DotFoundry.Runtime`). Ver [la API](sdk/api-pages.md#base-de-datos-ocupada-y-peticiones-repetidas)
y [la cola de trabajos](job-queue.md#intentos-tiempo-máximo-y-categorías).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0530` | `Transient` | Un bloqueo de otra sesión que dura más que el límite de espera, un interbloqueo, un fallo de serialización o un tiempo máximo de sentencia: no se guardó nada y el mismo trabajo puede salir bien si se repite. La API responde 503 con `Retry-After` |
| `DF0531` | `JobRetried` | En el log del servidor: la ejecución de un job tuvo un fallo transitorio antes de confirmar nada y se repite sin gastar un intento |
| `DF0532` | `IdempotencyMismatch` | Una `Idempotency-Key` enviada otra vez con otro método, dirección o cuerpo (422) |
| `DF0533` | `IdempotencyTooLarge` | Una `Idempotency-Key` repetida cuya primera respuesta pasaba de 1 MB y no se guardó (409): la petición se hizo; el resultado se lee con `GET` |
| `DF0534` | `IdempotencyInvalid` | Una `Idempotency-Key` vacía, de más de 255 caracteres o que no es ASCII imprimible (400) |

## Reglas de validación (`DF0540`–`DF0549`)

Códigos del compilador (`MetadataErrorCodes`). Ver [Reglas de validación](sdk/validations.md).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0540` | `InvalidValidations` | Una regla o reacción de `Validations` nombra algo que no es un campo almacenado y no de sistema de la tabla, `Base<T>()` nombra una tabla que la extensión no extiende o se usa en una página, o `Validations` lanza una excepción | — |
| `DF0541` | `PageContextInTableValidations` | Una regla o reacción de tabla usa las sobrecargas de `MustAsync` u `OnChange` con `PageContext`, que solo existen en una página | — |
| `DF0542` | `EmptyValidationRule` | `RuleFor(...)` sin ninguna comprobación | — |
| `DF0543` | `PageValidationsNotEditable` | `IPageValidations<T>` en una página cuyos campos no se pueden editar (solo pueden tenerlo fichas, listas, partes de lista y hojas de trabajo) | — |

`DF0544`–`DF0549` quedan libres. Una regla incumplida en ejecución es una `FieldValidationException` al cambiar un campo
y una `CollectedErrorsException` (`DF0560`) al guardar, con el mensaje de la regla.

## Ejecución protegida (`DF0600`–`DF0609`)

`DF0600` sale del compilador (catálogo de arriba). Códigos de ejecución (`ProtectedExecutionErrors`, `src/DotFoundry.Data`).
Ver [Errores y trabajo protegido](sdk/protected-work-errors.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0601` | `CommitInProtectedWork` | `CommitAsync` dentro de un trabajo protegido (`TryRunAsync` o un suscriptor aislado): el bloque ya no se podría deshacer si fallara |
| `DF0602` | `CommitNotAllowed` | `CommitAsync` dentro de una acción con `NoCommit = true`, de sus suscriptores o de lo que llamen |
| `DF0603` | `IsolatedSubscriberFailed` | En el log del servidor, como aviso: un suscriptor aislado falló y lo que hizo se deshizo; el guardado o la acción siguió. La entrada dice el suscriptor, su extensión y el error |

## Errores recogidos (`DF0560`–`DF0569`)

`DF0560` y `DF0561` están en `UserErrorCodes` (`DotFoundry.Sdk`), `DF0562` en `DotFoundryTestErrors`
(`DotFoundry.Testing`). Ver [Errores y trabajo protegido](sdk/protected-work-errors.md#recoger-los-errores-en-lugar-de-parar).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0560` | `Collected` | Una ejecución que recoge errores terminó con más de uno: no se guardó nada; el mensaje dice cuántos son y cita el primero, y el panel lateral (o los `details` de la API) los lista todos |
| `DF0561` | `ActionUnavailable` | El botón de un error ya no se puede ejecutar: la extensión del arreglo no está instalada o se actualizó desde el error, o la página que abre no está instalada |
| `DF0562` | `ActionDidNotFail` | Kit de pruebas: `InvokeFailingAsync` ejecutó una acción que funcionó |

## Notificaciones (`DF0570`–`DF0579`)

Códigos en tiempo de ejecución en `NotificationErrors` (`DotFoundry.Sdk`), lanzados como `PlatformException`. Ver
[Notificaciones](sdk/notifications.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0570` | `ActionUnavailable` | El botón de un aviso ya no se puede ejecutar: la extensión del manejador o la página que abre no está instalada |
| `DF0571` | `UnknownUser` | `INotifications.SendAsync` a un código de usuario que no existe |
| `DF0572` | `TooLong` | Una notificación de usuario con un mensaje de más de 500 caracteres o un detalle de más de 2.000 |
| `DF0573` | `InvalidPage` | Una notificación de usuario que abre una página que no está instalada, una ficha sin un registro guardado o una lista con un filtro sobre un campo que su tabla no tiene |

## Ayuda de campos y búsquedas (`DF0580`–`DF0589`)

`DF0580` sale solo del analizador (`MetadataErrorCodes.MissingToolTip`); `DF0581`–`DF0584` están en `DialogErrors`
(`DotFoundry.Sdk`) y los lanza como `PlatformException` una búsqueda o una ficha modal. Ver
[Elegir filas y abrir una ficha desde código](dialogs-triggers.md#elegir-filas-y-abrir-una-ficha-desde-código).

| Código | Constante | Cuándo salta | Analizador |
| --- | --- | --- | --- |
| `DF0580` | `MissingToolTip` | Solo analizador, información: un campo de tabla sin `[ToolTip]`; nunca hace fallar una compilación | ✓ |
| `DF0581` | `InvalidDialogPage` | `LookupAsync`, `LookupManyAsync` o `RunModalAsync` con una página que no está instalada en el entorno o no es de una tabla almacenada, o una tabla sin lista | — |
| `DF0582` | `UnknownLookupField` | Un filtro de búsqueda nombra un campo que la tabla de la página no tiene | — |
| `DF0583` | `UnsavedModalRecord` | `RunModalAsync` con un registro nuevo o con cambios sin guardar | — |
| `DF0584` | `DialogPageDenied` | El usuario no tiene permiso para abrir la página de una búsqueda o de una ficha modal | — |

## Cambios incompatibles (`DF0590`–`DF0599`)

`CompatibilityErrors` (`src/DotFoundry.Metadata`). `dotnet dotfoundry check` los escribe como errores, o como avisos cuando
sube la versión mayor; la validación de paquetes los lista como `WARN` al actualizar una versión instalada. Ver
[Cambios incompatibles entre versiones](sdk/breaking-changes.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0590` | `DataChange` | Una tabla o un campo almacenado de la versión anterior desaparece, cambia de tipo (salvo un entero que crece), se acorta, deja de admitir ningún valor, pasa a obligatorio o a calculado; cambia la clave primaria o `DataPerCompany`; o pasa a `[Obsoleted(Removed)]` sin haber estado `Pending` en la versión anterior. Siempre es un error |
| `DF0591` | `EnumValueRemoved` | Un valor de un enumerado propio de la extensión desaparece sin haber estado `[Obsoleted]`, o cambia su ordinal (siempre es un error) |
| `DF0592` | `EventChanged` | Desaparece un evento de integración, o una de sus propiedades desaparece o cambia de tipo |
| `DF0593` | `PageChanged` | Desaparece una página, o uno de sus elementos con nombre, campos de grupo, columnas o acciones |
| `DF0594` | `ApiChanged` | Desaparece una página API, o una de sus propiedades o acciones; una propiedad cambia de tipo o pasa a solo lectura; se desactiva insertar, modificar o borrar |
| `DF0595` | `PublicApiChanged` | Desaparece o cambia de firma un tipo o miembro público (protegido, si del tipo se puede derivar) |
| `DF0596` | `VersionTooLow` | Hay cambios `DF0591`–`DF0595` y no sube la versión mayor (la menor antes de la 1.0) |
| `DF0597` | `BaselineUnavailable` | `check` no puede leer el origen, descargar la versión anterior o compilarla con esta plataforma: un aviso, o un error con `--baseline` |

## Telemetría (`DF0610`–`DF0619`)

`DF0610` sale del compilador (catálogo de arriba). Códigos de ejecución en `TelemetryErrors` (`src/DotFoundry.Runtime`).
Ver [Telemetría](telemetry.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0611` | `InvalidEventId` | `ITelemetry<T>.LogEvent` con un id vacío, de más de 64 caracteres, con caracteres distintos de letras, dígitos, `-`, `_` y `.`, o que empieza por `DFT` (las señales de la plataforma). Se lanza como `ArgumentException`: es un error de programación |
| `DF0612` | `InvalidDimension` | `LogEvent` con más de 30 dimensiones, o un nombre de dimensión que no empieza por una letra, tiene caracteres distintos de letras, dígitos, `_` y `.`, pasa de 64 caracteres o empieza por `dotfoundry.` |
| `DF0613` | `PublisherNotAllowed` | En el log del servidor, una vez por proceso y extensión: la extensión declara un destino del publicador que el personal de la plataforma no ha permitido en el Admin center, así que no se envía nada allí |

## Servidor MCP (`DF0620`–`DF0629`)

Códigos de ejecución en `McpErrors` (`src/DotFoundry.Runtime`). Ver [Servidor MCP](mcp.md). Salvo `DF0620`, vuelven como
resultado de la herramienta (`isError: true`), para que el agente los lea y corrija la llamada.

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0620` | `UnknownTool` | `tools/call` nombra una herramienta que el servidor no tiene: un error JSON-RPC (`-32602`), no un resultado de herramienta |
| `DF0621` | `InvalidArguments` | Un argumento que la herramienta no admite, falta `id` o `record`, un `id` que no es un uuid, o un argumento de tipo equivocado (un `top` negativo, un objeto que no lo es) |
| `DF0622` | `CompanyRequired` | El entorno tiene varias empresas (o ninguna) y la llamada no lleva `company` |
| `DF0623` | `UnknownCompany` | `company` no es el nombre, el nombre para mostrar ni el id de ninguna empresa del entorno; el mensaje las lista |

## Endurecimiento de seguridad (`DF0630`–`DF0639`)

Códigos de ejecución en `SecurityHardeningErrors` (`src/DotFoundry.Runtime/Security`). Ver [Seguridad](security.md),
[Publicar en un sandbox desde el editor](developer-publish.md) y [Contenedor por entorno](hosting.md).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0630` | `SecurityReplaced` | Al arrancar: un registro posterior a `AddDotFoundrySecurity` sustituyó el usuario actual, los permisos, el autorizador de acciones de página o el acceso al Centro de administración por otra cosa; el servidor no arranca |
| `DF0631` | `CredentialAttemptsExceeded` | Más de 50 credenciales rechazadas (un 401 en cualquier petición con credenciales, o un `/connect/token` rechazado) desde una dirección en 15 minutos: 429 con `Retry-After` hasta que pasa la ventana |
| `DF0632` | `DeveloperProofRejected` | Una petición con token de desarrollo no lleva un `DotFoundry-Proof` válido: falta, es demasiado antiguo o del futuro, ya se usó o no lo firma la clave a la que se emitió el token; 401 |
| `DF0633` | `SandboxNotIsolated` | Publicar desde la línea de comandos en un sandbox que se ejecuta dentro de la instancia principal cuando se exigen sandboxes aislados (lo habitual cuando la instancia arranca contenedores de entorno); 403 |
| `DF0634` | `WorkerNetworkUnsafe` | Un contenedor de entorno se uniría a una red que llega a la API de Docker (la configurada, o todas las redes de la instancia principal); no se arranca |
| `DF0635` | `EmbedLinkUsed` | En el registro del servidor: un enlace a una página incrustada se abrió otra vez; la segunda apertura no muestra nada |
| `DF0636` | `DefaultProxyNetworks` | En el registro del servidor al arrancar en producción: se confía en las cabeceras reenviadas de todas las redes privadas porque `DotFoundry:Proxy:KnownNetworks` no está configurado |

## Tablas temporales, ventanas de progreso y atajos (`DF0640`–`DF0649`)

`DF0640` y `DF0641` salen del compilador (catálogo de arriba). `DF0642` y `DF0643` están en `TemporaryTableErrors` y
`DF0644` en `DialogErrors` (`DotFoundry.Sdk`), y se lanzan como `PlatformException`. Ver [Tablas temporales](sdk/temporary-tables.md),
[Ventanas de progreso](sdk/progress-windows.md) y [Atajos de teclado](sdk/actions.md#atajos-de-teclado).

| Código | Constante | Cuándo salta |
| --- | --- | --- |
| `DF0642` | `DuplicateKey` | Una fila añadida a una tabla temporal (`Add`, `AddRange`, `CopyFromAsync`) con una clave que ya está |
| `DF0643` | `RowNotFound` | `Get` en una tabla temporal con una clave que no está |
| `DF0644` | `ProgressCancelled` | El usuario pulsó *Cancelar* en una ventana de progreso y el código la actualizó o llamó a `ThrowIfCancelled`; el trabajo se deshace |

## Sesiones activas (`DF0660`–`DF0669`)

Salen al cerrar sesiones en [Active sessions](environments.md#sesiones-activas). Las constantes están en
`src/DotFoundry.Runtime/Debugging/SessionControl.cs` (`SessionErrors`). El código va al final del mensaje.

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0660` | `Closed` | Alguien cerró la sesión mientras trabajaba: una acción de página, una llamada de API (403, `SessionClosed`) o la ejecución de un trabajo. Lo que no había confirmado se descarta |
| `DF0661` | `OwnSession` | Alguien intenta cerrar la sesión que está usando |

## Añadir un código

1. Añade la constante en `MetadataErrorCodes` con su `<summary>` y úsala en `MetadataCompiler`.
2. Si el error se puede detectar al escribir el código, añade la regla en `DotFoundry.Sdk.Analyzers` y en
   `AnalyzerReleases.Unshipped.md`, con el mismo código.
3. Añade la fila a la tabla de arriba y, si abres tramo, a la de tramos.
4. Cubre el error con una prueba en `tests/DotFoundry.Tests` (`MetadataCompilerTests` o la del área; `AnalyzerTests` para el
   analizador).

## Otros errores en tiempo de ejecución

No llevan código `DF`, pero conviene conocerlos:

| Excepción | Dónde | Qué significa |
| --- | --- | --- |
| `MetadataException` | `MetadataCompiler` | Lista de errores `DF` |
| `DestructiveSchemaChangeException` | `SchemaSynchronizer` | Un cambio de esquema destructivo sin `[Obsoleted]` ([data.md](data.md#sincronización-del-esquema)) |
| `FieldValidationException` | Ganchos, `TableService` | Un valor rechazado en un campo; la UI lo pinta junto al campo |
| `PlatformException` | Código de negocio, `TableService` | Error de negocio que revierte la transacción y se muestra en la página |
| `PermissionDeniedException` | `IPermissions`, `TableService` | Falta un permiso RBAC |
| `DbUpdateConcurrencyException` | `TableService.SaveAsync` | Otra sesión cambió la fila (`xmin`) |
| `PlatformException` «…is being updated in a transaction done by another session» | `TableService`, `UserErrors` | Otra sesión tiene bloqueada la fila más de la espera máxima (`55P03`) o hay un interbloqueo (`40P01`) |
| `PlatformException` «You cannot commit…» | `IDataContext.CommitAsync` | Confirmar dentro de un guardado, de una validación de campo o de una transacción compartida de la API |
| `PartlyCommittedException` | `PageActionRunner` | La acción falló después de un `CommitAsync`: lo confirmado queda y la página se recarga |

## Galerías de extensiones (`DF0370`–`DF0379`)

No los produce el compilador: salen al configurar una galería en el centro de administración, al leerla o al instalar
desde ella (`PackageFeedErrors`, `PackageFeedException`; ver [galleries.md](galleries.md)). El código va al final del mensaje.

| Código | Constante | Cuándo |
| --- | --- | --- |
| `DF0370` | `NotNuGetV3` | La dirección no es un índice de servicios de NuGet v3: no devuelve JSON, le faltan el registro o la descarga, o no tiene búsqueda y se le pide listar |
| `DF0371` | `Unreachable` | La galería no responde, tarda más que `Timeout`, devuelve un error o su nombre resuelve a una red privada sin `AllowPrivateNetworks` |
| `DF0372` | `Unauthorized` | La galería pide credenciales que no tiene o rechaza las guardadas (401 o 403): token caducado o sin permiso de lectura de paquetes |
| `DF0373` | `PackageNotFound` | El paquete o la versión no están en la galería |
| `DF0374` | `IncompatibleSdk` | El paquete no depende de `DotFoundry.Sdk` (no es una extensión), no está hecho para `net10.0` o pide una versión del SDK que esta plataforma no tiene |
| `DF0375` | `FeedNotAvailable` | La galería no existe, está desactivada o es de otra organización |
| `DF0376` | `InvalidFeed` | Los datos de la galería no valen: nombre, dirección (no `https`, red privada, con credenciales dentro) u organización que no existe |
| `DF0377` | `SecretUnreadable` | La contraseña guardada no se puede descifrar (cambiaron las claves de Data Protection): hay que escribirla otra vez |
