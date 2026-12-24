# Runtime

[English](../runtime.md) · **Español**

Lo que pasa dentro del servidor: de los ensamblados de las extensiones al modelo de metadatos, y de una acción de usuario a
una transacción en PostgreSQL. La guía para quien *escribe* extensiones es [Visión general del SDK](sdk-overview.md); aquí se
explica cómo funciona por dentro.

## Metadatos

`DotFoundry.Metadata/MetadataCompiler.Compile(assemblies)` recorre los ensamblados de las extensiones y produce un
`MetadataModel` inmutable. Se ejecuta al arrancar cada entorno, al instalar o desinstalar una extensión y al validar un
paquete (para rechazarlo antes de cargarlo).

Orden de compilación (importa, porque una extensión puede apuntar a objetos de otra):

1. Las extensiones, en orden de dependencias (`[assembly: Extension(..., Dependencies = ...)]`, cada una `id` o
   `id>=X.Y`, ver [Dependencias y versiones](sdk/create-extension.md#dependencias-y-versiones)) y por nombre entre las
   independientes. Una dependencia mal escrita es `DF0290`, una que falta o es más antigua que la mínima `DF0291` y un
   ciclo `DF0292`. El esquema de una extensión es su `Schema` o, si no lo da, su id en snake_case (`acme.customers` →
   `acme_customers`).
2. Las tablas y sus campos (`TableMetadata`, `FieldMetadata`), con sus nombres físicos validados (`Identifiers`).
3. Las extensiones de tabla, cuando ya existen todas las tablas.
4. Las relaciones (`[TableRelation]` e `ITableRelations<T>`, con las ramas que añaden las extensiones de tabla) y los FlowFields de `IComputedFields<T>`, en una segunda pasada.
5. Las páginas (`PageMetadata`), widgets y Role Centers.
6. Las acciones (`[PageAction]`) y las extensiones de página (`[ExtendsPage]`, `PageExtension<T>`), al final.
7. Suscriptores de eventos, pasos de ciclo de vida, jobs, conjuntos de permisos y servicios (`IExtensionStartup`).

Si algo no es válido, el compilador junta todos los errores y lanza `MetadataException` con la lista; cada error lleva un
código del [catálogo `DF`](errors.md).

`MetadataModel` expone `Extensions`, `Tables`, `Pages`, `Widgets`, `RoleCenters`, `Subscribers`, `Lifecycles`, `Jobs`,
`PermissionSets`, `Startups`, `RemovedTables` (las marcadas `[Obsoleted(Removed)]`) y `Fingerprint`, la huella que
identifica la combinación de ensamblados cargados (incluida la instancia del ensamblado, para que EF Core no reutilice un
modelo con tipos de un contexto ya descargado).

Puntos importantes de `TableMetadata` y `FieldMetadata`:

- `FieldMetadata.Key` es el nombre del campo en filtros y orden: el de la propiedad, o `Clase.Propiedad` en un campo de
  extensión de tabla. La UI y las consultas usan siempre `Key`, `GetValue`/`SetValue` (que saltan a la tabla compañera)
  y nunca `Property.Name`/`Property.GetValue` directamente.
- `TableMetadata.BusinessKey` es la clave sin la empresa; `KeyToFill` e `IsKeyComplete` excluyen el autoincremental y
  `SystemId`.
- `FieldMetadata.Relation`, `Flow` (`IsCalculated`), `AutoIncrement`, `Control` y sus opciones vienen resueltos.
- `ExtensionMetadata.Dependencies` son `ExtensionDependency` (id y versión mínima opcional) y `PageMetadata.ExtendedBy`
  los tipos que extienden la página (`[ExtendsPage]`), en orden de dependencias.

`IMetadataModelProvider` (en `DotFoundry.Data`) da el modelo vigente de un entorno; `Replace` lo intercambia de forma atómica.
Los `DbContext` ya creados siguen con el suyo.

## Unidad de trabajo

`DotFoundry.Runtime/UnitOfWorkScope` es la transacción de una acción de usuario:

- `BeginAsync(factory)` crea un `PlatformDbContext` nuevo de la factoría y abre una transacción. Nunca hay un
  `DbContext` por circuito.
- Dentro se llama a `SaveChanges` las veces que haga falta; `CommitAsync` confirma lo hecho y abre otra transacción.
- `CompleteAsync` hace el `SaveChanges` final y confirma. Si el ámbito se cierra sin completar (una excepción), se
  revierte y la excepción sigue hasta la UI, que la muestra.
- `RunAsync(factory, action)` envuelve los tres pasos.
- El ámbito es el `ITransactionOwner` de su contexto (`PlatformDbContext.TransactionOwner`): por él confirma a mitad el
  código de una extensión (`IDataContext.CommitAsync`, 03/12/2026), que además vacía las tablas de `LockTable` y marca
  `PlatformDbContext.Committed`. `TableService.InTransactionAsync` pone `CommitDenied` en la transacción compartida, y
  `SavingDepth`/`ValidatingDepth` lo niegan dentro de un guardado o de una validación.
- Cada transacción abre con `SET LOCAL lock_timeout` (`LockingInterceptor`, `PlatformOptions.LockTimeout`,
  `DotFoundry:Data:LockTimeout`, 10 s). `UserErrors` y `TableService` traducen `55P03` y `40P01` al mensaje de registro
  bloqueado por otra sesión.
- Fallos transitorios: un tiempo de espera de bloqueo agotado (`55P03`), un interbloqueo (`40P01`), un fallo de
  serialización (`40001`) o un tiempo máximo de sentencia (`57014`) pasan a `TransientDataException` (`DF0530`), una
  `PlatformException` que la UI muestra como cualquier otra. `TransientErrors.IsTransient` los reconoce, también
  envueltos. La API los responde con 503 y `Retry-After`, y la cola de trabajos vuelve a ejecutar el job
  ([cola de trabajos](job-queue.md#intentos-tiempo-máximo-y-categorías)); ambos solo repiten trabajo que no confirmó nada.
- Trabajo protegido (`IDataContext.TryRunAsync`, `DotFoundry.Data/ProtectedWork`): guarda lo pendiente, toma un punto de
  guardado de PostgreSQL (`df_protected_{profundidad}`) y una foto del seguimiento de cambios (valores actuales y
  originales, estado y propiedades modificadas de cada entrada, `IsPersisted` de las filas compañeras, los contadores de
  `ChangeLogBuffer`, las llamadas tras el commit, `WroteInTransaction`, las tablas de `LockTable` y `Approved`). Si el
  bloque falla, vuelve al punto de guardado y restaura la foto. `PlatformDbContext.ProtectedDepth` hace que `CommitAsync`
  se niegue dentro (`DF0601`). Un contexto sin transacción recibe la suya, que se confirma al final. `IProtectedErrors`
  (`ProtectedErrors` en el runtime, puesto por `EnvironmentRuntime.CreateContext`) dice qué es transitorio y traduce las
  excepciones inesperadas como hace `UserErrors`. Guía de uso: [Errores y trabajo protegido](sdk/protected-work-errors.md).

Lo usan `TableService` (cada escritura), `PageActionRunner`, los jobs de extensión, el ciclo de vida, `DiagramService`,
`RoleCenterService`, `CompanyService` y el aprovisionamiento de entornos.

## TableService y consultas

`DotFoundry.Runtime/TableService` es la API genérica de datos que usan la lista, la ficha, los FactBoxes y las páginas API
de OData. Todas sus operaciones comprueban antes el permiso de tabla con `IPermissions` (`PermissionDeniedException`).

| Método | Qué hace |
| --- | --- |
| `ListAsync(table, query, count)` | Un tramo de filas con filtros, búsqueda, orden y campos calculados, y opcionalmente el total. Sin seguimiento de cambios. |
| `CountAsync(table, filters)` | Cuántas filas cumplen los filtros («seleccionar todas las que coinciden»). |
| `FindAsync(table, systemId)` | Una fila con su versión `xmin` (`TableRecord`). |
| `FindRelatedAsync(field, value)` | La fila a la que apunta una relación (para mostrar su `DisplayField`). |
| `SaveAsync(table, entity, version)` | Inserta o actualiza en su `UnitOfWorkScope`, comprobando la versión. Traduce la violación de clave foránea (23503) a `FieldValidationException` (al borrar, también la 23001 con la que PostgreSQL 18 avisa de una relación `Restrict`, a `PlatformException`) y el texto demasiado largo (22001) al campo que se pasa de su `[MaxLength]` (`TableService.TooLong`). En una tabla virtual aplica antes las [propiedades de campo](data.md#propiedades-de-campo). |
| `SaveAsync(page, entity, version)` | Igual, comprobando antes sobre la fila guardada las reglas `Editable` de la página y de sus campos (`CheckEditable`); lo usan la ficha y «Edit list». |
| `DeleteAsync(table, filters)` / `DeleteAsync(table, systemIds)` | Borra por filtros o por ids pasando por `OnDelete`; la violación de clave foránea llega como `PlatformException`. |
| `DeleteAsync(table, systemId, version)` / `DeleteAsync(table, rows)` | Borra la fila tal como se leyó (su `xmin`; la ficha y la API) o las filas tal como las leyó la lista (su `SystemModifiedAt`). Si alguna cambió desde entonces, no se borra nada: `ConcurrentChangeException` (`DF0382`, `TableService.ChangedSinceRead`). |

Campos computed (03/12/2026): después de leer, `ListAsync` y `FindAsync` (también en tablas virtuales) pasan las filas por
`Extensibility/ComputedFieldsRunner`, que calcula los computed de memoria (`Value`, `ValueAsync`, `Batch`) en el orden de la
tabla, como código de extensión en la transacción de `InTransactionAsync` o en una unidad de trabajo que no se confirma
(solo `Value`: sin abrir nada). Un campo que falla queda con su valor por defecto y su mensaje va a `TablePage.Warnings` /
`TableRecord.Warnings` (la lista lo enseña como aviso, la ficha como error). `CanCalculate` mira todas las tablas que el
campo necesita leer (`FieldMetadata.CalculationSources`: la origen de un FlowField y las de los que usa un computed `Sql`).
`CardSession` vuelve a calcular los `Value` cada vez que se acepta un campo (`ComputedFieldsRunner.ApplyValues`).

Orígenes de tabla (15/10/2026): si la tabla es virtual o tiene un `TableSource<T>` registrado
([Tablas virtuales y de metadatos](sdk/virtual-tables.md#tablas-virtuales-y-orígenes)), `TableService` pasa por `TableSources` (scoped, un origen
a la vez por ámbito con un semáforo, porque los orígenes de la plataforma comparten el `DbContext` del circuito de
Identity y OpenIddict). En una tabla virtual `ListAsync`/`CountAsync`/`FindAsync` leen del origen y filtran, ordenan y
paginan en memoria con los mismos filtros (`TableQuery.Condition`), con un `SystemId` determinista
(`TableSources.VirtualId`) y la versión fija `VirtualVersion`; `SaveAsync` y `DeleteAsync` llaman al origen (en una
tabla normal, solo las escrituras que sobrescribe). `Can(table, permiso)` combina el permiso de tabla con el `CanAccess`
y las `Operations` del origen: es lo que decide si la UI pinta «New», «Delete», «Edit list» o la ficha editable;
`CanOpen(page)` añade ejecutar la página y es lo que filtran Ctrl+K, los enlaces del inicio y `PageHost`.

Debajo, en `DotFoundry.Data/Querying`:

- `ListQuery` y `ListFilter`: la petición (filtros con `ListOperator`, los mismos nombres que el Data Grid de Blueprint;
  orden; `Skip`/`Take`; `Search`/`SearchIn` para la búsqueda con O del lookup).
- `TableQuery`: construye en tiempo de ejecución los `Where`, `OrderBy`, `Skip` y `Take` como árboles de expresión sobre
  el tipo CLR de la tabla. Texto con `ILIKE`, fechas en UTC. `ValueOf` resuelve también campos de extensión y calculados.
  `ListOperator.Matches` lleva un filtro entero; `Condition` traduce el árbol de `FilterExpression` (O, Y, rangos,
  comodines con `Wildcards`, fechas relativas resueltas con el reloj del `FlowScope`) y sirve también en memoria. Los
  filtros sobre campos `[FlowFilterField]` no filtran filas: `FlowScope.From` los recoge y llegan a los campos calculados.
  Un calculado de una extensión de tabla se construye sobre la fila extendida (`ValueOf` no pasa por la compañera) y sus
  `FlowFilter` leen el campo de esa fila o, por `SystemId`, el de la compañera.
- `FlowFields`: cada campo calculado es una subconsulta correlacionada (`Sum`, `Count`, `Exist`, `Lookup`, `Min`, `Max`, `Average`, con sus
  `FlowFilter`) o la expresión de un computed `Sql`; `LoadAsync` la proyecta junto a la fila en la misma consulta. Sin permiso de lectura sobre la tabla origen
  el campo queda sin calcular (`CanCalculate`).
- `TableAggregates`: sumas y agrupaciones en SQL para los widgets del Role Center.

## Validación y ganchos

- `EventDispatcher.ValidateAsync(entity, field, value, page)` es lo que llama la UI (la página es nula desde la API, la
  planificación y Excel): asigna el valor, ejecuta los suscriptores de `OnBeforeValidate`, las
  [reglas de validación](sdk/validations.md) del campo y de los que dependen de él (tabla, extensiones de tabla y página,
  todos los fallos juntos), las reacciones `OnChange`, los suscriptores de `OnAfterValidate` y las reacciones de la página,
  y restaura los valores anteriores de la fila si algo lanza. Antes de todo aplica las
  [propiedades de campo](data.md#propiedades-de-campo) de la tabla (`FieldRules.Apply`: longitud, `NotBlank`, mínimo y
  máximo, redondeo de decimales). Si una regla o reacción lee datos (`FieldValidation.NeedsData`), hay suscriptores, reglas
  de página o avisos, todo corre en un `UnitOfWorkScope` corto con su `IDataContext`; si no, no se abre conexión.
  `EntityTools.Validate` es la versión sin datos (pruebas). Las reglas se compilan en `TableMetadata.Validations` y
  `PageMetadata.Validations` (`FieldValidation`) y las ejecuta `FieldValidationRunner`; al guardar,
  `EntityHooksInterceptor` las vuelve a ejecutar (todas en una fila nueva, las de los campos cambiados en una modificada) y
  las informa junto con las propiedades de campo como una `CollectedErrorsException`.
- Renombrar (03/12/2026): `TableService.RenameAsync(tabla, systemId, versión, clave)` lee la fila en su unidad de trabajo y
  llama a `IDataContext.RenameAsync`, que hace `EntityHooksInterceptor.RenameAsync`: guarda lo pendiente, suelta la fila del
  rastreo, pone la clave nueva, publica `OnBeforeRename`, llama a `OnRenameAsync` (con la foto de antes en
  `PlatformDbContext.Originals` para `OriginalAsync`), hace el `UPDATE … WHERE system_id AND xmin RETURNING xmin`, actualiza
  las relaciones sin clave foránea y con destino único que apuntan a la fila (`ExecuteUpdate` en su empresa), vuelve a rastrearla con la versión
  nueva, publica `OnAfterRename` y apunta el registro de cambios. Las claves foráneas cambian por `ON UPDATE CASCADE`.
- `EntityHooksInterceptor` (un `SaveChangesInterceptor` de EF Core) corre en cada `SaveChanges`: llama a `OnInsertAsync`,
  `OnModifyAsync` u `OnDeleteAsync` con el `IDataContext` del contexto (`PlatformDbContext.Data`), rellena `SystemCreatedAt/By`, `SystemModifiedAt/By` y `SystemId`, asigna la empresa actual a
  las filas nuevas, guarda las filas de extensión de tabla que acompañan a la fila y publica los eventos de tabla antes y
  después de escribir, dentro de la misma transacción. Mientras corren ganchos y suscriptores sube
  `PlatformDbContext.SavingDepth`, para que sus consultas no vuelvan a guardar. Al final aplica las
  [propiedades de campo](data.md#propiedades-de-campo) (filas nuevas en todos sus campos, modificadas en los que cambian).
  Un `SaveChanges` síncrono (por ejemplo, desde una consulta LINQ síncrona en código de extensión) espera a estos ganchos y
  suscriptores asíncronos con `SyncOverAsync`, que los arranca sin el `SynchronizationContext` de quien llama: en un
  circuito de Blazor sus continuaciones quedarían en cola detrás del hilo bloqueado y la acción se quedaría colgada. El
  volcado del registro de cambios al confirmar, `Validate` síncrono, la asignación de números y los ajustes que se leen de
  forma síncrona la primera vez (almacenamiento de archivos, red privada) esperan igual.
- `DotFoundry.Data/DataContext` es el `IDataContext` de un contexto: sus consultas pasan por `PendingChangesQueryProvider` (un
  `EntityQueryProvider` de EF Core) que, antes de ejecutar, guarda lo pendiente si hay cambios y no se está guardando ya
  (síncrono o asíncrono, también con `AsNoTracking`); `GetAsync`/`FindAsync` leen por la clave de negocio con
  `TableQuery.Where`, buscando antes en el `ChangeTracker`. Solo afecta al código de extensión: `TableService` y las
  consultas genéricas usan el contexto directamente.

## Series numéricas

`DotFoundry.Runtime/NumberSeries` (15/10/2026): las tablas de sistema `no_series`, `no_series_line` y
`no_series_relationship` con sus páginas (`/no-series`, ficha con tramos y relaciones), `NumberText` (incrementa la parte
numérica del texto) y `NumberSeriesService` (`INumberSeries` sobre una unidad de trabajo): elige el tramo abierto para la
fecha, bloquea su fila con `SELECT … FOR UPDATE` y deja el último número usado como cambio pendiente de la transacción
(sin huecos; una segunda transacción espera); un tramo con «Allow Gaps» se numera en una conexión propia que confirma en
el acto. `NumberSeriesKeys` es el `IKeyNumbering` que la factoría fija en cada `PlatformDbContext`
(`EnvironmentRuntime.CreateContext`): numera los campos `[NumberSeries]` vacíos al añadir con `IDataContext.Add` y, desde
el interceptor, al insertar por `TableService`, antes de `OnInsertAsync`; un número escrito a mano exige «Manual Nos.».
El código de una extensión recibe `INumberSeries` por inyección (`ExtensionServiceProvider`).

## Archivos

`DotFoundry.Runtime/Storage` (15/10/2026, punto 9 del plan SaaS):

- `IBlobStore`: el almacén de bytes, sin saber de tablas (claves con `/`). `DatabaseBlobStore` (el predeterminado: los
  objetos de cada entorno en su propia base, tablas `dotfoundry.storage_object` y `dotfoundry.storage_chunk` en trozos de
  1 MB, leídos con un stream que admite saltos para que las descargas sigan sirviendo rangos; se crean en el primer uso
  con el rol del entorno; `StoredWithEnvironmentDatabase`, así que copiar, mandar a la papelera y purgar un entorno se
  saltan los pasos del prefijo; al arrancar mueve a las bases lo que un almacén `Local` anterior dejó en `LocalPath`),
  `LocalDiskBlobStore` (una
  carpeta; escribe aparte y mueve, rechaza claves con `..`) y `S3BlobStore` (AWSSDK.S3 4, `ForcePathStyle`, sumas de
  verificación solo cuando hacen falta para que los compatibles no fallen, copia de prefijo con `CopyObject` y borrado por
  lotes de 1000, enlaces firmados con el nombre original), más `HandlerBlobStore`, que ejecuta el `FileStoreHandler` de
  una extensión dentro de una `ExtensionExecution` en cada operación. `FileStorageSettingsService` guarda los ajustes de los
  almacenes integrados (plano de control, página *Almacenamiento de ficheros*), `FileStores` resuelve el almacén de cada
  entorno y de cada archivo (`stored_file.storage`; vacío es el almacén de los ficheros antiguos) y `FileMigrationRunner`
  mueve los archivos entre almacenes; ver [Almacenamiento de ficheros](file-storage.md).
- `FileStorage` (scoped, `IFileStorage` del SDK): sube el contenido a un temporal calculando tamaño y SHA-256 (límite
  `MaxFileSize`, 2 GB por defecto; el navegador envía el archivo por partes y nada lo tiene entero en memoria), lo pone en `env/<base de datos del entorno>/files/<id>` del almacén actual del entorno y guarda la fila `stored_file` de la empresa de la
  sesión con ese almacén; dentro de código de extensión (`ExtensionExecution.Current`) la fila va en su transacción. Permisos sobre la
  tabla del archivo: `Read` para listar y descargar, `Modify` (o `Insert` para un campo) para subir y borrar; un archivo de
  una tabla ya desinstalada solo lo toca quien es SUPER. `DownloadAsync` devuelve un enlace firmado (S3 con
  `PresignedDownloads`) o el contenido.
- `StoredFileAttachments` (`IRecordAttachments`): el interceptor le pasa las filas borradas de cada guardado y marca para
  borrar sus adjuntos (sin filtro de empresa) en la misma transacción.
- `StorageCleanup`: job recurrente diario `dotfoundry:storage-cleanup` (cola `default`, 03:00 UTC, registrado al arrancar) que
  recorre los entornos y borra, con `OrphanGraceHours` de margen, los adjuntos cuyo registro ya no existe, los archivos
  `[Media]` que no referencia ninguna fila (también en tablas compañeras) y los objetos sin fila, en cada almacén que usan
  los archivos del entorno (un objeto solo cuenta como vivo en el almacén que dice su fila).
- `EnvironmentProvisioner` copia el prefijo del entorno en cada almacén que usan sus archivos al copiarlo (antes de dejarlo
  `Active`; el mensaje dice cuántos archivos), junto con el almacén elegido y sus ajustes, y lo vacía al borrarlo. La
  papelera y la purga dejan en su sitio los objetos de un almacén de extensión, con un aviso en el log.

## Registro de cambios

`DotFoundry.Data` + `DotFoundry.Runtime/ChangeLog` (20/11/2026, punto 3.6 del repaso; guía en
[Registro de cambios](sdk/change-log.md)):

- **Captura** (`DotFoundry.Data/ChangeLogCapture`): al final de `SavingChanges`, después de ganchos y reglas de campo,
  `EntityHooksInterceptor` compara los valores originales y actuales de cada fila con `TableMetadata.IsChangeLogged` y deja
  las entradas en `PlatformDbContext.ChangeLogBuffer.Staged` (sin consultar nada). En `SavedChanges` pasan a `Pending` con
  la clave ya conocida (la de una fila nueva la pone PostgreSQL) y, si no hay transacción abierta, se entregan; si la hay,
  las entrega `ChangeLogTransactionInterceptor` (un `DbTransactionInterceptor` que `EnvironmentRuntime.CreateContext`
  añade a todo contexto) al confirmarse y las descarta al revertirse. Un guardado que falla descarta lo suyo.
- **Cola** (`ChangeLogQueue`, singleton, `IChangeLogSink` en `PlatformDbContext.ChangeLog`): un `Channel` acotado
  (`ChangeLogOptions.Capacity`, 10.000 guardados). Con la cola llena el guardado espera hasta un segundo y después el lote
  va al log de la aplicación como error. `FlushAsync` agrupa por base de datos y escribe con `COPY … FROM STDIN (FORMAT
  BINARY)` en `"dotfoundry"."change_log_entry"`, en su propia conexión y transacción; si la base o la tabla ya no existen
  (`3D000`, `42P01`) descarta con aviso, y otro error se reintenta hasta `MaxAttempts` (5) antes de ir al log. Los
  valores de más de 8.000 caracteres se cortan.
- **Escritor** (`ChangeLogWriter`, `BackgroundService` del host): espera a que haya algo, junta un segundo y vacía la
  cola; al parar, vacía lo que quede. Sin él (kit de pruebas), escribe quien llama a `IChangeLog.FlushAsync`.
- **Lectura** (`ChangeLogService`, scoped, `IChangeLog`): `HistoryAsync` por tabla y `SystemId`, con el caption del campo si
  sigue existiendo. El FactBox `DotFoundry.UI/Pages/ChangeLogBox` vacía la cola antes de leer y usa `TableService` (permisos).
- **Retención** (`ChangeLogRetention`): job recurrente diario `dotfoundry:change-log-retention` (cola `default`, 02:00 UTC) que
  borra por lotes de 10.000, con SQL directo, lo anterior a `change_log_setup.retention_days` en cada entorno.
- `AddDotFoundryChangeLog(runWriter)` registra todo; lo llaman `AddDotFoundryPlatform` (con escritor) y `AddDotFoundryTestPlatform`
  (sin él).

## Enumerados extensibles

`MetadataCompiler.CompileEnums` (`MetadataCompiler.Enums.cs`) reúne cada `ExtensibleEnum<T>` de las extensiones del modelo
(y los de los campos que vienen de una librería común) con los valores de las clases `[ExtendsEnum]` instaladas, comprueba
`DF0170`–`DF0174` y deja el resultado en `MetadataModel.Enums`/`Enum(tipo)` y en `FieldMetadata.Enum` (también los `enum`
de C# de los campos y de las variables de página). Las páginas que nombran valores (las columnas de un kanban) se
comprueban contra él (`DF0175`). Los servicios del SDK los da `DotFoundry.Runtime/Extensibility/EnumServices`: `EnumValues`
(`IEnumValues`, singleton del contenedor de las extensiones) y `EnumImplementations` (`IEnumImplementations`, por ámbito),
que crea la implementación con `ExtensionExecution.CreateInstance` cuando hay una ejecución en curso. Ver
[Enumerados extensibles](sdk/enums.md) y [data.md](data.md#enumerados).

## API OData

`DotFoundry.Runtime/Api` publica las páginas API ([guía](sdk/api-pages.md)) en
`/{tenant}/{entorno}/api/{publisher}/{group}/{version}/{**path}` (`ApiEndpoints.MapDotFoundryApi`, que el host protege con
`SecurityDefaults.ApiPolicy`):

- `ApiModel`: el modelo EDM de una ruta (Microsoft.OData.Edm), con `company`/`companies`, un tipo y un conjunto por
  página, enumerados, navegaciones a las partes y acciones enlazadas; se guarda por `MetadataModel` y se rehace al
  instalar una extensión. `Csdl()` es el `$metadata`.
- `ApiQuery`: analiza `$filter`, `$orderby`, `$select`, `$expand`, `$top`, `$skip` y `$count` con
  `ODataQueryOptionParser` y los traduce a un `ListQuery`; el filtro es una `ListQuery.Condition` (expresión sobre la
  entidad, con los campos leídos por `TableQuery.ValueOf` y las comparaciones de `TableQuery.Condition`), así que
  calculados y campos de extensión filtran igual que en la lista.
- `ApiService`: resuelve el entorno (`tenant` = código del cliente) y la empresa por su `SystemId`, fija la sesión y
  atiende la petición con `TableService` (lectura, guardado con la versión `xmin` como etag, borrado),
  `EventDispatcher.ValidateAsync` por propiedad y `PageActionRunner` para las acciones `[ServiceEnabled]`. Escribe el
  JSON de OData con `Utf8JsonWriter` (`ApiJson` convierte los valores) y traduce las excepciones a errores de OData:
  400 (`ApiRequestException`, `FieldValidationException` con `target`, `PlatformException`), 403 (permisos), 404, 405,
  412 (etag), 428 (sin `If-Match`), 503 con `Retry-After` (`TransientDataException` o cualquier fallo transitorio de la
  base de datos). Un `PATCH` valida sus propiedades dentro del `InTransactionAsync` del guardado; una acción recibe una
  función que rellena sus opciones dentro de la propia transacción de la acción (`TableService.Enlist` hace de esa
  transacción la actual mientras se ejecuta).
- `ApiIdempotency` (19/12/2026): un `POST` con `Idempotency-Key` (no las operaciones de un `$batch`, marcadas con
  `ApiIdempotency.NestedItem`) reserva la clave en `api_idempotency_key` en su propia transacción, guarda la respuesta en
  memoria y la conserva si el estado es menor que 400; si no, libera la clave. Ver
  [Páginas API](sdk/api-pages.md#base-de-datos-ocupada-y-peticiones-repetidas).
- `ApiBatch` (13/11/2026): el `$batch` JSON. Valida el lote (ids, grupos seguidos, `dependsOn` hacia atrás, 100 como
  mucho) y pasa cada operación por `ApiService.HandleAsync` con un `HttpContext` propio (mismos servicios, usuario y
  cancelación; respuesta en memoria), sustituyendo `$<id>` por la `Location` de la operación anterior. Un grupo atómico
  corre dentro de `TableService.InTransactionAsync`: guardar, borrar (`TableService.DeleteAsync` por filtros) y las
  acciones (`PageActionRunner.RunAsync`) se unen a la transacción compartida (`TableService.CurrentTransaction`) en vez
  de abrir la suya, y `ApiService` le fija la empresa de cada operación.
- `Webhooks/` (13/11/2026): las suscripciones. `SubscriptionService` (scoped) atiende `/{tenant}/{entorno}/api/v1.0/
  subscriptions` (ruta aparte en `ApiEndpoints`), comprueba la dirección con `WebhookAddresses.Problem`, hace el
  *handshake* y guarda en `api_subscription` sin pasar por la página (`ApiSubscription.OnInsert` rechaza las altas que no
  vienen de ahí). `ApiChangeRecorder` (singleton) apunta en `api_change`, desde `EventDispatcher.AfterSaveAsync` y en la
  misma transacción, cada fila guardada de una tabla con suscripciones activas (las tablas suscritas de cada base, en
  memoria 15 s; `Invalidate` al crear o borrar una). `WebhookDispatcher` es un `BackgroundService` (solo con
  `RunJobServer`) que cada `Interval` recorre los entornos con un bloqueo consultivo de PostgreSQL por base
  (`pg_try_advisory_lock`), funde los cambios de cada fila, envía en paralelo con el `HttpClient` `dotfoundry-webhooks`
  (sin redirecciones; su `ConnectCallback` resuelve el nombre y rechaza las direcciones privadas, también si cambian
  después del alta), avanza `last_entry_no` o programa el reintento, desactiva tras `DisableAfter` y borra los cambios ya
  avisados y las suscripciones caducadas. `RunOnceAsync` es una pasada, la que llaman las pruebas. Opciones en
  `WebhookOptions` (sección `DotFoundry:Api:Webhooks`, [despliegue](deployment.md#variables-de-entorno)).

## Acciones de página

`DotFoundry.Runtime/Actions/PageActionRunner` ejecuta un método `[PageAction]`: comprueba el permiso con
`IPageActionAuthorizer` (`AllowAllActions` sin seguridad; `PermissionActionAuthorizer` con ella), abre un
`UnitOfWorkScope`, carga la fila o la selección rastreadas (`ActionTarget`: por ids o por los filtros de la lista,
también «todas las que coinciden»), instancia la clase que declara la acción, resuelve sus parámetros (`ActionContext<T>`,
la entidad, `IQueryable<T>`, `IDataContext`, `ICurrentUser`, servicios de la extensión, `CancellationToken`) y confirma.
Devuelve un `ActionOutcome` con las notificaciones, las páginas que la UI debe abrir (también una ficha nueva con
valores, `OpenNew`), los diálogos de texto (`Show`) y la dirección a la que navegar (`Hyperlink`). Un parámetro
`ActionFile` lo pide la UI antes de ejecutar y llega a `RunAsync(…, file)`. Guía de uso:
[Acciones](sdk/actions.md). `Availability(acción, fila)` evalúa
`Enabled`/`Visible` (`PageActionMetadata.EnabledWhen`/`VisibleWhen`) para la UI, y `RunAsync` se niega a ejecutar una acción
no disponible para la fila.

Orden de una acción (03/12/2026): permiso, disponibilidad, suscriptores `ActionEvent.OnBefore` (el primero que marca
`PageActionEvent.Handled` corta y el método no corre), el método, suscriptores `ActionEvent.OnAfter` y la confirmación. Si
falla después de un `CommitAsync`, lanza `PartlyCommittedException` y `PageActions` recarga la página además de mostrar el
error.

`NoCommit` pone `CommitDenied` durante toda la ejecución (`DF0602`). Cuando la acción recoge errores
(`PageActionMetadata.Collects`: `CollectErrors = On`, o `Default` en un diario), toda esa secuencia corre dentro de
`ErrorCollector.CollectAsync` y, si no se informó de nada, los cambios pendientes se guardan todavía dentro, así que las
reglas de campo (`EntityHooksInterceptor.ApplyFieldRules`) informan de todos los valores que rechazan; la acción falla
entonces con `CollectedErrorsException`, que muestra `Shared/ErrorsSheet`. `ErrorFixRunner` (scoped) ejecuta un
`IErrorFix` en su propio `UnitOfWorkScope` y su propia `ExtensionExecution`, tras comprobar que su extensión sigue
instalada (`DF0561`).

`DotFoundry.Runtime/Pages/PageRecordsRunner` calcula las variables de página: instancia la página en una
`ExtensionExecution` dentro de un `UnitOfWorkScope` que nunca se confirma, llama a `IAfterGetRecords<T>` con el tramo y a
`IAfterGetRecord<T>` con cada fila (restaurando antes los valores iniciales) y guarda el valor de cada `[PageVariable]`
con la fila (`TableEntity.SetPageVariable`); antes pone en la instancia el estado de la página (`[PageState]`) y deja
ese estado junto a cada fila para las condiciones por método. En el modelo, cada variable es un `FieldMetadata` con `IsVariable`
(`PageMetadata.Variables`, `PageMetadata.Field(propiedad)` resuelve campo o variable) cuyo `GetValue` lee ese valor.

### Triggers de página y preguntas al usuario

`DotFoundry.Runtime/Pages/PageTriggerRunner` (por ámbito) ejecuta `IOnOpenPage`, `IOnNewRecord<T>` (revierte),
`IOnQueryClosePage<T>` y los `AssistEdit`, cada uno con una instancia nueva de la página en su `UnitOfWorkScope` y su
`ExtensionExecution`. `PageStateStore` (por circuito) guarda el `[PageState]`; `PageActionRunner` lo restaura y lo guarda
alrededor de cada acción. Las preguntas (`IUserDialogs`) salen de `ExtensionExecution.GetService`: `RuntimeUserDialogs`
sobre el `DialogPresenter` del ámbito, con `PlatformDbContext.WroteInTransaction` (de `WriteTrackingInterceptor`) para
no preguntar después de escribir. Detalle en [dialogs-triggers.md](dialogs-triggers.md).

Los avisos de página (`IUserDialogs.Notify`/`Recall`) son eventos del mismo `DialogPresenter` (`Notified`, `Recalled`),
independientes de la superficie de diálogos: los escuchan la `NotificationBar` de la interfaz y el kit de pruebas, y en
un ámbito sin oyente (la API, un trabajo) no van a ninguna parte. Un botón de aviso que ejecuta código pasa por
`NotificationActionRunner`, que funciona como `ErrorFixRunner`: un `UnitOfWorkScope` y una `ExtensionExecution` nuevos y
el manejador creado con inyección de dependencias. `INotifications` (`NotificationService`) añade una fila de
`user_notification` al contexto de quien llama y, con `PlatformDbContext.OnCommitted`, avisa a `NotificationSignals` (un
singleton por entorno y usuario) cuando la transacción se confirma; ahí escucha la campana de cada pestaña abierta. Ver
[Notificaciones](sdk/notifications.md).

## Extensibilidad entre extensiones

En `DotFoundry.Runtime/Extensibility`:

- **`EventDispatcher`**: implementa `IEntityEventDispatcher` (eventos de tabla desde el interceptor) e `IEventPublisher`
  (eventos de integración `IIntegrationEvent`). Los suscriptores (`[EventSubscriber]`) se ejecutan en el orden de
  dependencias de las extensiones y dentro de la transacción de quien dispara el evento. Con un `HandledEvent`,
  `PublishAsync` para en el primero que lo marca. `ValidateAsync` corre `OnBeforeValidate`, las reglas y reacciones de validación y
  `OnAfterValidate` (`RunValidationAsync`, que restaura la fila si algo lanza); `CodeFieldValidation` es el mismo camino
  para `IDataContext.ValidateAsync`, en la transacción de quien llama. Antes de asignar, un campo cuya relación comprueba el framework
  (condicional, con `Where` o a un campo no único) se comprueba con `RelationChecks.ProblemAsync` (03/12/2026). `RenameAsync` publica `OnBeforeRename` y
  `OnAfterRename` para `EntityHooksInterceptor.RenameAsync`. Un suscriptor `Isolated` corre dentro de `TryRunAsync`
  (`InvokeAsync`) y su fallo se registra con `DF0603`; los suscriptores aislados de `OnAfterInsert/Modify/Delete` quedan
  fuera de la ronda normal y `EntityHooksInterceptor` los ejecuta tras la cascada, como una ronda más
  (`AfterSaveIsolatedAsync`).
- **`ExtensionExecution`** (AsyncLocal): todo código de extensión corre dentro de una, que resuelve servicios del
  `ExtensionServiceProvider` del modelo (lo registrado en `IExtensionStartup.ConfigureServices`) y reenvía los de la
  plataforma.
- **`ExtensionLifecycleRunner.ReconcileAsync`**: ejecuta los pasos `ExtensionLifecycle` (install/upgrade por entorno y
  por empresa) según `dotfoundry.installed_extension` y las etiquetas de `dotfoundry.upgrade_tag`. Se llama al iniciar el
  entorno, al instalar o desinstalar y al crear una empresa.
- **Jobs** (03/12/2026): la [cola de trabajos](job-queue.md) del entorno (`Runtime/JobQueue`, tabla
  `job_queue_entry`) dice qué corre y cuándo. `JobQueueDispatcher` (`BackgroundService`, solo con `RunJobServer`; se
  despierta al confirmar una entrada preparada) recupera las entradas caídas y toma las que tocan con `FOR UPDATE SKIP
  LOCKED`, una por categoría; las encola en la cola `extensions` de Hangfire como `ExtensionJobRunner.RunEntryAsync`, que
  ejecuta el job, escribe `job_queue_log_entry`, reprograma, borra o reintenta y publica los eventos de la cola.
  `JobQueueSeeder` crea las entradas de los `[Job(Cron)]` desde `ReconcileAsync`; `IJobScheduler` (entradas de un solo
  uso) e `IJobQueue` las crean desde código; `NextRunCalculator` calcula la próxima ejecución (Cronos).
- **Servicios en segundo plano**: los que recorren filas pendientes (`JobQueueDispatcher`, `EmailDispatcher`,
  `FileMigrationRunner`) derivan de `Runtime/Hosting/WakeableService`: una pasada cada intervalo, o enseguida con `Wake()`.
  Una pasada que falla, también por una operación cancelada que no es la parada, se registra y la siguiente se ejecuta: una
  excepción que sale de un `BackgroundService` para todo el host.
- **Conjuntos de permisos en código**: `IPermissionSetSync` (real en `DotFoundry.Security/Services/PermissionSetSync`) los
  copia a `dotfoundry_security.permission_set` como del sistema.

## Extensiones instalables

En `DotFoundry.Runtime/Extensions`, un catálogo por entorno:

1. **Subir**: `ExtensionPackageService` guarda el `.nupkg` en `dotfoundry.extension_package` (estado `Uploaded`). El
   paquete llega de la acción «Upload» o descargado de una galería NuGet por `ExtensionGalleryService.InstallAsync`
   (`Extensions/Gallery`, ver [galleries.md](galleries.md)), que lo guarda con su origen (`source`) y `auto_install`: con
   esa marca, el job de validación lo instala en cuanto lo da por válido.
   `ExtensionPackageReader` lo abre: el id del paquete es el id de la extensión y el ensamblado está en `lib/net10.0`.
2. **Validar**: `ExtensionValidationJob` (cola `validation`) llama a `ExtensionValidator.ValidateAsync` con lo instalado
   (`ExtensionValidationOptions`: las extensiones del host, el contenido de los paquetes instalados y el plan de esquema
   del entorno). Compila el paquete en un `ExtensionLoadContext` aparte; si es una versión nueva de una extensión de la
   que dependen paquetes instalados, los vuelve a cargar en contextos propios contra ella, para comprobar que siguen
   compilando. Comprueba las versiones (`CheckVersions`, ver [Dependencias y versiones](sdk/create-extension.md#dependencias-y-versiones)),
   compila los metadatos (un error que viene de una dependiente instalada la nombra), los compara con la versión instalada
   (`ModelCompatibility`, como avisos; ver [Cambios incompatibles entre versiones](sdk/breaking-changes.md#al-actualizar-una-versión-instalada))
   y pide a `EnvironmentRuntime.PlanSchemaAsync` el plan de esquema que se aplicaría
   (`SchemaSynchronizer.PlanAsync`, sin ejecutar nada; ver [data.md](data.md#sincronización-del-esquema)). Descarga
   todo y deja el informe (estado `Valid` o `Invalid`; los estados van de `Uploaded` y `Validating` a `Installed`,
   `Failed` o `Uninstalled`).
3. **Instalar**: `ExtensionCatalog.InstallAsync` descarga los paquetes que dependen de la extensión, carga el paquete en
   un `AssemblyLoadContext` recolectable, vuelve a comprobar las versiones (`ExtensionVersionException` si no se puede:
   bajada de versión, dependencia ausente o más antigua, o un dependiente que necesita otra versión), recarga los
   dependientes, recompila el modelo, lo publica con los servicios de las extensiones y sincroniza el esquema (si algo
   falla, vuelve a los contextos y al modelo anteriores); después corren el ciclo de vida, los jobs y los conjuntos de
   permisos. Sin reiniciar. En un entorno de producción, si ya había algo instalado, antes de tocar el esquema copia la
   base (`EnvironmentSnapshots.BackupAsync`, ver [entornos](environments.md#papelera-y-copias)). El contenedor de servicios del
   modelo anterior se libera dos minutos después, para que terminen las peticiones que lo usaban, y el evento
   `EnvironmentRuntime.ModelReplaced` avisa a los circuitos abiertos.

Solo el personal de la plataforma sube, valida, instala o desinstala (`DF0120`). La validación también examina el IL del
paquete (`AssemblyInspector`): rechaza las API fuera de la lista blanca (`DF0121`, `ExtensionApiPolicy`) y las
referencias a tipos o miembros que no existen (`DF0122`), y deja en *Needs consent* un paquete cuyos únicos hallazgos
están en las bibliotecas que trae (`DF0410`); en ejecución, el contenedor de la extensión no entrega servicios internos de la plataforma (`DF0123`).
Ver [seguridad](security.md#extensiones-código-de-confianza).
4. **Desinstalar**: `UninstallAsync(id, withDependents)` quita la extensión del modelo; sus tablas y datos se quedan.
   Si otra instalada depende de ella se rechaza, salvo con `withDependents`, que quita también los dependientes
   (`ExtensionGraph.DependentsOf`) en un solo cambio de modelo; un dependiente compilado en el host la impide siempre.

Al arrancar, `ExtensionCatalog.LoadInstalledAsync` carga lo que está `Installed`; un paquete cuya dependencia falta o es
más antigua que la mínima no se carga y queda *Failed* con el motivo, sin impedir que arranque el resto.

Cómo resuelve ensamblados `ExtensionLoadContext`: los de la plataforma que el host ya cargó (`DotFoundry.Sdk`, la
BCL, EF Core…) se comparten con el contexto por defecto; un ensamblado de extensión (con `[assembly: Extension]`) nunca
se comparte por nombre, porque un host puede referenciar extensiones compiladas con él (y las pruebas referencian las muestras).
Una dependencia (otra extensión) se resuelve con el ensamblado que ya está en el modelo, salvo la propia extensión del
paquete, que es la versión que se sustituye; lo demás sale del paquete. Una extensión compilada con el host
(`PlatformOptions.Extensions`, `ExtensionCatalog.BuiltInExtensions`) no se puede instalar además como paquete: la
validación lo rechaza («is compiled into the host»), `InstallAsync` también, y al arrancar se salta con un aviso el
paquete instalado de una extensión que ahora compila el host. La extensión de sistema
(`dotfoundry.system`, esquema `dotfoundry`) es la propia plataforma: sus tablas pasan por el mismo compilador y sincronizador.

## Entornos

`EnvironmentRegistry` (singleton) tiene un `EnvironmentRuntime` por entorno activo, más el del plano de control
(`admin`). Cada runtime tiene su cadena de conexión, su `MetadataModelProvider`, su `ExtensionCatalog` y crea sus
ámbitos (`CreateScope`). `EnvironmentAccessor` (scoped) es la sesión; lo que depende del entorno
(`IMetadataModelProvider`, `ExtensionCatalog`, `IDbContextFactory<PlatformDbContext>`, `SchemaSynchronizer`) se resuelve a
través de él. Detalle en [environments.md](environments.md).

## Hangfire

Hangfire guarda sus tablas en la base `dotfoundry` (plano de control). Colas del servidor de jobs:

| Cola | Para qué |
| --- | --- |
| `default` | Lo que no declara cola |
| `validation` | Validar paquetes de extensión (`ExtensionValidationJob`) |
| `environments` | Crear, copiar y borrar entornos (`EnvironmentJobs`), copiar empresas y purgar la papelera (`dotfoundry:environment-snapshots`) |
| `extensions` | Jobs declarados por las extensiones: cada entrada de la cola de trabajos que toma el despachador (`ExtensionJobRunner.RunEntryAsync`) |
| `reports` | Informes en segundo plano (`ReportJobs`), que actúan como el usuario que los pidió; ver [informes](reports.md#segundo-plano-y-bandeja) |

Los jobs reciben el entorno por parámetro y abren su ámbito con `EnvironmentRuntime.CreateScope`; actúan como usuario del
sistema, salvo los informes y los jobs que encola una extensión (como quien los encoló; ver
[Servicios y trabajos en segundo plano](sdk/services-jobs.md)), que fijan su identidad con `IUserImpersonation` (`ScopeIdentity`, que `PrincipalCurrentUser`
consulta antes que la cookie o el token). El panel es `/jobs` (solo `Administrator`, de solo lectura fuera de desarrollo).

## Telemetría

Los ejecutores de acciones, trabajos, suscriptores, triggers de página e informes abren un `TelemetryContext` con la
extensión cuyo código corre; `ExtensionTelemetry` envía las señales `DFT` de la plataforma y los eventos propios de las
extensiones (`ITelemetry<T>`) al log de la instancia y, donde el personal lo permite, al publicador de la extensión.
Cada contexto de base de datos lleva además `LongRunningQueryInterceptor`. Ver [Telemetría](telemetry.md#cómo-funciona).

## Servicios sustituibles

`AddDotFoundryPlatform` registra con `TryAdd` unas implementaciones por defecto que la seguridad (u otro host) sustituye:

| Contrato | Por defecto | Con `DotFoundry.Security` |
| --- | --- | --- |
| `ICurrentUser` | `DevelopmentUser` | `PrincipalCurrentUser` (cookie, token o sistema) |
| `IPermissions` | Sin registrar: quien lo usa cae en `AllowAllPermissions` | `PrincipalPermissions` (RBAC, con `PermissionCache`) |
| `IPageActionAuthorizer` | `AllowAllActions` | `PermissionActionAuthorizer` |
| `IAdminCenterAccess` | `AllowAllAdminCenterAccess` (superadministrador) | `PlatformAdminCenterAccess` (superadministrador, técnico o propietario; [centro de administración](admin-center.md)) |
| `IEnvironmentMembership` | todos son miembros | `OrganizationEnvironmentMembership` (por `customer_member`) |
| `IPermissionSetSync` | `NoPermissionSetSync` | `PermissionSetSync` |
| `IUserImpersonation` | `NoUserImpersonation` (sigue como el usuario del ámbito) | `UserImpersonation` (principal del usuario con Identity; rechaza los borrados o bloqueados) |
| `ReportLimits` | 100.000 filas, lotes de 1.000 y de 500 padres | — |
| `IReportRenderer` | Ninguno: sin motores, un informe no se puede generar | `AddDotFoundryReporting()` (proyecto `DotFoundry.Reporting`) registra el PDF y el Excel |
| `ChangeLogOptions` | Cola de 10.000 guardados, un segundo de espera y de intervalo, 5 intentos | — |
| `TimeProvider` | `TimeProvider.System` | — (las pruebas usan `FakeTimeProvider`; el código de extensión recibe el mismo reloj del host, `EnvironmentRuntime` se lo pasa a `ExtensionServiceProvider`) |

`PlatformOptions.ExtensionServiceOverrides` se aplica después de los `IExtensionStartup` al construir el
`ExtensionServiceProvider` de cada modelo: es como el [kit de pruebas](extension-testing.md) sustituye un servicio de
una extensión (`DotFoundryTestOptions.ReplaceService`). `AddDotFoundryTestPlatform` (en `DotFoundry.Testing`) registra la plataforma
para pruebas con los mismos servicios que el host, la identidad de la sesión de prueba en `ICurrentUser`/`IPermissions`,
`PermissionActionAuthorizer` sobre esos permisos y, si se le pasa, un `IJobScheduler` que anota en vez de encolar; lo
usan tanto el kit como `tests/DotFoundry.Tests`.
