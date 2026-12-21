# Visión general del SDK

[English](../sdk-overview.md) · **Español**

`DotFoundry.Sdk` es el único paquete que referencia una extensión. Todo lo que una extensión puede declarar (tablas,
páginas, acciones, informes, jobs, conjuntos de permisos…) es un atributo, una clase base o una interfaz de ese paquete, y
todo lo que puede llamar en ejecución (datos, el usuario actual, diálogos, correo, jobs…) es un contrato que implementa la
plataforma. Esta página es un mapa del SDK: cada sección dice para qué sirve una pieza, enseña el ejemplo útil más pequeño
y enlaza con la página que la trata a fondo. Para construir algo paso a paso, sigue [Primeros pasos](getting-started.md);
para cada miembro de cada tipo, ver la [referencia de la API](https://noruka.github.io/DotFoundry/api/index.html) (en
inglés).

## Páginas del SDK

Cada funcionalidad del SDK tiene su propia página, con para qué sirve, un ejemplo mínimo, sus opciones y los códigos de error que la acompañan:

| Área | Página | Qué cubre |
| --- | --- | --- |
| Proyecto de extensión | [Crear una extensión](sdk/create-extension.md) | Proyecto, asistente, estructura, dependencias y versiones |
|  | [Instalar y actualizar](sdk/install-upgrade.md) | Subida, validación, instalación, desinstalación; código de instalación y actualización |
|  | [Cambios incompatibles entre versiones](sdk/breaking-changes.md) | `check` contra la última versión publicada, qué rompe, versiones, quitar una tabla o un campo |
| Datos | [Tablas](sdk/tables.md) | `TableEntity`, opciones de `[Table]`, claves, tablas de configuración, series numéricas, autoincremento |
|  | [Campos y validación](sdk/fields.md) | Tipos de campo, nombres, reglas (`[MaxLength]`, `[NotBlank]`…), `TestField`, campos de usuario |
|  | [Reglas de validación](sdk/validations.md) | Reglas por campo y reacciones al cambio (`IValidations`, `RuleFor`, `OnChange`), reglas de página, `CheckAsync` |
|  | [Enumerados extensibles](sdk/enums.md) | `ExtensibleEnum<T>`, valores que añaden otras extensiones, comportamiento por valor |
|  | [Relaciones entre tablas](sdk/relations.md) | `[TableRelation<T>]`, relaciones condicionales con LINQ, renombrar registros |
|  | [Campos calculados (FlowFields)](sdk/flowfields.md) | Sumas, recuentos y búsquedas sobre otra tabla, FlowFilters |
|  | [Campos computed](sdk/computed-fields.md) | Valores calculados a partir de la fila, en SQL o en memoria |
|  | [Acceso a datos](sdk/data-access.md) | `IDataContext`, LINQ, ganchos de tabla, valores anteriores, bloqueos, confirmaciones |
|  | [Adjuntos y campos multimedia](sdk/files.md) | Adjuntos, campos `[Media]`, vista previa, `IFileStorage` |
|  | [Registro de cambios](sdk/change-log.md) | Qué se registra, excluir tablas y campos, leer el historial |
|  | [Tablas virtuales y de metadatos](sdk/virtual-tables.md) | `TableSource<T>`, tablas de metadatos, inspección de página |
|  | [Tablas temporales](sdk/temporary-tables.md) | `TemporaryTable<T>`: filas en memoria, claves, LINQ, elegir entre ellas en un diálogo |
| Páginas | [Páginas: direcciones, navegación y guardado](sdk/pages.md) | Tipos de página, opciones de `[Page]`, direcciones, guardado, inserción en línea |
|  | [Listas: filtros, vistas, totales y búsqueda](sdk/lists.md) | Sintaxis de filtros, vistas, totales, búsqueda, drill-down y lookup |
|  | [Subpáginas, FactBoxes y páginas compuestas](sdk/parts.md) | `ListPartPage`, `FactBoxPage`, panel de filtros, zonas y elementos con nombre |
|  | [Páginas dinámicas: Visible, Editable y variables](sdk/dynamic-pages.md) | `Visible`, `Editable`, variables de página, triggers de página |
|  | [Acciones](sdk/actions.md) | `[PageAction]`, alcance, transacción, permisos, atajos de teclado, acciones que piden datos |
|  | [Ventanas de progreso](sdk/progress-windows.md) | `OpenProgress`: pasos, texto y *Cancelar* durante un proceso largo |
|  | [Role Centers y widgets](sdk/role-centers.md) | Widgets de indicador, gráfico, lista, enlaces y valor; perfiles; periodos |
|  | [Asistentes y diarios](sdk/wizards-journals.md) | `WizardPage<T>`, `WorksheetPage<T>` |
|  | [Diagramas, calendario, kanban y Gantt](sdk/diagrams-planning.md) | `DiagramPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>` |
|  | [Páginas públicas e incrustadas](sdk/public-embedded-pages.md) | Páginas sin sesión; páginas dentro de otra aplicación |
|  | [Iconos, categorías de uso y personalización](sdk/icons-personalization.md) | `Icon.X`, iconos propios, categorías de uso, personalización, favoritos |
| Lógica e integración | [Eventos](sdk/events.md) | Eventos de tabla, `OnBeforeValidate`, eventos de acción, eventos de integración, `HandledEvent`, suscriptores aislados |
|  | [Errores y trabajo protegido](sdk/protected-work-errors.md) | `UserError` con registro, campo y arreglos, recoger errores, `TryRunAsync`, `NoCommit` |
|  | [Notificaciones](sdk/notifications.md) | Avisos de página con botones (`Notify`, `INotificationHandler`), mensajes a la bandeja de un usuario (`INotifications`) |
|  | [Extender otras extensiones](sdk/table-page-extensions.md) | `TableExtension<T>`, `PageExtension<T>`, anclas |
|  | [Páginas API](sdk/api-pages.md) | `ApiPage<T>`: publicar una tabla por OData v4 |
|  | [Servicios y trabajos en segundo plano](sdk/services-jobs.md) | `IExtensionStartup`, servicios inyectados, `[Job]` e `IJob` |
|  | [Llamadas externas y API de .NET permitidas](sdk/http-and-apis.md) | `IOutboundHttp`, clientes tipados, la lista permitida de .NET |
|  | [Conjuntos de permisos en código](sdk/permissions.md) | `[PermissionSet]`, permisos indirectos |
|  | [Excel y copiar empresa](sdk/excel-copy-company.md) | Exportar e importar listas, `IExcelExport`, copiar empresa |

Otras guías para quien escribe extensiones: [Controles y disposiciones](components.md), [Diálogos y triggers de página](dialogs-triggers.md), [Consultas](queries.md), [Informes](reports.md), [Correo saliente](email.md), [Almacenamiento de ficheros](file-storage.md), [Cola de trabajos](job-queue.md), [Idiomas y formatos regionales](languages.md), [Pruebas de extensiones](extension-testing.md), [Publicar en un sandbox](developer-publish.md), [Depurar extensiones](debugging.md), [Telemetría](telemetry.md), [Llamar a las páginas API](api.md), [Servidor MCP](mcp.md) y [Códigos de error](errors.md).

## Cómo funciona una extensión

- **Modelo declarativo.** Al arrancar y en cada instalación, el compilador de metadatos de la plataforma lee el ensamblado
  de la extensión y construye un modelo de sus tablas, páginas, acciones y lo demás. Los errores se informan con códigos
  `DFxxxx`, también desde el analizador de Roslyn que va dentro de `DotFoundry.Sdk` mientras escribes
  ([Códigos de error](errors.md)).
- **Nombres físicos.** Las tablas y los campos se identifican por sus nombres de PostgreSQL, nunca por números: los
  nombres de C# en snake_case (`CreditLimit` → `credit_limit`), u otro dado con `[Table("…")]`/`[Field("…")]`. Cada
  extensión tiene su propio esquema, derivado de su id, y los nombres de clase de los objetos son únicos en un entorno,
  así que cada extensión pone su prefijo ([Nombres físicos](data.md#nombres-físicos)).
- **Esquema sin migraciones.** La plataforma crea y ensancha tablas, columnas, índices y claves foráneas al instalar la
  extensión. Los cambios destructivos se rechazan y pasan por `[Obsoleted]` y un paso de actualización
  ([Datos y esquema](data.md)).
- **Interfaz generada.** Las páginas describen su contenido; la plataforma las pinta con Blazor Blueprint, con la barra
  de acciones, filtros, búsqueda, paginación, guardado automático y una dirección por página. Las extensiones nunca
  escriben Razor ni CSS ([Interfaz](ui.md)).
- **Una transacción por operación.** Cada acción, petición a la API, job o manejador de evento se ejecuta en una unidad
  de trabajo: se confirma si termina sin excepción y se deshace si no ([Runtime](runtime.md)).
- **Código de confianza con límites.** El código de la extensión se ejecuta en su propio `AssemblyLoadContext`, con los
  permisos del usuario que actúa, y el validador rechaza las API que no están en una lista blanca
  ([Seguridad](security.md)).
- **Atributos tipados.** Un atributo que nombra otro tipo lo recibe como argumento genérico, así que lo comprueba el
  compilador de C#: `[ExtendsTable<Customer>]`, `[TableRelation<Customer>]`,
  `[EventSubscriber<Customer>(TableEvent.OnAfterInsert)]`, `[ExtendsPage<CustomerCard>]`,
  `[PageReport<CustomerStatement>]`, `[Page<FleetCategory>]`, `[Report<FleetCategory>("vehicle-usage")]`,
  `[NumberSeries<CrmSetup>(nameof(CrmSetup.AccountNos))]`, `[IndirectPermission<Ledger>(TablePermission.Insert)]`,
  `[ExtendsEnum<ShipmentMethod>]`, `[Implements<IShipping>]` e `[Implementation<DroneShipping>]`. Solo las propiedades
  con nombre que guardan un tipo siguen con `typeof` (`DrillDownPage`, `LookupPage`, `Default`, `UnknownValue`), porque
  C# no tiene propiedades genéricas.

| Espacio de nombres | Qué contiene |
| --- | --- |
| `DotFoundry.Extensions` | Identidad de la extensión, dependencias, instalación y actualización, servicios de arranque, usuario, empresa y entorno actuales |
| `DotFoundry.Tables` | Tablas, campos y sus reglas, relaciones, campos calculados y computed, enums, tablas de configuración, series numéricas, acceso a datos |
| `DotFoundry.Pages` | Listas, fichas, subpáginas, FactBoxes, páginas API, asistentes, diarios, tableros de planificación, diagramas, Role Centers, widgets, acciones y triggers de página |
| `DotFoundry.Events` | Eventos de tabla, eventos de acción y eventos de integración entre extensiones |
| `DotFoundry.Queries` | Consultas declarativas con uniones, agrupación y totales |
| `DotFoundry.Reports` | Informes con un dataset y diseños PDF y Excel |
| `DotFoundry.Jobs` | Jobs en segundo plano y la cola de trabajos |
| `DotFoundry.Security` | Conjuntos de permisos, permisos indirectos, comprobación de permisos y el directorio de usuarios |
| `DotFoundry.Dialogs` | Preguntas al usuario a mitad del código, búsquedas y fichas modales, avisos de página |
| `DotFoundry.Notifications` | Avisos de página con botones y mensajes a la bandeja de un usuario |
| `DotFoundry.Email` | Correo saliente por los buzones del entorno |
| `DotFoundry.Files` | Almacenamiento de archivos y exportación a Excel |
| `DotFoundry.Telemetry` | Los eventos de telemetría propios de la extensión (`ITelemetry<T>`) |
| `DotFoundry.Http` | HTTP saliente a cualquier host público |
| `DotFoundry.Globalization` | `T("…")` y catálogos de traducción |
| `DotFoundry.Linq` | Operadores LINQ asíncronos sobre las consultas de la plataforma |
| `DotFoundry.Metadata` | El modelo del entorno como tablas de metadatos: tablas, campos, páginas, acciones, enumerados, informes, consultas, conjuntos de permisos y extensiones |

## Identidad y ciclo de vida de la extensión

```csharp
[assembly: Extension("contoso.rentals", Name = "Contoso Rentals", Dependencies = ["contoso.crm>=1.0"])]

public sealed class RentalsLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context) { /* datos iniciales por empresa */ }
    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context) { /* migrar datos, una vez por etiqueta */ }
}

public sealed class RentalsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IPricing, Pricing>();
}
```

- El id de `[assembly: Extension]` es el id del paquete NuGet; la versión es la del ensamblado.
- `ExtensionLifecycle` ejecuta los pasos de instalación y actualización una vez por entorno y una vez por empresa; las
  etiquetas de actualización hacen que una migración de datos solo se ejecute una vez
  ([Instalación y actualización](sdk/install-upgrade.md#código-de-instalación-y-actualización)).
- `IExtensionStartup` registra los servicios de la extensión. Las acciones, los suscriptores de eventos, los jobs y los
  pasos del ciclo de vida los reciben por inyección, junto con los de la plataforma (`IDataContext`, `ICurrentUser`,
  `ICompanyContext`, `IEventPublisher`, `IJobScheduler`, `ILogger<T>`, `ITelemetry<T>`, `TimeProvider`…)
  ([Servicios y jobs](sdk/services-jobs.md)).
- Las dependencias y sus versiones mínimas se comprueban al instalar
  ([Dependencias y versiones](sdk/create-extension.md#dependencias-y-versiones)).

## Tablas y campos

```csharp
public class Equipment : TableEntity, IValidations<Equipment>
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100), NotBlank]
    public string Description { get; set; } = string.Empty;

    [MinValue(0), DecimalPlaces(0, 2)]
    public decimal DailyRate { get; set; }

    public static void Validations(ValidationBuilder<Equipment> v)
        => v.RuleFor(x => x.DailyRate).LessThanOrEqualTo(10_000m);   // reglas y reacciones por campo
}
```

- Una tabla hereda de `TableEntity`; sus propiedades públicas son sus campos, con el nombre separado en palabras como
  caption salvo que `[Caption]` diga otro ("Daily Rate"). El tipo de .NET elige el tipo de columna y
  el control por defecto. Las tablas son por empresa salvo `DataPerCompany = false`.
- **Reglas de campo**: `[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]`,
  `[Secret]` (cifrado), `[Index]`/`[Unique]` ([Propiedades de campo](sdk/fields.md#propiedades-de-campo)).
- **Ganchos**: `OnInsert`, `OnModify`, `OnDelete`, `OnRename` y sus versiones `…Async(IDataContext, …)`;
  `TestField` y `FieldValidationException` para los errores
  ([Acceso a datos](sdk/data-access.md)).
- **Reglas de validación** por campo y reacciones cuando cambia un campo, en la tabla, sus extensiones y sus páginas
  (`IValidations<T>`, `RuleFor`, `OnChange`, [Reglas de validación](sdk/validations.md)).
- **Claves autoincrementales** con `[AutoIncrement]`
  ([Campos autoincrementales](sdk/tables.md#campos-autoincrementales-autoincrement)).
- **Tablas de configuración** (`SetupTable`, una fila por empresa) y **series numéricas** (`[NumberSeries]`,
  `INumberSeries`) ([Configuración y series numéricas](sdk/tables.md#configuración-y-series-numéricas)).
- **Archivos**: campos `[Media]` y adjuntos en cualquier fila, guardados en la base de datos del entorno, en una carpeta,
  en S3 o en un almacén que añade una extensión con `FileStoreHandler<TSettings>` ([Archivos](sdk/files.md),
  [Almacenamiento de ficheros](file-storage.md)).
- **Registro de cambios**: cada cambio se registra salvo que la tabla o el campo tenga `[NoChangeLog]`
  ([Registro de cambios](sdk/change-log.md)).
- **Tablas virtuales** (`TableType.Virtual`) con un `TableSource<T>` que lee de donde sea
  ([Tablas virtuales y orígenes](sdk/virtual-tables.md#tablas-virtuales-y-orígenes)).
- **Quitar cosas**: `[Obsoleted]` marca un campo o una tabla que va a desaparecer ([Datos y esquema](data.md)).

## Relaciones, campos calculados y computed

```csharp
[TableRelation<Equipment>(DisplayField = nameof(Equipment.Description))]
public string EquipmentNo { get; set; } = string.Empty;

[Computed]
public decimal Revenue { get; private set; }             // con IComputedFields<T>: c.Field(x => x.Revenue).Sum<Rental>(r => r.Amount, (x, r) => r.EquipmentNo == x.No)

[Computed, Caption("Available Credit")]
public decimal AvailableCredit { get; private set; }     // con IComputedFields<T>: c.Field(x => x.AvailableCredit).Sql(x => x.CreditLimit - x.Balance)
```

- `[TableRelation]` crea una clave foránea, un desplegable con búsqueda y el drill-down; puede apuntar a cualquier campo, y
  `ITableRelations<T>` declara relaciones filtradas o condicionales con expresiones tipadas; renombrar una clave actualiza
  las filas que apuntan a ella
  ([Relaciones entre tablas](sdk/relations.md)).
- Los FlowFields (`Sum`, `Count`, `Average`, `Min`, `Max`, `Exist`, `Lookup` en `IComputedFields<T>`) se calculan en SQL en la misma consulta que lee
  las filas ([Campos calculados](sdk/flowfields.md)).
- Los campos `[Computed]` son expresiones de C# traducidas a SQL o valores calculados en memoria, síncronos o asíncronos
  ([Campos computed](sdk/computed-fields.md)).
- La búsqueda, el drill-down y el lookup funcionan en todas las listas y relaciones
  ([Búsqueda, drill-down y lookup](sdk/lists.md#búsqueda-drill-down-y-lookup)).

## Enumerados

Un `enum` de C# sirve como tipo de campo; `[Style]` colorea sus valores y los enum `[Flags]` se convierten en selección
múltiple. Cuando otras extensiones tienen que poder añadir valores, usa `ExtensibleEnum<T>`, opcionalmente con una interfaz
que implementa cada valor ([Enumerados extensibles](sdk/enums.md)).

## Acceso a datos

```csharp
public async Task CloseAsync(IDataContext data, CancellationToken ct)
{
    var open = await data.Query<Rental>().Where(r => !r.Returned && r.StartDate < cutoff).ToListAsync(ct);
    foreach (var rental in open)
        rental.Returned = true;
}   // se guarda y confirma al terminar la operación
```

- `IDataContext` es EF Core y LINQ: `Query<T>()`, `GetAsync`, `FindAsync`, `Add`, `Remove`, `SetupAsync<T>()`, y
  `Query<TRow>()` para las consultas declarativas. No hay una API de registros aparte; `ToListAsync` y los demás
  operadores asíncronos vienen de `DotFoundry.Linq`.
- Las consultas ven los cambios aún sin guardar. Los bloqueos (`LockTable`, `QueryLocking`) y confirmar a mitad están en
  [Bloqueos y confirmar a mitad](sdk/data-access.md#bloqueos-y-confirmar-a-mitad).
- El trabajo que puede fallar sin hacer fallar a quien lo llama se ejecuta con `TryRunAsync`, y una acción puede informar
  de todos los errores a la vez con botones para arreglarlos ([Errores y trabajo protegido](sdk/protected-work-errors.md)).
- Las lecturas y escrituras se comprueban contra los permisos del usuario que actúa.
- El modelo del entorno (sus tablas, campos, páginas, acciones, enumerados, informes, consultas, conjuntos de permisos y
  extensiones) se lee igual, desde las tablas de metadatos de `DotFoundry.Metadata`: `data.Query<ExtensionInformation>()`.
  Ver [Tablas de metadatos](sdk/virtual-tables.md#tablas-de-metadatos).

## Páginas

| Página | Clase base | Para |
| --- | --- | --- |
| Lista | `ListPage<T>` | Recorrer, filtrar y actuar sobre muchas filas |
| Ficha | `CardPage<T>` | Una fila con grupos, pestañas y subpáginas |
| Subpágina de lista | `ListPartPage<T>` | Líneas dentro de una ficha o una lista (líneas de documento, filas relacionadas) |
| FactBox | `FactBoxPage<T>` | Un resumen junto a una lista o una ficha |
| Configuración | `SetupPage<T>` | La única fila de una tabla de configuración |
| API | `ApiPage<T>` | Un endpoint OData v4 ([Páginas API](sdk/api-pages.md)) |
| Asistente | `WizardPage<T>` | Una secuencia guiada de pasos ([Asistentes](sdk/wizards-journals.md#asistentes-wizardpaget)) |
| Diario | `WorksheetPage<T>` | Líneas que se introducen, comprueban y registran juntas ([Diarios](sdk/wizards-journals.md#diarios-worksheetpaget)) |
| Calendario, kanban, Gantt | `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>` | Vistas de planificación sobre fechas y estados ([Calendario, kanban y Gantt](sdk/diagrams-planning.md#calendario-kanban-y-gantt)) |
| Diagrama | `DiagramPage<T>` | Nodos y enlaces ([Diagramas](sdk/diagrams-planning.md#diagramas-diagrampaget)) |

```csharp
[Page(UsageCategory.Lists), Caption("Equipment")]
public class EquipmentList : ListPage<Equipment>
{
    protected override void Build(ListBuilder<Equipment> list)
    {
        list.Column(e => e.No).Width(120);
        list.Column(e => e.DailyRate).Format("N2");
        list.CardPage<EquipmentCard>();
        list.Start(s => s.Part<EquipmentStatsFactBox>().Link<Equipment>(x => x.No, e => e.No));
    }
}
```

- `[Page(UsageCategory.…)]` pone la página en la búsqueda de `Ctrl+K`; las páginas sin categoría se abren desde otras. Una
  extensión también puede declarar sus propios grupos del buscador y usar `[Page<FleetCategory>]`
  ([Categorías de uso propias](sdk/icons-personalization.md#categorías-de-uso)).
- Las fichas tienen grupos, pestañas, filas de subpáginas y FactBoxes; las listas tienen columnas, filtros, vistas, totales
  y paginación ([Subpáginas, FactBoxes y panel de filtros](sdk/parts.md),
  [Filtros](sdk/lists.md#filtros)).
- `.Control(FieldControl.…)` elige otro control de Blazor Blueprint para un campo: moneda, slider, valoración, color, texto
  enriquecido, Markdown, imagen y más ([Controles y layouts](components.md)).
- Los campos y las acciones pueden ser visibles o editables por fila, y las páginas pueden guardar variables por fila
  ([Páginas dinámicas](sdk/dynamic-pages.md)).
- Los triggers de página (`IOnOpenPage`, `IOnNewRecord`, `IOnQueryClosePage`) reaccionan al abrir una página, crear una
  fila o cerrar la página ([Diálogos y triggers de página](dialogs-triggers.md)).
- Las páginas pueden ser públicas o incrustarse en otro sitio ([Páginas públicas](sdk/public-embedded-pages.md#páginas-públicas),
  [Páginas incrustadas](sdk/public-embedded-pages.md#páginas-incrustadas)).

## Acciones

```csharp
[PageAction("Retire", Icon = Icon.Archive, Promoted = true, Confirm = "Retire {count} item(s)?")]
public void Retire(IQueryable<Equipment> selected)
{
    foreach (var equipment in selected)
        equipment.Status = EquipmentStatus.Retired;
}
```

- Un método `[PageAction]` se ejecuta en su propia transacción y recibe lo que declara: la fila, la selección, un
  `ActionContext<T>`, `IDataContext` o cualquier servicio.
- `ActionContext` muestra mensajes, hace preguntas (`ConfirmAsync`, `StrMenuAsync`), deja elegir filas o revisar un
  registro (`LookupAsync`, `RunModalAsync`), abre páginas (filtradas o nuevas),
  descarga archivos y abre enlaces. Las acciones pueden pedir datos en un diálogo
  ([Acciones en las páginas](sdk/actions.md),
  [Acciones que piden datos](sdk/actions.md#acciones-que-piden-datos)).
- `Area` coloca la acción (proceso, navegación, informes o relacionado); `Enabled` y `Visible` pueden depender de la página
  o de la fila; `Permission` exige un permiso de tabla.
- Con `[ServiceEnabled]`, una acción también es una acción enlazada de la API OData.

## Role Centers y widgets

```csharp
[Caption("Rented now")]
public class RentedNowCue : CueWidget<Rental>
{
    protected override void Build(CueBuilder<Rental> cue) => cue.Where(r => r.Returned, FilterOperator.IsFalse).Icon(Icon.Truck);
}

[Profile("RENTALS", Caption = "Rentals clerk"), Caption("Rentals")]
public class RentalsRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter) { /* colocar cues, gráficos, listas y enlaces */ }
}
```

Un Role Center es la página de inicio de un perfil. Se compone de widgets: cues (`CueWidget<T>`), gráficos
(`ChartWidget<T>`), listas resumen (`ListWidget<T>`), valores (`ValueWidget<T>`) y enlaces (`LinksWidget`), con periodos y
comparaciones ([Role Centers y widgets](sdk/role-centers.md)).

## Extender otras extensiones

```csharp
[ExtendsTable<Customer>]
public class CustomerLoyalty : TableExtension<Customer>
{
    [Field("loyalty_points"), Caption("Loyalty Points")]
    public int LoyaltyPoints { get; set; }
}

[ExtendsPage<CustomerCard>]
public class CustomerCardLoyalty : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
        => page.AddField<CustomerLoyalty>(l => l.LoyaltyPoints).After<Customer>(c => c.Email);
}
```

- Las **extensiones de tabla** añaden campos en una tabla acompañante de la extensión que extiende; la tabla original no
  cambia ([Extensiones de tabla](sdk/table-page-extensions.md#extensiones-de-tabla)).
- Las **extensiones de página** añaden campos, columnas, grupos, subpáginas y acciones a las páginas de otra extensión
  ([Extensiones de página con disposición](sdk/table-page-extensions.md#extensiones-de-página-con-disposición)).
- Las **extensiones de enum** (`[ExtendsEnum]`) añaden valores a un `ExtensibleEnum<T>`.

## Eventos

```csharp
public class RentalEvents
{
    [EventSubscriber<Equipment>(TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithRentals(Equipment equipment, IDataContext data)
    {
        if (data.Query<Rental>().Any(r => r.EquipmentNo == equipment.No))
            throw new PlatformException(T("Equipment {0} has rentals.", equipment.No));
    }
}

public sealed record EquipmentRetired(string No) : IIntegrationEvent;   // se publica con IEventPublisher.PublishAsync
```

- Los **eventos de tabla** (`OnBefore/AfterInsert`, `Modify`, `Delete`, `OnBefore/AfterValidate`) dejan a cualquier
  extensión reaccionar a cualquier tabla, en la misma transacción.
- Los **eventos de acción** se ejecutan antes y después de la acción de otra página; los **eventos manejables** dejan que un
  suscriptor sustituya el comportamiento por defecto.
- Los **eventos de integración** son records que una extensión publica para que otras se suscriban
  ([Eventos entre extensiones](sdk/events.md)).

## Trabajo en segundo plano

```csharp
[Job("close-overdue-rentals", Caption = "Close overdue rentals", Cron = "0 3 * * *", MaxAttempts = 3)]
public sealed class CloseOverdueRentalsJob : IJob
{
    public Task RunAsync(JobContext context) { /* context.Data, context.Company, context.Parameter("…") */ }
}
```

- `[Job]` + `IJob` declara un job; con `Cron`, instalar la extensión crea una entrada recurrente de la cola de trabajos por
  empresa que los administradores pueden reprogramar. `IJobScheduler` encola ejecuciones sueltas e `IJobQueue` gestiona
  entradas desde el código ([Cola de trabajos](job-queue.md)).
- Los jobs encolados desde una acción se encolan cuando se confirma su transacción y se ejecutan con los permisos del
  usuario que los encoló.

## Consultas, informes y exportaciones

- **Consultas** (`QueryDefinition<TRow>`): uniones, columnas agrupadas, totales, campos de filtro y orden en una sola
  sentencia SQL. Una consulta puede ser una lista de solo lectura con drill-down, alimentar widgets, publicarse en la API y
  leerse desde código con `IDataContext.Query<TRow>()` ([Consultas](queries.md)).
- **Informes** (`ReportDefinition<TOptions>`): un dataset de elementos de datos anidados, una página de petición con
  filtros y opciones, un diseño PDF y un diseño Excel escritos en C#, ejecutados en segundo plano con los resultados en una
  bandeja ([Informes](reports.md)).
- **Excel**: toda lista se exporta a Excel, e `IExcelExport` exporta las filas de una tabla a un libro desde el código
  ([Excel desde las listas](sdk/excel-copy-company.md#excel-desde-las-listas)).

## Integración

- **API OData v4**: `ApiPage<T>` publica un conjunto de entidades con campos, subpáginas anidadas y acciones enlazadas;
  incluye `$batch` y suscripciones a cambios (webhooks). Los clientes de la API se autentican con OAuth client credentials
  ([Páginas API](sdk/api-pages.md)).
- **HTTP saliente**: `IOutboundHttp` o `IHttpClientFactory` dan a una extensión clientes que llaman a cualquier host
  público por HTTPS, sin declararlo
  ([Llamadas a servicios externos](sdk/http-and-apis.md#llamadas-a-servicios-externos)).
- **Correo**: `IEmail` envía por un buzón (SMTP o Microsoft Graph) elegido en un campo de configuración con
  `[EmailAccountCode]`; los mensajes pasan por una bandeja de salida con reintentos ([Correo saliente](email.md)).

## Seguridad

```csharp
[PermissionSet("RENTALS", "Contoso Rentals: full access")]
public sealed class RentalsPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}
```

- Los conjuntos de permisos declarados en código se convierten en conjuntos de sistema que los administradores asignan a
  roles ([Conjuntos de permisos en código](sdk/permissions.md)).
- `[IndirectPermission]` deja que una acción, un suscriptor o un job concreto haga más de lo que el usuario podría hacer
  directamente, como registrar movimientos que el usuario no puede editar a mano.
- `IPermissions` comprueba permisos desde el código; `ICurrentUser` dice quién actúa; los campos `[UserCode]` y `%me`
  filtran por el usuario actual ([Seguridad](security.md)).

## Traducciones

Los textos de la interfaz se escriben en inglés. Los captions, los valores de enum, las acciones y cada mensaje con
`T("…")` los recoge `dotfoundry-translations` en `Translations/{Assembly}.{idioma}.json`, que se incrusta en el ensamblado
([Idiomas y formatos regionales](languages.md)).

## Herramientas y pruebas

| Herramienta | Paquete | Qué hace |
| --- | --- | --- |
| `dotnet dotfoundry new` | `DotFoundry.Tool` | Crea un proyecto de extensión (asistente sobre la plantilla) |
| `dotnet new dotfoundry-extension` | `DotFoundry.Templates` | La misma plantilla, sin el asistente |
| `dotnet dotfoundry check` | `DotFoundry.Tool` | Compila el modelo y comprueba las API permitidas, sin host |
| `dotnet dotfoundry symbols`, `debug` | `DotFoundry.Tool` | Paquetes de símbolos y reproducción de sesiones de depuración en VS Code ([Depurar extensiones](debugging.md)) |
| `dotfoundry-translations` | `DotFoundry.Translations` | Recoge los textos que hay que traducir |
| `DotFoundryTestEnvironment`, `DotFoundryAssert` | `DotFoundry.Testing` | Pruebas contra una plataforma real sin navegador ([Pruebas de extensiones](extension-testing.md)) |

Las [extensiones de ejemplo](samples.md) enseñan todo esto en apps completas.
