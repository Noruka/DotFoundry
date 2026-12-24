# Entornos y empresas (multiempresa)

[English](../environments.md) · **Español**

Modelo (10/10/2026): cada **organización** (un cliente del plano de control) tiene uno o más
**entornos** (*Production* o *Sandbox*), cada entorno tiene una o más **empresas**, y el usuario elige en qué empresa
trabaja. Las organizaciones y sus entornos se crean, copian y borran en el [centro de administración](admin-center.md)
(`/admin`, 26/11/2026), que abren el personal de la plataforma y los propietarios de cada organización.

## Entornos: una base de datos por entorno

- El **plano de control** vive en la base de datos de la cadena de conexión `dotfoundry` (la de siempre), esquema
  `dotfoundry_control`: las tablas `customer` (organizaciones) y `environment` (entornos, con su tipo, estado,
  base de datos y de qué entorno se copió). Ahí mismo siguen Hangfire y la seguridad (`dotfoundry_security`): **los usuarios,
  roles y permisos son de la plataforma**, no de cada entorno, y un `Administrator` lo es en todos los entornos.
- Cada entorno es **su propia base de datos** en el mismo servidor PostgreSQL, `dotfoundry_env_<cliente>_<entorno>`
  (`PlatformOptions.EnvironmentDatabasePrefix`), con los esquemas de la plataforma (`dotfoundry`) y de sus extensiones. El
  entorno se conecta con **su propio rol de PostgreSQL**, que no puede abrir ninguna otra base; el usuario de la
  plataforma necesita `CREATEDB` y `CREATEROLE`; un superusuario se sustituye al arrancar por el rol propio de la plataforma (ver
  [seguridad](security.md#aislamiento-de-los-entornos)).
- `EnvironmentRegistry` (singleton) carga al arrancar los entornos activos del plano de control y mantiene por cada uno un
  `EnvironmentRuntime`: cadena de conexión, su `MetadataModelProvider` y su `ExtensionCatalog` (cada entorno tiene sus
  propias extensiones instaladas y su propio modelo). El plano de control es también un runtime (`admin`), con el modelo
  de `DotFoundry.ControlPlane`.
- Al arrancar con el plano de control vacío, `EnvironmentProvisioner.EnsureDefaultEnvironmentAsync` crea el cliente
  `default`, el entorno `production` y la empresa `Main` (nombres en `PlatformOptions`), así un despliegue nuevo abre con
  un entorno listo.
- Crear, copiar y borrar son jobs de Hangfire en la cola `environments` (`EnvironmentJobs`): la pantalla registra la fila
  en estado `Creating`/`Copying`/`Deleting` y el job hace el trabajo (`create database`, `create database … template …`
  tras cerrar las conexiones del origen) y la deja en `Active` o `Failed` con el mensaje. Borrar no tira la base: la
  manda a la papelera (ver «Papelera y copias»).
  Copiar producción a un sandbox copia datos, empresas y extensiones instaladas, y también sus archivos: con el
  almacén por defecto están dentro de la base y viajan con ella; en cualquier otro almacén el job copia el prefijo
  `env/<base de datos>/` del almacenamiento (en S3, dentro del servicio) antes de dejar el entorno `Active`, y borrar un
  entorno mueve sus archivos al prefijo de la papelera. Ver [despliegue](deployment.md#archivos-base-de-datos-disco-local-o-s3).
- Nombres de entorno: `^[a-z][a-z0-9-]{1,39}$`, únicos en toda la plataforma; `admin` está reservado.
- Códigos de cliente (el tenant de la dirección): `^[a-z0-9][a-z0-9-]{1,39}$`, así que vale un código corto (`acme`) o un
  GUID (`77f3b87b-3ce3-472c-b539-8f7f349b4feb`).
  `EnvironmentProvisioner.NormalizeCustomerCode` lo deja en minúsculas y un GUID escrito de otra forma (mayúsculas,
  llaves, sin guiones) queda en su forma con guiones; las columnas `customer.code` y `environment.customer_code` tienen
  40 caracteres.
- El nombre de la base de datos lo calcula `DatabaseNameFor` una sola vez al registrar el entorno y se guarda en
  `environment.database_name`: crear, copiar, borrar y el prefijo de archivos usan siempre ese valor guardado. Los
  caracteres que no son letra, cifra o `_` (los guiones de un GUID) pasan a `_`, y si el nombre pasara de los 63
  caracteres que admite PostgreSQL se recorta y se le añade un hash del nombre completo, para que dos entornos no
  coincidan.
- **Conexiones**: cada entorno tiene su grupo de conexiones con como mucho `PlatformOptions.EnvironmentMaxPoolSize` (20,
  `DotFoundry__EnvironmentMaxPoolSize`) si la cadena de conexión no fija `Maximum Pool Size` (03/12/2026, informe de
  solidez: con el valor de Npgsql, 100, dos entornos ocupados agotaban las conexiones de PostgreSQL).
- **Dónde se ejecuta** (08/12/2026): todos los entornos se ejecutan en este proceso salvo que se configuren para ir en su
  propio contenedor (`environment.hosting`, [Contenedor por entorno](hosting.md)). El registro lo guarda entonces como
  entorno *remoto* (`EnvironmentRegistry.Remote`, `Describe`, `All`): los menús y las direcciones lo siguen listando y sus
  peticiones se reenvían. `environment.tier_code` y `always_on` fijan su tamaño y si su contenedor duerme.
- **Entornos que no cargan**: si un entorno activo falla al arrancar (su base no responde, un cambio de esquema rechazado,
  el código de una extensión), se salta y el resto arranca. `EnvironmentRegistry.FailedEnvironments` guarda el motivo: la
  lista *Environments* del centro de administración lo enseña en el estado y `/health` queda en `Degraded`.

### Papelera y copias

`DotFoundry.Runtime/Environments/EnvironmentSnapshots` (03/12/2026, informe de solidez) evita perder un entorno por un clic
o por una actualización que sale mal:

- **Papelera**: borrar un entorno renombra su base (`<prefijo>t<fecha><hash>`) y mueve sus archivos a ese nombre. La fila
  del entorno se borra del plano de control.
- **Copia antes de actualizar**: al instalar una versión nueva de una extensión ya instalada en un entorno de
  **producción**, antes de tocar el esquema se hace `create database <prefijo>b<fecha><hash> template <base>` (se cierran un
  momento las conexiones del entorno). Si la copia falla, la actualización no se hace (`DF0388`). Los sandbox no se copian.
- Las dos llevan en el comentario de la base (`COMMENT ON DATABASE`) el tipo, la base de origen, la fecha y el motivo, y el
  job diario `dotfoundry:environment-snapshots` (cola `environments`) las borra pasados
  `PlatformOptions.SnapshotRetentionDays` días (7, `DotFoundry__SnapshotRetentionDays`).
- **Restaurar** es manual, a cargo del operador: `\l+` en `psql` lista las bases con su comentario; para volver atrás se
  renombra la copia con el nombre de la base del entorno (`ALTER DATABASE … RENAME TO …`, con el entorno detenido o borrado)
  y, si el entorno se borró, se vuelve a dar de alta su fila en `dotfoundry_control.environment` con ese `database_name`.
  Los archivos de un entorno borrado están en el prefijo `env/<nombre de la papelera>/`.

Esto no sustituye a las copias de seguridad del servidor ([despliegue](deployment.md#copias-de-seguridad)).

## La sesión: entorno y empresa actuales

- `EnvironmentAccessor` (scoped, por circuito) es la sesión: el runtime actual y la empresa actual. Implementa
  `ITenantContext` (`TenantId` = nombre del entorno) e `ICompanyContext`. Todo lo scoped que depende del entorno se resuelve
  a través de él: `IMetadataModelProvider`, `ExtensionCatalog`, `IDbContextFactory<PlatformDbContext>`
  (`EnvironmentDbContextFactory`), `SchemaSynchronizer`.
- **El entorno va en la dirección** (punto 2, 15/10/2026): toda
  página de un entorno vive bajo `/{cliente}/{entorno}/` (`/default/production/customers/C0001`), así que un enlace dice a
  qué datos lleva y dos pestañas pueden tener entornos distintos. `EnvironmentAddress` (DotFoundry.UI) reconoce el prefijo
  antes del enrutado y lo deja en la petición; `App.razor` pone `<base href="/default/production/">`, así el enrutador de
  Blazor ve las rutas de siempre (`customers/C0001`) y las direcciones de `PageRoutes` son relativas a la base. El
  circuito (`_blazor`), los scripts (`_framework`, `_content`) y los archivos (`files/{id}`) se sirven también bajo el
  prefijo. Solo las páginas de cuenta (`/account/…`, marcadas con `[PlatformPage]`) no llevan prefijo; las de
  administración son páginas del entorno (`/default/production/users`) y sus direcciones antiguas (`/admin`,
  `/system/users`…) redirigen a ellas.
- Una dirección de entorno sin prefijo (`/`, un enlace guardado `/customers?Blocked=Yes`, el antiguo `/page/…`) redirige
  a la misma bajo el entorno recordado: el de la cookie `dotfoundry-environment` si es de un cliente, si no el por defecto
  (`UseDotFoundryLegacyAddresses`, después de la seguridad para no tapar las direcciones de OpenIddict). Abrir una página con
  prefijo actualiza esa cookie; si cambia de entorno, se olvida la empresa.
- **La empresa no va en la ruta** (desviación del plan: es un parámetro): sigue en la cookie
  `dotfoundry-company`, y `?company=Main` en cualquier dirección de un entorno la fija y redirige a la misma sin el parámetro,
  para poder compartir un enlace a una empresa concreta.
- `App.razor` pasa a `Routes.razor` el entorno de la dirección (o el de la cookie fuera de un entorno) y la empresa de la
  cookie; `Routes` fija la sesión antes de pintar nada (sin cookie: el entorno por defecto y su primera empresa). Cambiar
  de entorno desde el menú de usuario navega a su dirección; cambiar de empresa va por
  `GET /session/select?environment=&company=&returnUrl=` (`SessionEndpoints`), que reescribe las cookies y recarga.
- En la cabecera, el **selector de empresa** (`MainLayout`, `data-session-switcher`) solo tiene las empresas del entorno
  y «Manage companies» (página **Companies**). Los entornos van en el **menú de usuario** (el avatar;
  26/11/2026): enseña roles, entorno y empresa, y debajo, en la sección *Environments* (`data-environment-switcher`),
  los entornos a los que pertenece quien actúa (`IEnvironmentMembership`) con su tipo, el actual marcado, y, para quien
  entra en el centro de administración, «Manage environments».
- El selector de empresa sigue los cambios sin recargar: `CompanyService` (crear, borrar, cambiar el nombre visible) y
  `CompanyCopier` (una copia que termina) lanzan `EnvironmentRuntime.CompaniesChanged` después de confirmar, y cada
  `MainLayout` abierto de ese entorno (cada pestaña o circuito que sirve el host) recarga su lista. Si se ha borrado la
  empresa de la sesión, esa pestaña pasa a la primera empresa del entorno y se queda en la misma página (la ficha de un
  registro va a su lista, porque la fila era de la empresa borrada). El aviso es en
  memoria: no llega a otra instancia del host.
- Los jobs de Hangfire reciben el entorno por parámetro (`ExtensionValidationJob.ValidateAsync(environment, …)`) y abren su
  propio ámbito con `EnvironmentRuntime.CreateScope`.

## Empresas: `DataPerCompany`

- `dotfoundry.company` (`Company`, `DataPerCompany = false`) es la lista de empresas del entorno; `CompanyService` las crea,
  lista, borra (con todas sus filas, nunca la última) y resuelve la pedida por la cookie.
- Toda tabla es **por empresa** salvo que declare `[Table("x", DataPerCompany = false)]`. Una tabla por
  empresa lleva la columna de sistema `company_name` (`TableEntity.CompanyName`, 30 caracteres) **delante de la clave
  primaria**, así la misma clave de negocio puede existir en dos empresas. Las tablas con clave `SystemId` solo llevan
  la columna.
- `PlatformDbContext` pone un filtro global de EF Core (`CurrentCompany == null || e.CompanyName == CurrentCompany`): toda
  consulta ve solo la empresa actual, también las subconsultas de los campos calculados, los widgets y los lookups.
  `CurrentCompany = null` (un job, `CompanyService.DeleteAsync`) ve todas las empresas. `EntityHooksInterceptor` asigna
  la empresa actual a las filas nuevas sin empresa.
- Relaciones: entre dos tablas por empresa la clave foránea es `(company_name, campo) → (company_name, clave)`; hacia
  `SystemId` basta el campo. Una tabla compartida (`DataPerCompany = false`) solo puede relacionarse con la clave de
  negocio de una tabla por empresa por `SystemId`; si no, `DF0030`. Una tabla virtual no tiene clave foránea y queda fuera de la regla: su lookup busca en la empresa de la sesión. `TableMetadata.BusinessKey` es la clave sin la empresa.
- Tablas de sistema compartidas en el entorno: `extension_package`, `company`, `profile`, `user_profile`,
  `role_center_layout`, `environment_user` (perfiles, disposiciones y quién ha entrado son por usuario y entorno, no por
  empresa).

## Empresas, entornos y organizaciones como páginas

Desde el 15/10/2026 son páginas normales (`src/DotFoundry.Runtime/Platform`), en Ctrl+K bajo «Administration», con su lista,
su ficha y sus acciones. Las organizaciones, los entornos y las operaciones viven en el [centro de administración](admin-center.md)
(`/admin`, 26/11/2026); las empresas y la cola de trabajos, en cada entorno:

- **Companies** (`CompanyList`/`CompanyCard` sobre `dotfoundry.company`): «New» pide la empresa en un diálogo y
  *Create* la crea (`NewDialog`; el origen `CompanySource` llama a `CompanyService.CreateAsync`, que ejecuta las
  instalaciones por empresa), «Delete» la
  borra con todas sus filas y «Open» trabaja en ella (`?company=`).
- **Organizations** (`/admin/organizations`, `PlatformCustomerList`/`PlatformCustomerCard`, tabla virtual
  `platform_customer`; antes «Platform customers»): código, nombre y correo; la ficha enseña sus entornos y sus miembros.
  Una organización es un cliente del plano de control (`dotfoundry_control.customer`); el código `admin` está reservado.
- **Environments** (`/admin/environments`, `PlatformEnvironmentList`/`PlatformEnvironmentCard`, tabla virtual `platform_environment`): «New»
  pide organización, tipo y primera empresa en un diálogo y *Create* crea el entorno (`NewDialog`; un trabajo de
  la cola `environments`); «Copy» abre el mismo diálogo con el origen, la organización y el tipo *Sandbox* puestos; «Delete» lo borra;
  «Open» va a su dirección `/{cliente}/{entorno}/`. El campo *Time zone* (`dotfoundry_control.environment.time_zone`,
  13/11/2026) es la zona del entorno para lo que corre sin navegador (jobs, API, correos); es lo único que se puede
  cambiar en un entorno ya creado (`ControlPlaneService.SetTimeZoneAsync`). La lista y la ficha se releen solas mientras un entorno se crea, se
  copia o se borra (`RefreshWhile`). Vistas *Production* y *Sandbox*.
- **Operations** (`/admin/operations`, antes «Platform background jobs»; `PlatformBackgroundJobList`/`PlatformBackgroundJobCard`, tabla virtual
  `platform_job_queue_entry`): los trabajos de la plataforma más recientes de cada estado, de solo lectura, con la cola,
  el entorno al que afectan (el destino de una copia), vistas *Failed* y *Running* y «Open dashboard» (`/jobs`). Son
  todos los que no son jobs de extensión: crear, copiar y borrar entornos (cola `environments`), validar paquetes de
  extensión (`validation`) y la limpieza diaria de archivos. Se abre desde *Environments* y *Extensions*; un propietario ve
  solo los de los entornos de sus organizaciones.
- **Job Queue Entries** (`job-queue-entries`, antes «Background jobs» en `background-jobs`, que lleva allí; 03/12/2026):
  la [cola de trabajos](job-queue.md) del entorno, una tabla de verdad con las entradas de los jobs de extensión
  (`[Job]`), su empresa, programación, intentos y registro. Los trabajos de la plataforma no salen aquí
  (17/10/2026: «eso se tiene que ver desde el panel admin»), ni tampoco el panel de Hangfire, que enseña todas las colas.

`HangfireJobs.Classify` decide de quién es cada trabajo: los de `ExtensionJobRunner` son del entorno que reciben como
primer argumento; `EnvironmentJobs`, `ExtensionValidationJob` y el resto, de la plataforma. Un trabajo cuya clase ya no
se puede cargar se trata como de la plataforma.

El acceso a organizaciones, entornos y operaciones lo decide `IAdminCenterAccess` (26/11/2026): sin seguridad registrada,
todo (`AllowAllAdminCenterAccess`); con `DotFoundry.Security`, el superadministrador y los técnicos ven todo y un
propietario solo sus organizaciones (`PlatformAdminCenterAccess`). Quien no entra en el centro no ve sus páginas ni
«Manage environments» en el menú de usuario. Los niveles, los miembros y los roles por organización y por entorno están en
[Centro de administración](admin-center.md).

## Copiar empresa

**Copy** en la lista o la ficha de *Companies* (20/11/2026) pide el nombre y la descripción
de la empresa nueva. `CompanyCopier.StartAsync` la registra con estado *Copying* y encola `CompanyJobs.CopyAsync` en la
cola `environments`; mientras dura, la empresa no sale en el selector ni se puede abrir, y la lista se relee sola
(`RefreshWhile`). Al terminar queda *Active* con «Copied from X: N rows and M files» o *Failed* con el error (se puede
borrar y volver a intentar). `Company.Status` y `StatusMessage` son columnas de `dotfoundry.company`; `CompanyService.ListAsync`
solo devuelve las activas y borrar solo impide quitar la última activa.

La copia (`CompanyCopier.CopyAsync`) va en **una sola transacción**: una sentencia `insert … select` por tabla por empresa
y no virtual, en orden de dependencias (`TablesToCopy`: las referenciadas primero, luego sus extensiones de tabla), sin
las de `CopyWithCompany = false` (la bandeja de informes, por ejemplo). Cada fila recibe un `SystemId` nuevo: una tabla
temporal guarda viejo → nuevo y toda columna `uuid` que apuntaba a una fila copiada (relación a `SystemId`, extensión de
tabla, adjunto, campo `[Media]`) apunta a la copia. Los archivos (`stored_file`) se copian en el almacenamiento con su id
nuevo. La empresa nueva hereda el estado de instalación de las extensiones (`installed_extension`, `upgrade_tag`), así no
se vuelven a ejecutar las instalaciones por empresa, y al final se publica `CompanyCopied` (ver
[Excel y copiar empresa](sdk/excel-copy-company.md#copiar-empresa)).

## Sesiones activas

*Active sessions* (Ctrl+K, Administración) lista lo que está abierto ahora mismo en el entorno, lo haya abierto quien lo
haya abierto:

| Tipo | Qué es | Cómo reconocerla |
| --- | --- | --- |
| Navegador | Una pestaña del navegador; dura hasta que se cierra | El usuario y, en *Description*, la página en la que está (sin sus filtros) |
| API | Una petición que se está respondiendo, de la API o del servidor MCP | El usuario o cliente de API, el id del cliente y el método y la ruta |
| Trabajo | Un trabajo que corre en segundo plano | El usuario con el que corre y el trabajo; *Job queue entry* abre la entrada de la que sale |

*This Session* marca la pestaña que estás usando. Las vistas *Browser tabs*, *API calls* y *Job runs* filtran la lista, que
se actualiza sola mientras hay llamadas, ejecuciones o sesiones cerrándose. Las peticiones y ejecuciones que ya acabaron
no están: el registro de la cola de trabajos guarda las ejecuciones. Los trabajos que aún esperan para empezar se
gestionan en la [cola de trabajos](job-queue.md).

Dos acciones cierran sesiones. Piden Delete sobre *Active Session* (conjunto de permisos del sistema `SESSIONS`):

- **Close session** cierra las seleccionadas.
- **Close all sessions of this user** cierra todo lo que ese usuario o cliente de API tiene abierto en este entorno, salvo
  la sesión que estás usando. No toca otros entornos.

Qué le pasa a una sesión cerrada:

- Lo que está ejecutando se cancela, también una consulta en curso o que espera un bloqueo, y su transacción se revierte.
  Ya no puede guardar nada más (`DF0660`). Lo que ya había confirmado se queda.
- Una **pestaña del navegador** pasa a un aviso que lo dice, con un botón para empezar de nuevo.
- Una **llamada de API** recibe un 403 con el código `SessionClosed` ([Errores](api.md#10-errores)).
- Una **ejecución de trabajo** cuenta como fallida y su entrada se queda en *Error*, sin reintentos, hasta que alguien la
  vuelva a poner preparada.
- A su usuario no se le cierra el inicio de sesión ni se le bloquea. Para que no vuelva a entrar, bloquea al usuario o
  borra el cliente de API.
- La sesión que estás usando no se puede cerrar (`DF0661`). El log del servidor anota quién cerró qué.

El código que calcula durante mucho tiempo sin usar la base de datos ni su token de cancelación no se puede interrumpir:
la sesión se queda en *Closing* hasta que ese código acaba, y lo que intente guardar se rechaza.

`SessionRegistry` guarda las sesiones en la memoria del proceso que sirve el entorno
([Límites de una sola instancia](security.md#límites-de-una-sola-instancia)) y `SessionControl` las cierra: cancela
`ExecutionOrigin.Closed`, el token enlazado a la petición, la acción de página y la ejecución del trabajo, y
`ClosedSessionInterceptor` cancela el comando en curso y rechaza los siguientes.

## Organizaciones bloqueadas

El cliente lleva el id de su organización en el proveedor de identidad (`customer.external_organization_id`, que usa el
modo `Oidc` con el claim de organizaciones, ver [seguridad](security.md)) y si está bloqueado (`customer.blocked`): en
los entornos de una organización bloqueada solo puede trabajar el personal de la plataforma. Los dos los cambia solo el
personal de la plataforma en el [centro de administración](admin-center.md).

## Pruebas

- xunit: `CompanyScopingTests` (columna, filtro, asignación de empresa) y `EnvironmentsTests` (arranque con el entorno por
  defecto, crear, copiar y borrar entornos con sus archivos, empresas con sus filas, el aviso de cambios de empresas). `PostgresFixture` borra al final todas las bases de
  datos con su prefijo; `PlatformServices` monta el contenedor de servicios como el host.
- xunit: `ActiveSessionTests` (cerrar ejecuciones de trabajos, llamadas de API y las sesiones de un usuario, y quién puede).
- xunit: `BackgroundJobsTests` (de quién es cada trabajo) y `JobQueueTests` (la cola de trabajos del entorno).
- Playwright: `tests/e2e/company-picker.mjs` (el selector de dos pestañas sigue una empresa creada, renombrada y borrada, y una pestaña cuya empresa se borra se
  queda en su página),
  `tests/e2e/active-sessions.mjs` (cerrar pestañas del navegador),
  `tests/e2e/environments.mjs` y, después, `tests/e2e/jobs.mjs` (ver su README). Los demás recorridos trabajan en la empresa `Main` del entorno
  `production`: los datos de partida van en la base `dotfoundry_env_default_production` con `company_name = 'Main'`.
