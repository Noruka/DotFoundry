# Datos y esquema

[English](../data.md) · **Español**

Cómo se guarda todo en PostgreSQL 18: qué bases de datos hay, cómo se nombra cada objeto, cómo se construye el modelo de
EF Core y qué hace el sincronizador de esquema. Para escribir tablas desde una extensión, ver [Tablas](sdk/tables.md).

## Bases de datos y esquemas

| Base de datos | Esquemas | Contenido |
| --- | --- | --- |
| `dotfoundry` (cadena de conexión `dotfoundry`) | `dotfoundry_control`, `dotfoundry_security`, `hangfire` | Plano de control (organizaciones, sus miembros y entornos), usuarios, roles, permisos y clientes OpenIddict, jobs de Hangfire |
| `dotfoundry_env_<cliente>_<entorno>` (una por entorno) | `dotfoundry` + uno por extensión (`acme_customers`, `fabrikam_vehicles`…) | Datos de negocio y tablas de sistema del entorno |

El prefijo de las bases de entorno es `PlatformOptions.EnvironmentDatabasePrefix` (`dotfoundry_env_`); si el nombre pasara de
63 caracteres se recorta y se le añade un hash. El usuario de PostgreSQL necesita `CREATEDB` y `CREATEROLE` (cada entorno recibe su propio rol). Ver [environments.md](environments.md).

## Nombres físicos

- Una tabla es `<esquema de la extensión>.<nombre>`; una columna, el nombre del campo. El nombre es el de C# en snake_case
  (`SalesLine` → `sales_line`, `CreditLimit` → `credit_limit`) salvo que `[Table("…")]` o `[Field("…")]` den otro
  (19/12/2026; antes ambos atributos eran obligatorios). Todo en snake_case (`^[a-z][a-z0-9_]*$`, validado por
  `Identifiers` y por el analizador: `DF0003`, también para un nombre sacado del de C#). Toda propiedad pública de lectura
  y escritura de una tabla es un campo; `[NotMapped]` deja una fuera.
- El nombre físico **es** la identidad (10/10/2026): cambiarlo es otra tabla o columna, y los datos se migran con el paso
  de actualización. Una clase o propiedad con nombre declarado se puede renombrar libremente; una sin él se lleva su
  nombre físico consigo. La sincronización no deja datos atrás en silencio: una columna que ya no está en el modelo, y una
  tabla que ya no está en el esquema de una extensión, son cambios destructivos (abajo), y el mensaje dice qué
  `[Field("…")]` o `[Table("…")]` conserva el nombre antiguo. Las tablas del esquema propio de la plataforma
  (`dotfoundry`) no se comprueban: también guarda tablas fuera del modelo (almacenamiento de archivos).
- **Los nombres de objeto son únicos** en un entorno por nombre de clase, sea cual sea el namespace (19/12/2026): dos
  tablas, páginas, informes, consultas, widgets, Role Centers, extensiones de tabla o de página… con el mismo nombre de
  clase en las extensiones instaladas dan `DF0006`. Una extensión pone su prefijo a los nombres genéricos
  (`FabrikamVehicle`), así un nombre siempre apunta a un objeto. Los campos también: una extensión de tabla no puede añadir
  un campo con el nombre de un campo de la tabla o de otra extensión suya (`DF0050`), así la tabla puede añadir campos en
  una versión posterior sin chocar con una extensión.
- El **caption** (el texto que ve el usuario, y su clave de traducción) es `[Caption]` o, si no, el nombre de C# separado
  en palabras (`CreditLimit` → "Credit Limit"), en tablas, campos, páginas, widgets, Role Centers e informes, como en los
  valores de enumerado.
- Una extensión de tabla es una tabla compañera con el **mismo nombre** que la tabla base, en el esquema de quien extiende.
- Claves foráneas de relación: `fk_<tabla>_<campo>`; las de extensión de tabla, por `system_id` con borrado en cascada.
  Todas llevan `ON UPDATE CASCADE`: renombrar una fila (cambiar su clave) arrastra a las que la referencian. Una relación
  sin destino único (una condicional, de `ITableRelations<T>`, o una a un campo no único) no es clave foránea: la comprueba
  `RelationChecks` al guardar y al borrar, y el renombrado la actualiza cuando su destino es único. Una relación a una clave
  compuesta completada por la fila lleva una clave foránea compuesta cuyo `SET NULL` solo vacía la columna de la relación.

## Columnas de sistema

`TableEntity` aporta, en este orden al final de la tabla:

| Columna | Propiedad | Notas |
| --- | --- | --- |
| `company_name` | `CompanyName` | Solo en tablas por empresa; va **delante** en la clave primaria |
| `system_id` | `SystemId` | uuid v7, índice único; lo asigna el interceptor si viene vacío |
| `system_created_at`, `system_created_by` | `SystemCreatedAt/By` | Al insertar |
| `system_modified_at`, `system_modified_by` | `SystemModifiedAt/By` | Al insertar y modificar |
| `xmin` | (sombra) | Columna del sistema de PostgreSQL usada como token de concurrencia optimista; no se crea |

Una tabla compañera de extensión no lleva su propia versión: la fila extendida comprueba la suya y arrastra a las compañeras.

## El modelo de EF Core

`DotFoundry.Data/PlatformDbContext` es el único `DbContext` de datos de negocio y no tiene `DbSet` escritos a mano:

- `OnModelCreating` recorre `MetadataModel.Tables` y mapea cada tipo CLR a su tabla. Solo entran las propiedades con
  `[Field]` y las de sistema (`StoredFields`); un campo calculado (FlowField o `[Computed]`) no es columna.
- `TableEntity` y `TableExtension` se excluyen del modelo (`modelBuilder.Ignore`): si no, entraban por la propiedad
  `AttachedExtensions`.
- Solo un campo `[AutoIncrement]` se declara `UseIdentityByDefaultColumn`; el resto de la clave es `ValueGeneratedNever`
  (la convención de Npgsql haría identidad de cualquier clave entera de una columna).
- Relaciones sin navegaciones: claves foráneas con `HasOne().WithMany()`; el código de negocio hace un join con LINQ si lo
  necesita. Entre dos tablas por empresa la clave lleva la empresa: `(company_name, campo) → (company_name, clave)`.
- Las claves secundarias (`[Index]`, `[Unique]`) son índices con nombre propio (`ix_…`/`ux_…`), con la empresa delante en
  las tablas por empresa; un único es parcial y deja fuera las filas con un texto vacío en alguno de sus campos.
- Filtro global por empresa en las tablas `DataPerCompany`: `CurrentCompany == null || e.CompanyName == CurrentCompany`.
- `FingerprintModelCacheKeyFactory` cachea un modelo por huella del `MetadataModel` (combinación de extensiones) y cifrado
  de secretos (uno por host), así que instalar una extensión produce un modelo nuevo y los contextos existentes siguen con el suyo.
- El SQL escrito a mano entrecomilla sus nombres con `SqlIdentifiers` (`DotFoundry.Data`), nunca a mano; los valores van como parámetros.
- Las consultas genéricas toman los métodos de LINQ que llaman de `Querying/LinqMethods`, que busca cada uno una sola vez.
- `Query(TableMetadata)` da un `IQueryable<TableEntity>` sin tipo estático para la UI genérica.

Una tabla virtual (`TableType.Virtual`, 15/10/2026) no entra en el modelo de EF Core ni el sincronizador le crea tabla:
sus filas las da su origen ([Tablas virtuales y de metadatos](sdk/virtual-tables.md#tablas-virtuales-y-orígenes)). Su nombre físico solo sirve para
los permisos (`esquema.tabla`) y las direcciones.

`DotFoundry.Security` tiene su propio `SecurityDbContext` clásico con migraciones (`dotfoundry_security`); no pasa por el
sincronizador. Ver [security.md](security.md#esquema-y-migraciones).

## Sincronización del esquema

`DotFoundry.Data/SchemaSynchronizer.SynchronizeAsync` compara el modelo de EF Core con lo que hay en PostgreSQL
(`information_schema`, `pg_constraint`) y aplica lo que falta. No hay archivos de migración.

**Se aplica solo:**

- Esquemas, tablas y columnas nuevas. Una columna obligatoria lleva en PostgreSQL el valor por defecto de su tipo, así un
  `INSERT` externo o una columna añadida a una tabla con filas no fallan.
- Ampliaciones sin pérdida: `varchar(n)` a uno más largo o a `text`; `smallint` → `integer` → `bigint`.
- Índices y claves únicas, y las claves foráneas de las relaciones, al final del lote (incluidas las claves únicas que
  necesita una relación a `SystemId`). Una relación `SetNull` entre tablas por empresa se crea con
  `ON DELETE SET NULL (campo)`, para que al borrar la fila destino solo se vacíe el campo y no `company_name`; las que se
  crearon antes sin la lista de columnas se rehacen solas (15/10/2026), igual que las que no tienen `ON UPDATE CASCADE`
  (03/12/2026; se rehacen `NOT VALID` y se validan después, sin bloquear escrituras).
- Crear y quitar las claves secundarias declaradas (`ix_…`, `ux_…`). Un índice único sobre datos que ya se repiten falla
  al sincronizar, con el error de PostgreSQL: se limpian los datos (en un paso de actualización) antes de declararlo.
- Convertir una columna en identidad (adelantando el contador con `setval` al mayor valor existente) o quitarle la
  identidad conservando sus valores.
- Borrar las tablas y columnas marcadas `[Obsoleted(ObsoleteState.Removed)]`.

**Se rechaza** con `DestructiveSchemaChangeException` (y el arranque se detiene con el detalle): una columna o una tabla
de una extensión que está en la base de datos pero ya no en el modelo (se borraría, o se quedaría atrás con sus datos; ver
[Nombres físicos](#nombres-físicos): una tabla quitada del código pasa por `[Obsoleted]` como una columna), cambiar un tipo, acortar una longitud o hacer obligatoria una columna que no lo era. El camino es marcar el
campo `[Obsoleted(ObsoleteState.Pending)]`, migrar los datos en un paso de actualización y después `Removed`. El parámetro
`force` existe para pruebas y herramientas, no para el host.

El sincronizador corre al arrancar cada entorno (si `PlatformOptions.SynchronizeSchemaOnStartup`), al instalar una
extensión y al crear un entorno. Devuelve un `SchemaSyncReport` con las sentencias aplicadas.

**Sin bloquear la tabla** (03/12/2026, informe de solidez): en una tabla que ya existe, un índice nuevo o rehecho se
construye con `CREATE INDEX CONCURRENTLY` (y el viejo se quita con `DROP INDEX CONCURRENTLY`), fuera de la transacción del
lote; una clave foránea nueva se añade `NOT VALID` y se valida después con `VALIDATE CONSTRAINT`, que no impide escribir.
El lote empieza con `SET lock_timeout = '15s'`: si una sentencia no consigue su bloqueo en ese tiempo (una transacción
larga sobre la tabla), falla y el cambio se reintenta en el siguiente arranque o instalación, en lugar de dejar en cola a
todas las peticiones detrás de ella. Un índice que se quedó a medias (`indisvalid = false` tras un fallo) se rehace. Estas
líneas de control no salen en el plan.

### Plan de esquema

`SchemaSynchronizer.PlanAsync` calcula lo mismo sin ejecutar nada (punto 5.2 del repaso, 13/11/2026) y devuelve un
`SchemaPlan`: los cambios (`SchemaPlanItem`, con `Add`, `Change` o `Remove` y si pierden datos), las sentencias y los
cambios destructivos. `SynchronizeAsync` es `PlanAsync` más la ejecución. La validación de un paquete lo usa con el modelo
que resultaría de instalarlo (`EnvironmentRuntime.PlanSchemaAsync`, con un `PlatformDbContext` propio sobre ese modelo),
así el informe dice qué se creará antes de pulsar «Install»:

```text
OK  Schema: 3 change(s) when installed.
      + table fabrikam_vehicles.vehicle
      + column fabrikam_vehicles.customer.fleet_size (integer, default 0)
      - column fabrikam_vehicles.vehicle.fax (declared removed: its data is deleted)
WARN Schema: column fabrikam_vehicles.vehicle.fax (declared removed: its data is deleted).
ERR Schema: destructive change fabrikam_vehicles.vehicle.plate: … Mark it [Obsoleted] and move the data in an upgrade step.
```

Un cambio destructivo deja el paquete *Invalid*; borrar lo marcado `[Obsoleted(Removed)]` sale como aviso porque se
pierden datos a propósito.

## Empresas

Toda tabla es por empresa salvo `[Table("x", DataPerCompany = false)]`. Detalle (columna, filtro, asignación, relaciones
entre tablas compartidas y por empresa, `DF0030`) en [environments.md](environments.md#empresas-datapercompany).

`[Table("x", CopyWithCompany = false)]` deja una tabla por empresa fuera de *Copy company* (`DF0258` en una tabla que no
es por empresa); ver [copiar empresa](environments.md#copiar-empresa).

## Campos autoincrementales

`[AutoIncrement]` solo en un `[Key]` de tipo `int`, uno por tabla (`DF0070`). Es una columna
`GENERATED BY DEFAULT AS IDENTITY`; mientras la fila no está insertada vale 0 y la UI lo muestra vacío y de solo lectura.
Ver [Tablas](sdk/tables.md#campos-autoincrementales-autoincrement).

## Propiedades de campo

Las propiedades de campo se declaran en la tabla con atributos y son reglas de la tabla, no de la
pantalla (12/11/2026, puntos 2.4 y 2.7 del repaso del sistema base):

| Atributo | Tipos | Qué hace | Error si no se cumple |
| --- | --- | --- | --- |
| `[MaxLength(n)]` (DataAnnotations) | `string` | Crea `varchar(n)` y rechaza un texto de más de `n` caracteres | «The length of the string is 60, but it must be less than or equal to 50 characters. Value: …» |
| `[NotBlank]` | solo texto | Rechaza el texto vacío o de solo espacios. En un número el 0 es su valor por defecto, no un vacío (12/11/2026) | «Name must have a value.» |
| `[MinValue(x)]` / `[MaxValue(x)]` | numéricos y fechas | Rechaza un valor fuera del límite. `x` es un número o, para un `decimal` exacto o una fecha, texto invariante (`"0.01"`, `"2020-01-01"`) | «The value 120 is too large. The maximum value allowed is 100.» (y «too small … minimum») |
| `[DecimalPlaces(min, max)]` | `decimal`, `double` | Redondea a `max` decimales al validar y al guardar, sin aviso (12/11/2026); la UI muestra al menos `min` | — |
| `[BlankZero]` | numéricos | La UI pinta vacío el 0 (lista, FactBox, cabecera de FastTab, widgets, planificación); la tabla y la API guardan 0 | — |

```csharp
[Key, MaxLength(20), NotBlank, Field("no")] public string No { get; set; } = "";
[DecimalPlaces(2, 2), MinValue(0), Field("credit_limit")] public decimal CreditLimit { get; set; }
[DecimalPlaces(0, 1), MinValue(0), MaxValue(50), Field("discount_pct")] public decimal DiscountPct { get; set; }
[MinValue("2020-01-01"), Field("customer_since")] public DateOnly? CustomerSince { get; set; }
```

El compilador los deja en `FieldMetadata` (`MaxLength`, `NotBlank`, `MinValue`/`MaxValue` ya convertidos al tipo del
campo, `DecimalPlaces` como `FieldDecimals`, `BlankZero`) y rechaza lo incoherente: `DF0130` (`[MaxLength]` fuera de un
texto o con longitud no positiva), `DF0131` (límites en un tipo que no es número ni fecha, que no encajan o con el
mínimo mayor que el máximo), `DF0132` (`[DecimalPlaces]` fuera de `decimal`/`double` o con valores imposibles),
`DF0133` (`[NotBlank]` fuera de un texto guardado, `[BlankZero]` fuera de un número) y `DF0134` (un `Range` de página que
ofrece valores que la tabla rechaza). Los cuatro primeros también los marca el analizador en el editor.

Una sola clase, `DotFoundry.Metadata/FieldRules` (`Normalize`, `Check`, `Apply`), tiene la regla, y se aplica en todos los
caminos:

- **Ficha, lista editable, planificación y API**: `EventDispatcher.ValidateAsync` la aplica antes de las [reglas de validación](sdk/validations.md); el
  error es una `FieldValidationException` del campo, que la UI pinta junto a él y la API devuelve como 400
  `ValidationFailed` con `target` (el nombre del campo en la API).
- **Código de una extensión** (`IDataContext`, acciones, suscriptores, jobs, upgrade): `EntityHooksInterceptor` la
  aplica al guardar, después de ganchos y suscriptores, a cada fila nueva en todos sus campos y a cada fila modificada
  solo en los campos que cambian (también a las filas de extensión de tabla). Así, una fila antigua que incumple una regla
  añadida después se sigue pudiendo editar en lo demás. Un error deshace la transacción como cualquier otro.
- **Tablas virtuales**: `TableService.SaveAsync` la aplica antes de llamar al origen.
- **Red final**: si aun así PostgreSQL rechaza un texto largo (22001, por ejemplo una columna más corta que su
  `[MaxLength]` cambiada a mano), `TableService` lo traduce: al campo que se pasa de su `[MaxLength]` o, si no hay
  ninguno, a «A text value is too long for its field in …». Nunca llega el mensaje de Npgsql.

Con la inserción al completar la clave, un `[NotBlank]` fuera de la clave impide insertar la fila hasta rellenarlo; en
una ficha así conviene `[Page(DelayedInsert = true)]`.

## Enumerados

Un campo enumerado se guarda como `integer` (`NOT NULL` con valor por defecto 0, salvo que la propiedad sea anulable):

- Un `enum` de C# guarda su valor entero; los `[Flags]` combinan bits.
- Un [`ExtensibleEnum<T>`](sdk/enums.md) guarda su ordinal. `PlatformDbContext` registra en
  `ConfigureConventions` un conversor por tipo (para que EF Core no lo tome por una entidad) y en cada campo el conversor
  del modelo (`ExtensibleEnumConversion.For`), que lee el ordinal con los valores del entorno: el valor declarado o, si su
  extensión ya no está instalada, un valor desconocido (`IsUnknown`), siempre la misma instancia por ordinal.

Los valores de cada enumerado en un entorno los reúne el compilador en `EnumMetadata` (`MetadataModel.Enum(tipo)`,
`FieldMetadata.Enum`): los de la clase más los de las clases `[ExtendsEnum]` de las extensiones instaladas, con su
caption, estilo, extensión e implementaciones. Es lo único que consultan filtros (`FilterExpression`, `TableQuery`), API,
interfaz, kanban, calendario, diagramas e informes para nombrar, listar y leer valores; nunca un registro estático, porque
cada entorno tiene sus extensiones y los ensamblados se descargan al desinstalar.

## Claves secundarias

Una tabla declara índices sobre sus campos (19/10/2026):

```csharp
[Table("approval_document"), Index(nameof(DocumentType), nameof(DocumentDate))]
public sealed class ApprovalDocument : TableEntity
{
    [Unique, MaxLength(50), Field("external_id")] public string ExternalId { get; set; } = string.Empty;
}
```

- `[Index(campos…)]` en la clase, por nombre de propiedad y en ese orden; `Unique = true` impide repetir la combinación.
  `[Unique]` en un campo es el atajo de un único de un campo.
- La unicidad es por empresa en las tablas por empresa, y no cuenta las filas con un texto vacío o nulo en alguno de los
  campos (los textos empiezan vacíos).
- `TableService` traduce la violación (23505) a `FieldValidationException` en el primer campo: «There is already a … with
  … '…'», también en la API y en los campos de una extensión de tabla, que declara sus índices en su propia clase.
- Los campos son columnas de la propia tabla: ni calculados, ni FlowFilter, ni de sistema salvo `SystemId`; sin campos,
  repetidos, el mismo índice dos veces o en una tabla virtual es `DF0110`.

## Campos secretos

`[Secret]` en un campo de texto guardado (03/12/2026, auditoría S-07) es para contraseñas, tokens y claves de servicios
externos (la configuración de una integración, por ejemplo):

- En la base de datos va **cifrado** con las claves de Data Protection de la instancia (`DOTFOUNDRY_KEYS_PATH`): la columna
  guarda `dfs1:` y el texto protegido (`DotFoundry.Data/SecretValues`, convertidor de valor de EF Core en
  `PlatformDbContext`; cada host tiene el suyo, `PlatformDbContext.Secrets`). El código de la extensión lee y escribe el texto en claro, como cualquier campo. Un valor guardado
  antes de marcar el campo (sin el prefijo) se lee tal cual y se cifra al volver a guardarse.
- No sale de la plataforma: la API no lo publica (una página de API que lo incluye es un error de compilación), Excel no
  lo exporta ni lo importa y el registro de cambios lo anota como `***`.
- La interfaz lo edita como contraseña (`FieldControl.Password`) y no enseña el valor guardado.
- Solo en texto guardado: en un número, un calculado o un `[FlowFilterField]` es el error `DF0133`.

Si se pierden las claves de Data Protection (el volumen `dotfoundry-keys`), los secretos no se pueden descifrar y hay que
volver a escribirlos: el volumen entra en las copias de seguridad ([despliegue](deployment.md#copias-de-seguridad)).

## Campos JSON (jsonb)

Un campo de tipo `System.Text.Json.JsonDocument` es una columna `jsonb` de PostgreSQL con un documento JSON de la forma
que decida la extensión (19/10/2026: el framework solo da el tipo y el filtrado; lo que la extensión guarde
dentro es cosa suya):

```csharp
[Field("values"), Caption("Values")]
public JsonDocument Values { get; set; } = JsonDocument.Parse("{}");   // obligatorio: la columna empieza en {}

[Field("attributes")] public JsonDocument? Attributes { get; set; }      // anulable
```

- **Filtrar y ordenar por una clave**: el nombre del campo, una barra y la ruta de claves, `Values/department` o
  `Values/address/city`. Vale en `ListQuery` (`ListFilter`, `ListSort`, también `ListFilter.Of("Values/department",
  "SA*|HR")` con la sintaxis de filtros), en la dirección de una lista (`/documents?Values/department=SALES`) y en la API
  (`$filter=values/department eq 'SALES'`, `startswith(values/department, 'SA')`, `$orderby=values/address/city`). El
  valor se compara como **texto**, sin distinguir mayúsculas, como `campo #>> '{clave}'` de PostgreSQL: una clave que no
  está es vacía (`''` la encuentra) y un número es su texto. Filtrar por el campo entero, sin clave, es un error.
- **En el código**, EF Core y Npgsql traducen las consultas sobre el documento a los operadores de `jsonb`, también con
  números y claves anidadas:

  ```csharp
  data.Query<Document>().Where(d => d.Values.RootElement.GetProperty("department").GetString() == "SALES");
  data.Query<Document>().Where(d => d.Values.RootElement.GetProperty("amount").GetDecimal() > 1000m);
  ```

  Un documento es inmutable: para cambiarlo se asigna uno nuevo (`row.Values = JsonSerializer.SerializeToDocument(dict)`).
- **En la UI** se edita como texto JSON (`Textarea` por defecto; un JSON que no es válido no se acepta) y se pinta como
  su texto. En la API va tal cual, como objeto; en el CSDL es el tipo complejo abierto `DotFoundry.jsonObject`.
- Un campo JSON no puede ser clave, relación, calculado, FlowFilter, `[Unique]` ni entrar en un `[Index]` (`DF0113`).
- Muestra: `Account.Attributes` del CRM de ejemplo (`attributes` en su API).

## Tablas de sistema

Esquema `dotfoundry` de cada entorno (extensión de sistema `dotfoundry.system`):

| Tabla | Por empresa | Para qué |
| --- | --- | --- |
| `extension_package` | No | Paquetes `.nupkg` subidos o descargados de una galería (`source`), su estado, el informe de validación y la actualización encontrada (`available_version`, `available_from`, `update_checked_at`) |
| `installed_extension` | No | Versión instalada de cada extensión (ciclo de vida) |
| `upgrade_tag` | No | Etiquetas de upgrade ya aplicadas |
| `company` | No | Empresas del entorno |
| `profile` | No | Perfiles (Role Centers) |
| `user_profile` | No | Perfil elegido por cada usuario |
| `role_center_layout` | No | Disposición del Role Center por usuario y perfil (JSON de `WidgetSlot`) |
| `environment_user` | No | Todos los que han entrado en el entorno (id de usuario y primera entrada), personal de plataforma incluido; los lista en la página **Users** y no concede nada |
| `page_personalization` | No | Personalización de cada página por perfil o usuario (`scope`, `owner`, `page`; JSON con columnas, grupos, campos, subpáginas y FactBoxes) |
| `user_page_bookmark` | No | Favoritos y última apertura de cada página por usuario (buscador `Ctrl+K`) |
| `diagram_layout` | Sí | Posición guardada de cada nodo de un diagrama |
| `no_series` | Sí | Series numéricas: código, descripción, «Default Nos.», «Manual Nos.», «Date Order» |
| `no_series_line` | Sí | Tramos de cada serie: fecha de inicio, número inicial y final, incremento, último número y fecha usados, abierta, «Allow Gaps» |
| `no_series_relationship` | Sí | Series relacionadas con otra |
| `report_inbox_entry` | Sí | Bandeja de informes: uno por petición en segundo plano, con el usuario, la petición en JSON, el estado y el archivo (`[Media]`); no se copia con la empresa (`CopyWithCompany = false`); ver [informes](reports.md#segundo-plano-y-bandeja) |
| `user_notification` | No | Mensajes de las bandejas de los usuarios ([Notificaciones](sdk/notifications.md#notificaciones-de-usuario-inotifications)): `entry_no` autoincremental, destinatario (`user_code`), mensaje, detalle, la empresa desde la que se envió, el registro del que trata (`source_table` + `source_record`), la página y los filtros que abre, cuándo y quién lo envió y cuándo se leyó; con índice por usuario; se borran pasados `DotFoundry:Notifications:RetentionDays` (90) |
| `hidden_notification` | No | Avisos de página que cada usuario eligió no volver a ver (`user_code` + `notification_id`), con su texto y cuándo, listados en «My settings» |
| `api_subscription` | No | Suscripciones de la API a cambios (webhooks): cliente, receptor, conjunto y empresa, caducidad, último cambio avisado (`last_entry_no`) y estado de entrega (intentos, desde cuándo falla, último error) ([extensiones](api.md#9-recibir-avisos-de-cambios-webhooks)) |
| `api_change` | No | Registro de cambios pendientes de avisar (`entry_no` autoincremental, tabla, `SystemId` de la fila, empresa, tipo); solo se escribe para las tablas con alguna suscripción activa y se vacía en cuanto lo han avisado todas |
| `api_idempotency_key` | No | Valores de `Idempotency-Key` de la API: cliente, clave, un hash de la petición y, cuando terminó bien, su respuesta (estado, `Location`, `ETag`, cuerpo) para repetirla; se borran pasadas `DotFoundry:Api:IdempotencyHours` (24) ([Páginas API](sdk/api-pages.md#base-de-datos-ocupada-y-peticiones-repetidas)) |
| `change_log_entry` | No | Registro de cambios (siempre activo): una entrada por fila insertada o borrada (con la foto en `snapshot`) y por campo modificado, con quién, cuándo, el origen y la empresa en una columna. La escribe el runtime con `COPY` después del commit, en otra transacción ([Registro de cambios](sdk/change-log.md), [runtime](runtime.md#registro-de-cambios)) |
| `change_log_setup` | No | Configuración del registro de cambios: días de retención (365 por defecto) |
| `email_account` | No | Buzones de correo: conector (SMTP o Microsoft Graph), remitente, por defecto, habilitado, máximo por minuto y credenciales `[Secret]` ([correo](email.md)) |
| `email_outbox` | No | Bandeja de salida: un correo por fila con estado, destinatarios, cuerpo saneado, intentos, próximo intento, último error, la empresa desde la que se encoló y el registro de origen |
| `email_attachment` | No | Adjuntos de cada correo (borrado en cascada con él); el archivo es un campo `[Media]` del almacenamiento |
| `email_setup` | No | Configuración del correo: intentos máximos (6) y días que se guardan los enviados (90) |
| `job_queue_entry` | No | Cola de trabajos: una entrada por job programado o pendiente, con la empresa en una columna, estado, programación (días, ventana, minutos, cron, zona, inicio, caducidad, próxima ejecución), intentos, tiempo máximo, categoría y quién la puso preparada ([cola de trabajos](job-queue.md)) |
| `job_queue_parameter` | No | Parámetros de cada entrada (clave entrada + nombre, texto; borrado en cascada con ella) |
| `job_queue_log_entry` | No | Registro de la cola: una línea por ejecución (`entry_no` autoincremental) con intento, estado, inicio, fin, usuario y error; sin clave foránea a la entrada, solo lo escribe la plataforma |
| `job_queue_category` | No | Categorías de la cola: dos entradas de la misma nunca corren a la vez |
| `stored_file` | Sí | Archivos del almacenamiento: nombre, tipo, tamaño, SHA-256 y de qué son (adjunto: `table_name` + `record_id`; campo `[Media]`: `table_name` + `field_name`). Los bytes van al almacén bajo `env/<base de datos>/files/<id>`: por defecto `storage_object` y `storage_chunk` del mismo esquema; en una carpeta, en S3 o en el almacén de una extensión, fuera de PostgreSQL. `storage` dice qué almacén los tiene, vacío en los archivos anteriores a esa columna ([almacenamiento de ficheros](file-storage.md)) |

Las tablas que cambian a cada momento llevan `[NoChangeLog]` y no pasan por el registro de cambios: `extension_package`,
`installed_extension`, `upgrade_tag`, `role_center_layout`, `environment_user`, `page_personalization`, `user_page_bookmark`, `diagram_layout`,
`report_inbox_entry`, `user_notification`, `hidden_notification`, `api_change`, `api_idempotency_key`, `stored_file`, `email_outbox`, `job_queue_entry`, `job_queue_parameter`, `job_queue_log_entry` y el propio registro; de `no_series_line`, «Last No. Used» y «Last Date
Used».

Las tablas de configuración de las extensiones (`SetupTable`) tienen la columna `primary_key` como clave (siempre `''`,
más la empresa si son por empresa) y una sola fila; ver [Tablas](sdk/tables.md#configuración-y-series-numéricas).

Plano de control, esquema `dotfoundry_control` de la base `dotfoundry`: `customer` y `environment` (con `file_store`, el almacén
elegido para el entorno), más, para el [almacenamiento de ficheros](file-storage.md), `file_storage_settings` (el almacén de
la plataforma y sus ajustes), `environment_file_store` (los almacenes que añaden las extensiones de cada entorno, con sus
ajustes, los secretos cifrados), `file_migration` (cada migración con su estado, cuentas, último error y reserva),
`private_network_rule` (la lista blanca de red privada) y `extension_telemetry` (qué destinos de publicador permite el
personal, con la clave del hash de cada uno; ver [Telemetría](telemetry.md)).

Tablas virtuales de sistema (sin columnas en PostgreSQL): `dotfoundry.platform_customer`, `dotfoundry.platform_environment`,
`dotfoundry.job_definition` (los jobs del modelo) y `dotfoundry.platform_job_queue_entry` (runtime), y `dotfoundry_security.user`, `user_role`, `role`, `role_permission_set`,
`permission_set`, `permission_entry`, `object`, `api_client`, `api_client_role`, `language`, `region` y `user_settings`
(seguridad).

Un campo `[Media]` es una columna `uuid` anulable con el `id` de una fila de `stored_file`, sin clave foránea: el archivo
puede cambiar de fila o quedarse sin ella hasta que lo recoja la limpieza. Borrar una fila borra en el mismo guardado sus
adjuntos (`IRecordAttachments`, que la factoría fija en `PlatformDbContext.Attachments` como `Numbering`).

## Consultas

**Consultas declarativas** (03/12/2026): una `QueryDefinition<TRow>` no tiene tabla en PostgreSQL ni entra en el modelo
de EF Core ni en el sincronizador (`TableMetadata.IsQuery`; `IsStored` es falso, como en una tabla virtual).
`Querying/QueryExpressions` construye sus filas como una sola sentencia sobre sus tablas origen (cada una con su filtro de
empresa) y `PlatformDbContext` registra la función `RowId` (`md5(texto)::uuid`) con la que se calcula su `SystemId`. Ver
[Consultas](queries.md#cómo-funciona).

Las consultas genéricas (filtros, orden, búsqueda, campos calculados, agregados) están en `DotFoundry.Data/Querying` y se
describen en [runtime.md](runtime.md#tableservice-y-consultas). El código de una extensión consulta con LINQ sobre
`IDataContext` (`Query<T>()`, `GetAsync<T>(clave)`, `FindAsync<T>(clave)`), dentro de la transacción de la acción, y sus
consultas ven los cambios pendientes ([Acceso a datos](sdk/data-access.md)).

**Campos calculados en las consultas** (03/12/2026): el interceptor de consultas estático
`Querying/CalculatedFieldsQueries` (uno para todos los contextos, como el de bloqueos) cambia al compilar cada
`x.Campo` de un FlowField o de un computed `Sql` por `FlowFields.Build`, así se ordena y filtra por ellos desde el código; un
computed de memoria lanza con `DF0154`. `FlowFields.Build` arma un computed `Sql` sustituyendo en su expresión cada campo
por su valor en la fila (`TableQuery.ValueOf`), y `LoadAsync` lo proyecta con los FlowFields (`TableMetadata.FlowFields`
incluye los `Sql`). `Querying/ComputedChecks` comprueba al validar un paquete que cada expresión `Sql` se traduce
(ordenando por ella, sin conectarse; `DF0152`). Los computed de memoria los calcula el runtime
(`Extensibility/ComputedFieldsRunner`) y, desde el código, `DataContext.CalcFieldsAsync` por el enganche
`PlatformDbContext.ComputedFields`. El proveedor de consultas de `DataContext` implementa `DotFoundry.Linq.IAsyncQueryExecutor`
del SDK para los operadores asíncronos de las extensiones.

**Bloqueos** (03/12/2026): `Query<T>().ForUpdate(espera)` marca la consulta con un método propio
(`QueryLocking.Markers`, uno por espera: EF Core convierte las constantes en parámetros y la marca tiene que verse al
compilar). `LockingInterceptor.Queries` (un `IQueryExpressionInterceptor` único para todos los contextos, porque EF Core guarda
un proveedor interno por juego de interceptores de consulta) la cambia por `TagWith("dotfoundry:for-update:…")` y rechaza
los agregados (`DF0193`); el `LockingInterceptor` de cada entorno ve la etiqueta en el comando y añade
`FOR UPDATE OF <alias raíz>` (`NOWAIT`, `SKIP LOCKED`). El alias es el de lo que sigue al primer `FROM` de la consulta
principal, tabla o subconsulta, así un `LEFT JOIN` de una extensión de tabla no lo rompe. `LockTable<T>` guarda la tabla en
`PlatformDbContext.LockedTables` y `DataContext.Query<T>` le aplica `ForUpdate()` mientras haya transacción.

**Límite de las operaciones en bloque** (03/12/2026): borrar por filtros, o una acción sobre «todas las que coinciden»,
lee como mucho `TableService.MaxBulkRows` filas (10.000). Si el filtro abarca más, la operación no empieza y devuelve
`DF0384`: hay que acotar el filtro o hacerlo con un job que trabaje por lotes. Así una petición no carga una tabla entera
en memoria ni deja una transacción abierta durante minutos.
