# Seguridad: usuarios, clientes M2M y permisos

[English](../security.md) · **Español**

La plataforma tiene autenticación propia y permisos por conjuntos de permisos (*permission sets*). Todo vive en el proyecto `src/DotFoundry.Security` y en el esquema `dotfoundry_security` de la misma base de datos de PostgreSQL.

## Qué hay

| Pieza | Qué hace |
| --- | --- |
| Usuarios locales (ASP.NET Core Identity) | Correo, contraseña de al menos 12 caracteres y **código de usuario** (`ADMIN`, `EVA`, ver más abajo). Diez intentos fallidos bloquean la cuenta cinco minutos y veinte desde la misma dirección IP en 15 minutos la frenan (`DF0390`). La contraseña que pone un administrador se cambia al entrar por primera vez y cada persona puede activar la verificación en dos pasos (ver «Inicio de sesión local»). |
| Identidad externa (opcional) | `DotFoundry:Identity:Mode`: `Local` (por defecto, contraseñas propias) u `Oidc` (cualquier proveedor OpenID Connect: Entra ID, Google, Keycloak…). Con `Oidc` no hay contraseñas locales y cada persona tiene un usuario sombra con sus roles locales. Ver «Identidad externa». |
| OpenIddict | Servidor OpenID Connect (15/10/2026). La web es su propio cliente público `dotfoundry-web` y entra con **código de autorización y PKCE (S256)**; los clientes de la API son **máquina a máquina** (`client_credentials` con secreto). Los tokens son **JWT firmados (RS256)**, sin cifrar; descubrimiento en `/.well-known/openid-configuration` y claves públicas en `/.well-known/jwks`. |
| Conjuntos de permisos | Por tabla: leer, insertar, modificar, borrar. Por página: ejecutar. La fila `*` es el comodín. `SUPER` lo puede todo y es del sistema; `LOGIN` (del sistema) lo tiene toda persona con sesión sin asignarlo: abrir «My settings», leer y cambiar su propia configuración, leer los perfiles para elegir uno y volver a ver los avisos de página que ocultó. Los conjuntos que una extensión declara en código (`[PermissionSet]`, ver [Conjuntos de permisos en código](sdk/permissions.md)) también son del sistema: se crean y actualizan al instalar la extensión. La plataforma declara así `PAGE INSPECTION` (13/11/2026): leer las tablas de metadatos y abrir sus páginas (*Table Information*, *Fields*, *Page Information*, *Enum Information*, *Extension Information*…) y la inspección de página (`Ctrl+Alt+F1`), para un consultor o el soporte sin darle `SUPER`. |
| Roles | Agrupan conjuntos de permisos y se asignan a usuarios y a clientes. `Administrator` es del sistema y lleva `SUPER`. |
| Pantallas (solo `Administrator`) | Páginas normales de la extensión de sistema `dotfoundry.security` (15/10/2026), en Ctrl+K bajo «Administration»: **Users**, **Roles**, **Permission sets** (con **Objects**, las tablas y páginas instaladas) y **API clients**. Ver «Páginas de seguridad». |
| Panel de trabajos `/jobs` | Exige el rol `Administrator` (sin sesión manda a iniciar sesión); fuera de desarrollo sigue siendo de solo lectura. |

## Páginas de seguridad

Desde el 15/10/2026 las pantallas de seguridad son páginas declaradas como las de una extensión
(`src/DotFoundry.Security/Platform`): el ensamblado lleva `[assembly: Extension("dotfoundry.security")]`, `AddDotFoundrySecurity` lo
añade a `PlatformOptions.SystemExtensions` y la plataforma lo carga en todos los entornos. Sus tablas son virtuales
([Tablas virtuales y de metadatos](sdk/virtual-tables.md#tablas-virtuales-y-orígenes)) sobre Identity y OpenIddict, con orígenes en
los archivos `…Sources.cs` de al lado que dan acceso al personal de la plataforma y a los propietarios de la organización del entorno
(`SecurityHere`; salvo «My settings», de cada usuario). Las de miembros, usuarios de la plataforma y clientes de la API
están en el [centro de administración](admin-center.md) (26/11/2026):

| Página | Tabla virtual | Qué se hace |
| --- | --- | --- |
| **Users** / ficha del usuario | `dotfoundry_security.user` (sin clave: su `SystemId` es el id del usuario) | Los miembros de la organización del entorno más cualquier otra persona que haya entrado en él (personal de plataforma), con una columna *Member*. Añadir uno lo hace miembro (y lo crea al escribir el correo si no existe, salvo cuando las organizaciones vienen del proveedor de identidad); nombre, código, contraseña (solo se escribe), bloqueo, perfil, idioma y región; subpágina de roles con «Applies to» (*Environment* u *Organization*). Quitarlo lo saca de la organización, no de la plataforma (quien no es miembro solo sale de la lista hasta que vuelva a entrar). |
| **Roles** / ficha del rol | `role`, `role_permission_set` | Nombre, descripción y organización (vacía: compartido); subpágina de conjuntos de permisos. `Administrator`, `Technician`, `Superuser` y `Anonymous` son del sistema: no se renombran ni se borran. |
| **Permission sets** / ficha | `permission_set`, `permission_entry` | Código y nombre; líneas por tabla, página o informe con el objeto elegido de **Objects** (`object`, lo instalado en el entorno) o `*`. El desplegable solo ofrece objetos del tipo de la línea y la línea muestra el título del objeto, no su nombre técnico (`esquema.tabla` o nombre completo del tipo), que sigue siendo lo que se guarda. Los del sistema son de solo lectura. |
| **API clients** / ficha (centro) | `api_client`, `api_client_role`, `api_client_credential` | El cliente se crea al escribir su nombre y enseña su primer secreto esa vez; «New credential»; organización y entornos permitidos; subpáginas de roles y de credenciales (renombrar, «Revoke»); vista *Expiring soon*. |
| **Members** / ficha (centro) | `organization_member` | Organización, correo, nombre, papel (*Member*/*Owner*), origen (*Local*/*External*) y la primera contraseña de un usuario nuevo (sin ella con identidad externa). |
| **Platform users** / ficha (centro, solo personal) | `platform_user`, `platform_user_role` | Todas las personas, sus organizaciones y sus roles de plataforma (`Administrator`, `Technician`). |
| **My settings** | `user_settings` (`SetupTable`) | Perfil (en un entorno), idioma, región y zona horaria de quien la abre; «Apply» recarga la página con el idioma y la región. |
| **My passkeys** | `my_passkey` | Las llaves de acceso de quien la abre: nombre (se cambia con «Edit list»), cuándo se añadió y si está sincronizada; borrar quita una; «Add a passkey» (ver «Llaves de acceso (passkeys)»). |

## Primer administrador

Al arrancar, `SecurityBootstrap` aplica las migraciones del esquema de seguridad, garantiza `SUPER` y `Administrator` y crea el primer administrador si lo dan estas variables y aún no existe un usuario con ese correo:

```
DOTFOUNDRY_ADMIN_EMAIL=admin@ejemplo.com
DOTFOUNDRY_ADMIN_PASSWORD=una-contraseña-larga
DOTFOUNDRY_ADMIN_NAME=Nombre para mostrar   # opcional
```

En desarrollo las pone `appsettings.Development.json` (`admin@dotfoundry.local` / `Admin12345678`). Sin ellas y sin usuarios el host arranca igual y deja un aviso en el registro: nadie podrá entrar hasta definirlas.

Con inicio de sesión externo (modo `Oidc`, 26/11/2026) basta el correo: el administrador se crea sin contraseña
y se enlaza la primera vez que esa persona entra por el proveedor con ese correo verificado. Si después se vuelve al modo
`Local` y el administrador no tiene contraseña, el arranque le pone la de `DOTFOUNDRY_ADMIN_PASSWORD` (es la salida si
el proveedor deja de funcionar).

## Dónde se aplican los permisos

- `TableService` comprueba antes de cada operación (`ListAsync`, `FindAsync`, `CountAsync` → leer; `SaveAsync` → insertar o modificar; `DeleteAsync` → borrar) y lanza `PermissionDeniedException`, que la UI muestra como error de negocio. Sin seguridad registrada (pruebas, herramientas) se permite todo (`AllowAllPermissions`); la API, los webhooks, el feed de símbolos, el servidor MCP y la gestión de paquetes, en cambio, deniegan todo cuando no encuentran permisos (`DenyAllPermissions`), y un servidor con seguridad no arranca si un registro posterior sustituye el usuario actual, los permisos, el autorizador de acciones de página o el acceso al Centro de administración (`DF0630`, `SecurityRegistrationCheck`).
- `PageHost` no pinta una página que el usuario no puede abrir (`TableService.CanOpen`: ejecutarla y, si su tabla tiene origen, que el origen le dé acceso); Ctrl+K y el inicio solo listan las que sí. `ListView` oculta «New» sin permiso de insertar y deshabilita «Delete» sin permiso de borrar; `CardView` hace lo mismo con «Save» y «Delete».
- Una persona con sesión actúa con sus roles más el conjunto `LOGIN` (`PermissionCache.ForSignedIn`); `SecurityBootstrap` lo crea y lo reescribe al arrancar.
- Un cliente M2M actúa solo con los roles que tiene asignados (sin `LOGIN`): su token lleva los claims de rol y `/api/me` dice qué tablas puede leer.
- Un visitante sin sesión (solo llega a las páginas públicas, `[Page(Access = PageAccess.Public)]`) actúa con el rol del sistema **Anonymous**, que `SecurityBootstrap` crea sin conjuntos: hasta que el administrador le asigna alguno en la ficha del rol (página **Roles**), ninguna página pública se abre. Cada extensión declara el conjunto que necesita su página pública (las muestras: `NW-HELPDESK-PUBLIC` inserta tickets, `NW-BOOKINGS-PUBLIC` lee servicios). Insertar no da lectura: el visitante envía un ticket pero no ve ninguno, y una relación cuya tabla no puede leer la escribe como texto (la clave foránea la comprueba al guardar). El resto de la app sigue pidiendo sesión.

Los permisos efectivos de una combinación de roles se calculan una vez y se guardan en memoria (`PermissionCache`); cualquier cambio en un conjunto o en un rol los invalida. Un cambio en los roles de un usuario renueva su sello de seguridad: su cookie se reevalúa en la siguiente validación (cada cinco minutos como mucho) y la sesión sigue con los nuevos roles. Un circuito de Blazor ya abierto se contrasta con la base de datos cada minuto (`RevalidatingIdentityStateProvider`, 03/12/2026, auditoría S-03): un usuario borrado, bloqueado o con el sello cambiado pierde la sesión sin esperar a recargar, y los permisos del circuito se recalculan cuando cambia un conjunto o un rol (`PermissionCache.Version`). Sin identidad, `ICurrentUser` es anónimo: solo los ámbitos de la plataforma (`EnvironmentRuntime.CreateScope`, `ScopeIdentity.IsSystem`) actúan como el sistema.

## Permisos en el código

Desde el 03/12/2026 (punto 1.1 del repaso) el código de una extensión no se salta los permisos: una acción, un suscriptor,
un job o un gancho de tabla lee y escribe con los permisos de **quien actúa** más los **indirectos** que declara. Antes,
`TableService` comprobaba y `IDataContext` no, así que un botón de «solo leer» podía escribir en cualquier tabla.

- **Marcos.** Al llamar al código de una extensión la plataforma abre un marco (`DotFoundry.Data/CodeFrame`):
  `PageActionRunner` por acción, `EventDispatcher` por suscriptor, `ExtensionJobRunner` por job y `EntityHooksInterceptor`
  por gancho de tabla (`OnInsert`, `OnModify`, `OnDelete`; sus indirectos son los de la tabla). Un marco anidado sustituye
  al de fuera (cuenta el código que hace la operación) y hereda de él quién actúa. Los pasos de instalación y actualización
  abren un marco del sistema: lo que disparen lo puede todo.
- **Lecturas.** `IDataContext.Query<T>()` (y `FindAsync`, `GetAsync`, `SetupAsync`, que se apoyan en ella) exige leer la tabla
  al momento, con `PermissionDeniedException`. Una [consulta declarativa](queries.md#permisos) exige leer cada una de sus
  tablas origen (directo o indirecto sobre cada tabla); fuera del código, `PrincipalPermissions.Can` hace lo mismo y nunca
  da a una consulta más que lectura.
- **Escrituras.** Lo pendiente del `ChangeTracker` (añadido → insertar, cambiado → modificar, borrado → borrar) se comprueba
  al cerrar el marco, al abrir uno anidado (con el de fuera) y en `IDataContext.SaveChangesAsync`. Un cambio aprobado no se
  vuelve a juzgar en la misma unidad de trabajo. Lo pendiente antes del primer marco lo hizo la plataforma, que ya comprobó
  (`TableService` comprueba antes de guardar y abre un marco para los ganchos y suscriptores del guardado).
- **Excepciones.** `SUPER` y los procesos del sistema no se comprueban. Las tablas de la plataforma (extensiones
  `dotfoundry.*`: series, archivos, registro de cambios…) las protege el servicio que las usa. Una tabla compañera usa los
  permisos de su tabla base. Sin seguridad registrada (pruebas) no hay marcos.

**Permisos indirectos.** Como al registrar un documento, el código a veces tiene que escribir donde el usuario no puede
escribir a mano (un movimiento contable, una actividad del CRM). Hacen falta las dos cosas: el código lo declara con
`[IndirectPermission<T>(permisos)]` (en el método o en su clase, en la tabla para sus ganchos) y un conjunto del
usuario da ese permiso como **indirecto** (columna *Indirect* de la línea del conjunto; en código,
`PermissionSetBuilder.Indirect<T>(…)`; columna `indirect_permissions` de `permission_set_entry`). La declaración sola no da
nada, así que el administrador sigue mandando; el permiso indirecto solo tampoco vale fuera de ese código (ni desde la
página ni desde la API). Lo directo cuenta también como indirecto. `IPermissions.Indirect(tipo)` dice lo indirecto de quien
actúa y `IPermissions.Effective(tipo)` lo que puede el código que corre ahora. Un `[IndirectPermission]` sobre algo que no es
una tabla instalada, o sin permisos, es `DF0124`. Muestra: `TicketEvents` del helpdesk lee cuentas y políticas de SLA para el
visitante del formulario público, que solo puede insertar tickets (`NW-HELPDESK-PUBLIC` lleva esas lecturas como indirectas).

## Llamadas salientes de las extensiones

Una extensión no crea su propio `HttpClient` (la validación lo rechaza, `DF0121`): pide `IOutboundHttp` (03/12/2026, punto
3.4 del repaso) o `IHttpClientFactory`, y puede llamar a cualquier host público sin declararlo (16/12/2026: se quitó la
lista de hosts declarados, `[assembly: OutboundHost]` y su `DF0127`). El cliente que devuelve `CreateClient()`
(`DotFoundry.Runtime/Http/OutboundHttpService`) solo sale por HTTPS, sin usuario ni contraseña en la dirección y sin
cookies, y rechaza las direcciones privadas, de *loopback*, link-local y de metadatos de la nube, también si el nombre
resuelve a una (la misma defensa que los webhooks). La comprobación se hace en cada conexión, así que cubre también las
redirecciones que sigue (como mucho cinco, nunca de HTTPS a HTTP); por eso `new HttpClient()` sigue prohibido: su propio
manejador se saltaría la comprobación y llegaría a la red interna del servidor, a la base de datos o a otro entorno.
También ignora `HTTPS_PROXY`/`HTTP_PROXY`: a través de un proxy la conexión iría a la dirección del proxy y la comprobación no vería el destino real (igual para los webhooks y los feeds de paquetes).
Limita tiempo y tamaño de respuesta y deja cada llamada en el registro (host, ruta, estado, duración). Lo rechazado es `OutboundRequestDeniedException` (`DF0126`). Ajustes en
`DotFoundry:Outbound` ([despliegue](deployment.md)). Los secretos que use (una clave de API) van en un campo `[Secret]` de su
tabla de configuración, cifrado con Data Protection.

**Lista blanca de red privada** (16/12/2026). Para llegar a un servicio de la red interna (un MinIO o un NAS para un
[almacén de ficheros](file-storage.md), una API interna), el personal de la plataforma lo añade en la página *Red privada*
del centro de administración (`/admin/private-network`, tabla `private_network_rule` del plano de control): una dirección
IP, un rango CIDR o un nombre de host (`*.example.internal` para sus subdominios), para todos los entornos o para uno. Una
conexión a una dirección privada solo sigue si el nombre de host está en la lista o si todas las direcciones privadas a
las que resuelve están dentro de una dirección o un rango de la lista; las direcciones de loopback y de enlace local (el
servicio de metadatos de la nube) no se permiten nunca, y una entrada que las incluya se rechaza (`DF0516`). Un entorno
con entradas tiene su propio pool de conexiones, así que una conexión abierta para él nunca la reutiliza otro entorno.
Cada proceso vuelve a leer la lista en menos de 30 segundos (`PrivateNetworkRules`).

## Páginas públicas: límites

Una página pública no tiene usuario al que pedir cuentas, así que se limita por dirección IP (`PublicPageOptions`, sección `DotFoundry:PublicPages`): 60 aperturas por minuto (política de ASP.NET Core `dotfoundry-public`, responde 429) y 5 envíos de formulario cada 10 minutos (cada intento cuenta, también uno rechazado). Dentro del circuito no hay `HttpContext`: `App.razor` pasa la IP de la petición que lo abrió (`VisitorAddress`). El formulario va por el circuito interactivo de Blazor, que ya está ligado a la página que lo abrió, en lugar de un POST con token antiforgery.

## Cómo pregunta una extensión por los permisos

`IPermissions` (en `DotFoundry.Sdk`, espacio `DotFoundry.Security`) se resuelve por inyección en cualquier ámbito y es el punto de extensión para el código de negocio y para las acciones de página:

```csharp
public sealed class ArchiveCustomers(IPermissions permissions)
{
    public void Run()
    {
        permissions.Require<Customer>(TablePermission.Modify | TablePermission.Delete);   // lanza PermissionDeniedException
        if (permissions.CanRun(typeof(CustomerCard))) { /* abrir la ficha */ }
    }
}
```

`ICurrentUser` (en `DotFoundry.Extensions`) dice quién actúa: `UserId` (usuario o cliente), `DisplayName`, `Principal` (claims) y `Roles`. Un job de Hangfire actúa como usuario del sistema, con todos los permisos (salvo un informe en segundo plano, que actúa como quien lo pidió).

### Acciones de página

Una acción declara el permiso que necesita en su atributo (`[PageAction(Permission = "…")]`). `ActionPermissions.IsAllowed(permissions, page, permission)` traduce ese texto a los permisos RBAC; varios se separan por coma y hacen falta todos:

- `Read`, `Insert`, `Modify`, `Delete`: ese permiso sobre la tabla de la página.
- `acme_customers.customer:Modify` (o `Read|Delete`): permisos sobre otra tabla, por su nombre físico.
- `page:Acme.Customers.CustomerCard`: ejecutar otra página.

Sin permiso declarado (03/12/2026, auditoría S-02), una acción del área *Process* pide `Modify` sobre la tabla de la página y las demás (*Navigation*, *Reports*, *Related*) `Read` (`PageActionMetadata.EffectivePermission`); una acción de *Process* que solo lee declara `Permission = "Read"`. `PermissionActionAuthorizer` (en `DotFoundry.Security/Services`) es el `IPageActionAuthorizer` del runtime cuando la seguridad está registrada: `AddDotFoundrySecurity` lo pone en lugar de `AllowAllActions`, así que la UI no pinta y el runtime no ejecuta una acción que `ActionPermissions.IsAllowed` rechaza. La muestra lo usa en `CustomerList.Block` (`Permission = "Modify"`): un usuario de solo lectura no ve el botón.

### Informes

Ejecutar un informe es una entrada propia de un conjunto de permisos (tipo *Report*, nombre completo de la clase o `*`);
en código, `Report<T>()` o `AllReports()` del `PermissionSetBuilder`. `IPermissions.CanRunReport` lo consulta
(Ctrl+K, área de informes, petición y `IReportRunner`) y los datos se leen con los permisos de quien lo ejecuta. Un informe
en segundo plano corre en un job de Hangfire **como el usuario que lo pidió**, no como el sistema: `UserImpersonation`
crea su principal con Identity y lo deja en `ScopeIdentity`; un usuario borrado o bloqueado deja la petición como fallida.
`LOGIN` da a todos la bandeja (*Report Inbox*). Ver [informes](reports.md#permisos).

### Registro de cambios

El registro de cambios es una tabla normal para los permisos: leer `dotfoundry.change_log_entry` da la lista *Change Log
Entries* y el FactBox de las páginas que lo muestran. Los conjuntos del sistema son `CHANGELOG-VIEW` (leerlo) y
`CHANGELOG-ADMIN` (además, *Change Log Setup*: retención y «Delete old entries»). Nadie puede insertar, cambiar ni borrar
una entrada desde la aplicación (los ganchos de la tabla lo impiden, también a SUPER); lo antiguo solo lo quita la
retención. Un campo que una página pinta como contraseña se apunta enmascarado (`***`). Ver
[Registro de cambios](sdk/change-log.md).

### Correo saliente

Encolar un correo (`IEmail`) no pide permisos de tabla: la bandeja es de la plataforma, como las series. Las páginas sí:
`EMAIL-VIEW` lee la bandeja y sus adjuntos y puede reintentar y cancelar; `EMAIL-ADMIN` además gestiona los buzones y
*Email Setup*. La contraseña SMTP y el secreto de cliente de Graph son campos `[Secret]` (cifrados, nunca de vuelta a la
ficha). El HTML de un correo se sanea al encolar. Ver [Correo saliente](email.md).

### Cola de trabajos

El conjunto del sistema `JOBQUEUE` da todo sobre las entradas, sus parámetros y las categorías y lectura del registro, que
solo escribe la plataforma. Una entrada corre **como quien la puso preparada** (o la encoló con `IJobScheduler`), con sus
permisos y los indirectos que declara el job; las que crea la instalación corren como el sistema. Si ese usuario ya no
existe o no puede iniciar sesión, la ejecución falla y hay que volver a ponerla preparada. Ver [Cola de trabajos](job-queue.md).

### Sesiones activas

El conjunto del sistema `SESSIONS` abre *Active sessions* y permite cerrarlas: ver la lista pide Read sobre *Active
Session* y cerrar, Delete. Ver [Sesiones activas](environments.md#sesiones-activas).

### Campos calculados, relaciones, subpáginas y widgets

- Un FlowField exige **leer la tabla origen**: sin ese permiso `TableService` lo deja sin calcular (su valor por defecto) y rechaza ordenar o filtrar por él con `PermissionDeniedException` (`TableService.CanCalculate`).
- Una relación (`[TableRelation]`) exige leer la tabla relacionada para ofrecer el desplegable: sin ese permiso la ficha edita el campo como texto y la clave foránea comprueba el valor al guardar (`TableService.CanLookup`).
- Una subpágina (`Part<T>()`, `FactBox<T>()`) se pinta solo si quien actúa puede ejecutar su página y leer su tabla (`PageParts.Allowed`); «New» en una subpágina pide insertar y «Delete» borrar, como en cualquier lista.
- Un widget del Role Center se pinta y se ofrece en «Add widget» solo si se puede leer su tabla (`WidgetDataService.CanShow`); sus datos pasan por las mismas comprobaciones que `TableService`; pulsar un widget solo abre páginas que se pueden ejecutar y un enlace a una página sin permiso de ejecución no aparece (`WidgetNavigation`, `LinksWidgetView`).
- El perfil (Role Center de inicio) de cada usuario lo asigna el administrador en su ficha (página **Users**, campo «Profile»); el propio usuario puede cambiarlo desde el inicio o en «My settings».
- **Quién aparece en la página Users.** La primera vez que alguien abre un entorno (`MainLayout`), `EnvironmentUsers`
  escribe su fila en `dotfoundry.environment_user`, sea quien sea: miembro de la organización o personal de plataforma
  (`Administrator`, `Technician`), que entra en todos los entornos. La página **Users** lista los miembros más esas
  filas, así que también se puede dar un perfil al personal. La fila no concede nada: quién puede entrar y qué puede
  hacer siguen saliendo de la pertenencia y los roles.

## Clientes de la API

En la página **API clients** se crea un cliente escribiendo su nombre en la ficha nueva y se le dan roles en su subpágina. Todos son máquina a máquina: la ficha enseña el `client_id` y el secreto de su primera credencial **una sola vez**, justo al crearlo (solo se guarda el hash); «New credential» añade otro secreto ([Credenciales y rotación](#credenciales-y-rotación)). Obtener un token y usarlo:

```bash
curl -s https://erp.example.com/connect/token \
  -d grant_type=client_credentials -d client_id=integration-xxxx -d client_secret=... -d scope=dotfoundry
curl -s https://erp.example.com/api/me -H "Authorization: Bearer <access_token>"
```

El token es un JWT firmado con RS256 (cabecera `kid` de las claves de `/.well-known/jwks`, emisor la dirección pública con `/` final) y lleva como claims el id del cliente (`dotfoundry:client_id`), su nombre, sus roles, la credencial con cuyo secreto se obtuvo (`dotfoundry:credential_id`) y, si se limitó, sus entornos; el ámbito es `dotfoundry`. Dura diez minutos y lleva la marca de concurrencia del cliente (`dotfoundry:client_stamp`): borrar el cliente o cambiar sus roles o entornos deja sin valor los tokens ya emitidos en como mucho 30 segundos (403, `DF0394`; `ActiveApiClients`, auditoría S-13), y lo mismo revocar su credencial (403, `DF0556`). Cada cliente tiene un límite de `DotFoundry:Api:RequestsPerMinute` peticiones por minuto (600; 429 con `Retry-After`, `DF0387`). Un cliente M2M solo puede usar `client_credentials`: pedir con él `/connect/authorize` devuelve 400.

**Organización de un cliente** (26/11/2026). Los clientes de la API están en el centro de administración y cada uno es de una organización (propiedad `dotfoundry:organization` de la aplicación de OpenIddict, claim `dotfoundry:organization` del token): solo entra en los entornos de esa organización (`ApiService`, `DF0357`) y solo lo ven el personal de la plataforma y sus propietarios. Sin organización es de toda la plataforma y solo lo crea el personal.

**Entornos de un cliente.** En la ficha del cliente, *Environments* limita a qué entornos (`organización/entorno`) llega su token; vacío, a todos los de su organización. Se guarda en las propiedades de la aplicación de OpenIddict (`dotfoundry:environments`) y el token lo lleva como claims `dotfoundry:environment`; `ApiService` responde 403 si la ruta `/{tenant}/{entorno}/api/...` no es uno de ellos. Así un cliente de pruebas no toca producción aunque tenga los mismos roles. Los endpoints protegidos de la API exigen la directiva `SecurityDefaults.ApiPolicy` (token de OpenIddict); `/api/me` es la plantilla, y las páginas API de OData (`/{tenant}/{entorno}/api/...`, [Páginas API](sdk/api-pages.md)) la usan: el cliente necesita roles con permiso de ejecutar la página API y los de tabla de cada operación. El [servidor MCP](mcp.md) de cada entorno (`/{tenant}/{entorno}/mcp`) usa la misma directiva y las mismas comprobaciones: un agente se conecta con el token de un cliente de la API y puede hacer lo que pueda el cliente.

**Suscripciones (webhooks).** Solo un cliente M2M puede suscribirse ([Llamar a las páginas API](api.md#9-recibir-avisos-de-cambios-webhooks)); cada suscripción es de su `dotfoundry:client_id` y solo él la ve, renueva o borra (las demás responden 404). Al crearla hace falta poder ejecutar la página API y leer su tabla; un aviso solo dice qué fila cambió, nunca sus datos, así que el cliente los relee con su token y sus permisos. Como mucho 200 por cliente y entorno. Defensa contra SSRF: el receptor es `https://` (`http://` solo en desarrollo o con `DotFoundry__Api__Webhooks__AllowHttp=true`), sin credenciales en la URL; una dirección privada, de *loopback*, de enlace local (incluidos los metadatos de las nubes, `169.254.169.254`), de NAT del operador o de multidifusión se rechaza al crearla si es literal y al conectar si el nombre resuelve a una (el `HttpClient` resuelve y comprueba en su `ConnectCallback`, así un cambio de DNS posterior tampoco pasa); no se siguen redirecciones. `DotFoundry__Api__Webhooks__AllowPrivateNetworks=true` lo permite para un ERP en la misma red (13/11/2026). Cada aviso va firmado (03/12/2026, auditoría S-08): `X-DotFoundry-Timestamp` (segundos Unix) y `X-DotFoundry-Signature` = `v1=` y el HMAC-SHA256 en hexadecimal de `{timestamp}.{cuerpo}` con el `signingSecret` que devuelve la creación de la suscripción (solo entonces; se guarda cifrado). El receptor recalcula la firma sobre el cuerpo tal cual, la compara en tiempo constante y descarta los avisos de más de cinco minutos. Una dirección IPv6 que lleva dentro una IPv4 (Teredo, NAT64 `64:ff9b::/96`, 6to4 `2002::/16`) se juzga por la IPv4.

**Galerías de extensiones.** Las galerías NuGet ([galleries.md](galleries.md)) las configura el personal de la plataforma (las comunes) o el propietario de una organización (las suyas). Su contraseña o token se cifra con Data Protection, no vuelve a la interfaz y solo se manda al servidor del índice de la galería. La misma defensa contra SSRF que los webhooks: `https://`, sin credenciales en la URL y sin redes privadas salvo `DotFoundry__PackageFeeds__AllowPrivateNetworks=true`. Instalar de una galería es ejecutar su código en el servidor: la pública solo la activa el personal de la plataforma y toda instalación pasa por la validación y por quien administra el entorno.

**Feed de símbolos.** El feed de símbolos de cada entorno ([debugging.md](debugging.md)) sirve los paquetes de extensión instalados a clientes M2M. Es el único punto que también acepta HTTP Basic con el id de cliente y el secreto (`SecurityDefaults.ClientBasicScheme`, política `SecurityDefaults.SymbolFeedPolicy`), porque NuGet no puede enviar un token; la identidad es la que llevaría el token del cliente, así que se aplican sus entornos, su organización y su sello. Un secreto incorrecto queda en el log y se responde 401. Además del entorno, el cliente necesita un rol que pueda abrir la página *Symbol packages* (`DF0431`): el feed entrega código de extensiones, que puede ser privado. Una extensión que declara `ShowMyCode = false` solo se sirve como paquete de referencia (firmas sin cuerpos de métodos ni símbolos), así que ni siquiera un cliente autorizado recibe su código.

**Sesiones de depuración.** Depurar nunca engancha un depurador al proceso; una sesión de depuración solo graba las ejecuciones a las que apunta ([debugging.md](debugging.md)). Abrir una requiere permiso para abrir *Debug sessions*, y grabar a otros usuarios, clientes de API o trabajos requiere *Active sessions* (`DF0433`). El personal de la plataforma que no es miembro de una organización necesita el consentimiento de un propietario en *Debug Setup*, que dura 24 horas. La cabecera `DotFoundry-Debug` es un token aleatorio que se compara en tiempo constante y solo se acepta del propietario o del cliente de la sesión (`DF0437`). Las instantáneas pueden contener datos de negocio: se cifran con Data Protection, solo su propietario las descarga (`DF0436`), se borran a los 7 días, los secretos y los miembros que lo parecen se ocultan, los valores de los parámetros SQL nunca se graban y *Record Table Values* puede limitar las filas de tabla a su clave. Un entorno de producción solo se instrumenta en modo depuración, que se desactiva solo a las 24 horas. La depuración en vivo, que detiene ejecuciones en los puntos de interrupción de un depurador, solo existe en sandboxes (`DF0450`): el depurador se adjunta con el token de la sesión por un WebSocket que no pide otro inicio de sesión, solo lee los valores grabados, y como mucho se detienen a la vez 2 ejecuciones por entorno y 10 por instancia, cada una continúa sola a los 10 minutos (`DF0451`, `DF0452`).


### Credenciales y rotación

Un cliente tiene hasta **10 credenciales activas** (`api_client_credential` en el esquema de seguridad): cada una es un
secreto con su propio nombre, caducidad y revocación, así que un secreto se sustituye sin cortar el servicio: «New
credential», desplegar el secreto nuevo y después «Revoke» del antiguo.

- **New credential** (lista y ficha del cliente) pregunta cuánto dura (90 días, 6 meses, 1 año o 2 años, hasta el
  máximo de [Ajustes de inicio de sesión](#ajustes-de-inicio-de-sesión), 2 años por defecto) y enseña el secreto una vez
  en un diálogo. Las demás credenciales siguen funcionando. La primera credencial del cliente, creada con él, dura un año
  (o el máximo, si es menor). Una undécima credencial activa o una duración mayor da `DF0557`.
- **Subpágina Credentials** de la ficha: nombre (editable), estado (*Active*, *Expiring Soon*, *Expired*, *Revoked*),
  caducidad, último uso (al minuto), quién la creó y cuándo, y revocación. **Revoke** para el secreto al momento y los
  tokens que obtuvo en como mucho 30 segundos (403, `DF0556`).
- **Comprobar un secreto.** El gestor de aplicaciones de OpenIddict (`DotFoundryApplicationManager`) compara el
  `client_secret` con las credenciales activas del cliente, con el mismo hash que usa OpenIddict, en lugar del secreto
  único de la aplicación; el acceso HTTP Basic del feed de símbolos (`ClientBasicAuthenticationHandler`) hace lo mismo.
  El secreto de una credencial revocada o caducada recibe `invalid_client` y el motivo va al registro (`DF0556`).
- **Aviso de caducidad.** Cada día a las 06:00 UTC un trabajo avisa por correo de las credenciales que caducan en los
  próximos 14 días, una vez cada una, con la plantilla *API credential expiring* del
  [correo de la instancia](email.md#correo-de-la-instancia): a los propietarios de la organización del cliente, o a los
  administradores de la plataforma si es un cliente de la plataforma. La lista *API clients* tiene las columnas *Active
  credentials* y *Expiring soon* y una vista *Expiring soon*.
- **Al actualizar.** La migración `ApiClientCredentials` convierte el secreto actual de cada cliente en una credencial
  llamada *Initial* sin caducidad, con el mismo hash: ningún cliente deja de funcionar. Los tokens emitidos antes de
  actualizar no llevan credencial y solo duran sus diez minutos.

## Identidad externa: cualquier proveedor OpenID Connect

Con `DotFoundry__Identity__Mode=Oidc` (26/11/2026) la web inicia sesión en cualquier proveedor OpenID Connect configurado
solo con la sección `DotFoundry:Identity:Oidc` (`OidcIdentityOptions`), sin compilar nada. El proveedor solo dice quién es
la persona: roles, conjuntos de permisos, organizaciones y miembros siguen en la plataforma y se gestionan en el
[centro de administración](admin-center.md), como en modo `Local`, salvo que las organizaciones vengan de un claim
(abajo). La API sigue siendo solo de clientes M2M del OpenIddict propio. `PrincipalPermissions` deja sin permisos a quien
no pertenece a la organización del entorno (`IEnvironmentMembership`, `DF0330`), en cualquier modo.

| Clave (`DotFoundry:Identity:…`) | Por defecto | Para qué |
| --- | --- | --- |
| `Mode` | `Local` | `Oidc` activa este modo |
| `Oidc:Authority` | (obligatoria) | El emisor del proveedor; su configuración se lee de `/.well-known/openid-configuration`. `https://` salvo en desarrollo |
| `Oidc:ClientId` | (obligatoria) | La aplicación web dada de alta en el proveedor |
| `Oidc:ClientSecret` | vacío | Su secreto: user-secrets en local, variable secreta en Coolify. Vacío, cliente público (siempre con PKCE S256) |
| `Oidc:Scopes` | `openid profile email` | Los ámbitos que se piden; `openid` va siempre |
| `Oidc:DisplayName` | `Single sign-on` | El nombre del proveedor en la pantalla de inicio de sesión («Sign in with …») y en los mensajes |
| `Oidc:NewUsers` | `Existing` | `Existing`: solo entra quien ya tiene usuario (se enlaza por su correo verificado). `Create`: también los demás, con un usuario sin roles |
| `Oidc:AllowedEmailDomains` | vacío | Si tiene valores, solo entran correos de esos dominios (`empresa.com`) |
| `Oidc:TrustEmail` | `false` | Da el correo por verificado aunque el proveedor no mande `email_verified` (Entra ID no lo manda). Nunca vale para enlazar a alguien del personal (`Administrator`, `Technician`): ver «Personal y correo» |
| `Oidc:SignOutAtProvider` | `true` | Salir cierra también la sesión del proveedor si publica `end_session_endpoint` (Google no lo publica) |
| `Oidc:Claims:Subject`, `Email`, `EmailVerified`, `Name` | `sub`, `email`, `email_verified`, `name` | Los claims del `id_token` que se leen. En Entra ID, `oid` y `preferred_username` |
| `Oidc:Claims:Organizations` | vacío | El claim con las organizaciones de la persona (ver abajo). Vacío, se gestionan en el centro de administración |

Sin `Authority` o `ClientId` el host no arranca (`DF0360`). Si el proveedor no responde, el host arranca igual
(`TolerantProviderConfiguration` devuelve una configuración vacía y lo reintenta) y entrar lleva a la pantalla de inicio de
sesión con `DF0361`. La dirección de vuelta que se da de alta en el proveedor es `https://<dominio>/signin-oidc` y la de
salida `https://<dominio>/signout-callback-oidc`.

**Cómo entra.** `OidcSignIn` (en `DotFoundry.Security`) reconfigura el mismo esquema `DotFoundry.Oidc` de siempre con la
autoridad, el client id y el secreto, código con PKCE y canje normal contra el `token_endpoint` del proveedor (sin
`LoopbackTokenClient`). Los claims salen del `id_token` (no se pide `userinfo`): en Keycloak, el mapeador tiene que tener
«Add to ID token». Al volver, `ExternalUsers.LinkAsync` busca el usuario sombra por `AppUser.ExternalSubject`; si no hay, lo
enlaza con el usuario que tenga ese correo verificado; si tampoco, lo crea sin roles solo con `NewUsers=Create`. Un correo
ya enlazado a otro `sub`, o de un usuario existente sin verificar, no se enlaza (`DF0363`); sin usuario, fuera de los
dominios o bloqueado, tampoco (`DF0362`). La sesión es la cookie de Identity de la sombra, así que el sello de seguridad,
los roles y `AppClaimsPrincipalFactory` no cambian. El nombre que se muestra se renueva en cada entrada.

**Pantalla de inicio de sesión.** Con inicio de sesión externo `/account/login` no pide contraseña: enseña «Sign in with
…» y, si no se pudo entrar (`?failed=DF0361`…), el motivo y «Try again». Una página sin sesión va directa al proveedor.
*Switch account* manda `prompt=select_account`.

**Segundo factor en el proveedor.** El proveedor gestiona las contraseñas y los segundos factores. Con *Require a Second
Factor at the Provider* activado en [Ajustes de inicio de sesión](#ajustes-de-inicio-de-sesión), una entrada cuyo
`id_token` no trae ningún valor `amr` aceptado (por defecto `mfa`, `otp`, `hwk`, `swk` o `fido`) se rechaza antes de
enlazar al usuario, y la pantalla de inicio de sesión lo dice (`DF0558`). La mayoría de proveedores mandan `amr` (Entra
ID, Keycloak, Okta…); Google no, así que no lo actives con Google.

**Organizaciones por claim.** Con `Claims:Organizations` (por ejemplo `groups`), cada valor del claim es `id` o `id|rol`:
`id` es el id externo de la organización (`Customer.ExternalOrganizationId`, un GUID como el `tid` de Entra) o su código, y
`rol` es `owner`, `admin` (propietario) o `member`. Lo que no casa con ninguna organización se ignora. En cada entrada se
copian como miembros con origen *External* (`MemberSource.External`): se añaden, cambian de papel
y se quitan según lo que diga el proveedor, y un propietario nuevo recibe su `Superuser` por defecto. Un cambio en el
proveedor llega en la siguiente entrada. Entonces los miembros, nombres, bloqueos y altas no se cambian en la plataforma
(`DF0354`); sin el claim, sí.

**Contraseñas.** Con `Oidc` las fichas de usuarios y miembros no enseñan la contraseña y el servidor la rechaza
(`DF0364`). *Platform users* enseña *External sign-in* (enlazado) y la acción **Unlink sign-in** (solo el personal de la
plataforma): olvida el `sub` y cierra las sesiones, para volver a enlazar por correo, por ejemplo al cambiar de proveedor.

**Indicadores del modo.** `PlatformIdentityOptions` distingue `ExternalSignIn` (`Oidc`: sin contraseñas, *Switch account*,
salir en el proveedor) y `ExternalOrganizations` (`Oidc` con el claim: miembros de solo lectura). La pertenencia a los
entornos es siempre la de los miembros de la organización (`OrganizationEnvironmentMembership`).

Ejemplos (en Coolify, las mismas claves como `DotFoundry__Identity__Oidc__…`):

```json
// Entra ID, un inquilino
"DotFoundry": { "Identity": { "Mode": "Oidc", "Oidc": {
  "Authority": "https://login.microsoftonline.com/<tenant-id>/v2.0", "ClientId": "<application-id>",
  "DisplayName": "Microsoft", "TrustEmail": true, "Claims": { "Subject": "oid", "Email": "preferred_username" } } } }

// Google, solo la empresa
"DotFoundry": { "Identity": { "Mode": "Oidc", "Oidc": {
  "Authority": "https://accounts.google.com", "ClientId": "<id>.apps.googleusercontent.com",
  "DisplayName": "Google", "AllowedEmailDomains": [ "empresa.com" ] } } }

// Keycloak, con las organizaciones en un claim «organizations» (mapeador de atributo de usuario multivalor, en el ID token)
"DotFoundry": { "Identity": { "Mode": "Oidc", "Oidc": {
  "Authority": "https://keycloak.ejemplo.com/realms/dotfoundry", "ClientId": "dotfoundry-web",
  "DisplayName": "Keycloak", "NewUsers": "Create", "Claims": { "Organizations": "organizations" } } } }
```

Entra ID con varios inquilinos (`/common`), varios proveedores a la vez y los tokens del proveedor en la API quedan para
más adelante. El recorrido `tests/e2e/oidc.mjs` lo prueba contra un proveedor falso (`tests/e2e/oidc-provider.mjs`).

## Claves y certificados

Las claves de Data Protection (cookie de sesión, antiforgery, tickets de inicio de sesión) y los certificados autofirmados con los que OpenIddict firma y cifra los tokens se guardan en la carpeta `DOTFOUNDRY_KEYS_PATH` (`/app/keys`, volumen `dotfoundry-keys` en el compose). Sin esa variable (desarrollo) Data Protection usa su carpeta de usuario y OpenIddict certificados de desarrollo.

## Esquema y migraciones

El esquema `dotfoundry_security` no es de extensión: es un `DbContext` clásico con migraciones en `src/DotFoundry.Security/Model/Migrations`, que `SecurityBootstrap` aplica al arrancar. Para cambiar el modelo:

```bash
dotnet tool install -g dotnet-ef
dotnet ef migrations add NombreDelCambio --project src/DotFoundry.Security --output-dir Model/Migrations
```

## Cómo iniciar sesión por dentro

La web entra por OpenID Connect contra el propio servidor (`FirstPartyClient`, cliente público `dotfoundry-web` que `SecurityBootstrap` crea o actualiza al arrancar: consentimiento implícito, código + PKCE obligatorio, ámbitos `openid profile email roles`, direcciones de vuelta del mismo origen que la petición, así vale con cualquier dominio detrás del proxy):

1. Una página sin sesión (`RedirectToLogin`) o la cookie sin validar mandan a `/account/challenge?returnUrl=…`, que lanza el desafío del esquema `DotFoundry.Oidc` hacia `/connect/authorize`.
2. Sin sesión de inicio (cookie `.DotFoundry.Sso`), `/connect/authorize` manda a `/account/login?returnUrl=<la petición de autorización>`. Con `prompt=none` responde `login_required`.
3. La pantalla de inicio de sesión es un componente interactivo y no puede escribir cookies: comprueba la contraseña con `SignInManager`, pide a `LoginTickets` un ticket cifrado de un solo uso (un minuto) y navega con recarga completa a `/account/signin?ticket=…`, que emite la cookie `.DotFoundry.Sso` (14 días deslizantes si se marcó «Keep me signed in», de sesión si no) y vuelve a la autorización.
4. Con la cookie `.DotFoundry.Sso` y el sello de seguridad del usuario igual al de la cookie, `/connect/authorize` emite el código. Un cambio de contraseña, de roles o de código de usuario cambia el sello y obliga a entrar otra vez.
5. `/signin-oidc` canjea el código (`LoopbackTokenClient`, una llamada a la dirección local de Kestrel con el `Host` público para que el emisor coincida), valida el `id_token` con las claves del servidor y crea la cookie de Identity con los claims de siempre (`AppClaimsPrincipalFactory`: nombre, roles, código de usuario).

Salir (`/account/signout` o `/connect/logout`) borra las dos cookies. `/connect/userinfo` devuelve los datos del usuario según los ámbitos del token. El circuito de Blazor sigue usando la cookie de Identity (`ICurrentUser` la lee), igual que antes.

## Código de usuario

Cada usuario tiene un código corto y único (`AppUser.UserCode`: mayúsculas, cifras, `.`, `_`, `-`, hasta 50;). Si no se escribe al crear el usuario (página **Users**), se propone a partir del correo (`eva@…` → `EVA`, y `EVA2` si ya existe); los usuarios anteriores lo reciben al arrancar (`UserService.EnsureCodesAsync`). Va en la cookie como claim `dotfoundry:user_code` y en el `id_token` como `preferred_username`; `ICurrentUser.UserCode` lo da a las extensiones (null para un cliente M2M o un proceso).

Una extensión vincula sus registros a usuarios con `[UserCode]` en un campo de texto (el agente de un helpdesk, el comercial de una cuenta) y filtra «lo mío» con `%me` ([Campos y validación](sdk/fields.md#campos-de-usuario-usercode-y-me)). La plataforma lo resuelve con `IUserDirectory` (en `DotFoundry.Sdk`, implementado por `UserDirectory`): el lookup de la ficha busca usuarios por código, nombre o correo y la validación guarda el código en mayúsculas o rechaza uno que no existe.

## Entornos y centro de administración

Los usuarios, roles, conjuntos de permisos y clientes M2M viven en el plano de control (base `dotfoundry`, esquema `dotfoundry_security`): son de la plataforma, no de cada entorno, así que una misma cuenta puede entrar en varios entornos. Desde el 26/11/2026 una persona solo entra en los entornos de las organizaciones de las que es miembro (`OrganizationEnvironmentMembership`; el personal de la plataforma, en todos), y sus roles, salvo los de la plataforma (`Administrator`, `Technician`), se asignan por organización o por entorno (`user_role_assignment`, `RoleAssignments`). La migración `AdminCenter` añade `user_role_assignment`, `owner_default_grant` y la organización de roles y conjuntos. `PlatformAdminCenterAccess` sustituye al `AllowAllAdminCenterAccess` del runtime y la directiva `AdministratorPolicy` (panel `/jobs`) acepta `Administrator` y `Technician`. Todo el detalle, en [Centro de administración](admin-center.md).

## Idioma y región del usuario

`AppUser.Language` y `AppUser.Region` (migración `UserCulture`) guardan lo que el usuario elige en «My settings» (`UserSettingsCard`, dirección `my-settings`).
Al iniciar sesión (`/account/signin`) y al guardarlos (`/account/culture`, con sesión) `UserCultures.Apply` escribe la
cookie de cultura; sin preferencias la borra y manda el navegador. Ver [Idiomas y formatos regionales](languages.md).

`AppUser.TimeZone` (migración `UserTimeZone`, 13/11/2026) guarda la zona horaria que el usuario elige en «My settings»
(lookup sobre la tabla virtual `dotfoundry.time_zone`, que el conjunto `LOGIN` deja leer); sin ella manda la del navegador.
Decide dónde empiezan los días, semanas y meses de los gráficos por periodo (ver [Zona horaria](sdk/role-centers.md#zona-horaria)).

## Vista previa de archivos

El visor de PDF e imágenes (13/11/2026, `Shared/FilePreview`) pide `/{tenant}/{entorno}/files/{id}?inline=1`, que exige
sesión y poder leer la tabla del archivo, como la descarga. `FileStorage.DownloadAsync(id, inline)` solo concede la vista en
línea a PDF e imágenes de mapa de bits (`FilePreviews`): el resto, SVG y HTML incluidos, sale con `Content-Disposition:
attachment` aunque se pida en línea, para que un archivo subido no ejecute nada en nuestro dominio. Toda descarga lleva
`X-Content-Type-Options: nosniff` y `Cross-Origin-Resource-Policy: same-origin`, y la vista en línea,
`Content-Security-Policy: frame-ancestors 'self'` (solo la propia aplicación la enmarca). Una descarga que no se muestra en
línea sale como `application/octet-stream`, sea cual sea el tipo que dio quien la subió, con `Content-Security-Policy:
sandbox; default-src 'none'`: un script o una página subidos nunca los carga una página de la instancia (`<script src>`)
ni se ejecutan si se abren (lo mismo para los archivos que devuelve una acción). El PDF se muestra en un `iframe` hacia esa dirección: es la excepción aprobada a «solo Blueprint»
(18/10/2026). Con S3 y enlaces firmados, la redirección lleva `inline` en la cabecera firmada.

## Páginas incrustadas

Una página `[Page(Access = PageAccess.Embedded)]` se abre sin sesión en `/{tenant}/{entorno}/embed/{página}?t=…`
(13/11/2026). El token lo crea `EmbedLinks` (DotFoundry.UI, `IEmbedLinks` del SDK) solo para un cliente de la API (claim
`dotfoundry:client_id`) y es un `EmbedTicket` cifrado y firmado con un protector de Data Protection de tiempo limitado (propósito
`DotFoundry.Embed.v1`): entorno (base de datos), empresa, página, registro o filtros, cliente y roles, como mucho una hora. Un
token cambiado, caducado o de otro entorno no abre nada.

Al canjearlo, `EmbeddedPageHost` fija la empresa del ticket y la identidad del cliente en `EmbeddedPrincipal` (scoped, tipo
de autenticación `DotFoundryEmbed`): `PrincipalCurrentUser` la devuelve y `PrincipalPermissions` calcula los permisos de los roles
del cliente pero **solo deja leer** (ni insertar, ni modificar, ni borrar, ni `IsSuper`). No se usa ninguna cookie, así que
funciona en un iframe de otro sitio aunque el navegador bloquee las de terceros; mientras el circuito sigue abierto la página
sigue viéndose aunque el enlace caduque.

Un enlace se abre **una vez** (el ticket lleva un id; `EmbedRedemptions` lo recuerda hasta que caduca y registra una
segunda apertura con `DF0635`), así que uno copiado del historial del navegador o de un registro no abre nada. El ticket
lleva también el sello de concurrencia del cliente: el enlace solo se abre si el cliente no ha cambiado, y la página
abierta lo comprueba cada minuto, así que borrar el cliente, regenerar su secreto o cambiar sus roles o entornos cierra
las páginas incrustadas que abrió.

Cabeceras (`UseDotFoundryEmbedding`): `Content-Security-Policy: frame-ancestors 'self'` más los orígenes de
`DotFoundry:Embedding:AllowedOrigins`, sin `X-Frame-Options` (lo pone la protección antifalsificación), `Referrer-Policy:
no-referrer` para que el token no salga en el `Referer` y `Cache-Control: no-store`. La dirección `embed` no escribe las cookies
de entorno ni de empresa.

## Inicio de sesión local

Con el modo `Local` (03/12/2026, auditoría S-04) la plataforma se trata como de producción aunque sea una instancia propia:

- **Contraseñas de al menos 12 caracteres** (`RequiredLength`), sin más reglas de composición.
- **Cambio en el primer acceso.** Una contraseña que pone un administrador (al crear el usuario o en su ficha) lleva el claim `dotfoundry:must_change_password`: al entrar, la pantalla pide una nueva, distinta de esa, antes de emitir la cookie (`DF0392`). El primer administrador de las variables de entorno no lo lleva.
- **Límite por dirección IP** (`LoginThrottle`): 20 intentos fallidos en 15 minutos desde la misma dirección la frenan (`DF0390`), además del bloqueo de la cuenta tras diez. Las contraseñas equivocadas no bloquean una cuenta con verificación en dos pasos (con la contraseña sola no se entra en ella), así que quien conoce un correo no puede dejar fuera a su dueño; los códigos equivocados sí. La dirección es la del navegador solo si viene de un proxy de confianza (ver «Dirección pública y proxies»).
- **Verificación en dos pasos (TOTP).** En *My settings*, grupo *Security*: «Set up two-step verification» enseña el QR (y la clave) para Microsoft Authenticator, Google Authenticator o cualquier aplicación TOTP; «Turn on two-step verification» pide un código para comprobarlo y enseña diez códigos de recuperación (cada uno vale una vez); «New recovery codes» los cambia y «Turn off…» la quita. Con ella activa, la pantalla de inicio de sesión pide el código después de la contraseña (`DF0391`; un código mal cuenta como intento fallido). El emisor del QR es el nombre de la app vigente (`DotFoundry:Branding:AppName` o el puesto en *Branding* del Admin center).
- **Obligatoria para el personal.** Con *Require Two-Step Verification for Staff* activado en [Ajustes de inicio de sesión](#ajustes-de-inicio-de-sesión), a un administrador o técnico que no la tiene, la pantalla de inicio de sesión le enseña el QR y la clave justo después de la contraseña, y escribe el primer código para activarla; luego vienen los códigos de recuperación y la entrada sigue. Entrar con una llave de acceso ya cuenta como dos factores.

Con `Oidc` todo esto lo hace el proveedor.

## Llaves de acceso (passkeys)

En el modo `Local` cada persona puede entrar con una **llave de acceso** (passkey: WebAuthn, el soporte propio de ASP.NET
Core Identity) en lugar de la contraseña y el código de dos pasos:

- **Añadir una.** *My settings* muestra cuántas hay y «My passkeys» abre la lista; «Add a passkey» lleva a
  `/account/passkeys/new`, donde el navegador la crea (en el dispositivo, una llave de seguridad o un gestor de
  contraseñas) tras escribir un nombre. Como máximo 10 por cuenta y nombres de hasta 100 caracteres (`DF0555`). La
  persona recibe un correo de «llave de acceso añadida» si el [correo de la instancia](email.md#correo-de-la-instancia)
  está configurado.
- **Entrar.** «Sign in with a passkey» en la pantalla de inicio de sesión pide al navegador cualquier llave de este
  sitio; no se escribe el correo. Una llave cuenta como **los dos factores**: el navegador siempre pide desbloquearla
  (huella, cara o PIN: verificación de usuario `required`), así que no se pide el código de dos pasos. Una cuenta
  bloqueada, una llave de otro sitio o de otra cuenta, o una petición cancelada se rechazan (`DF0554`) y cuentan para el
  límite por dirección (`DF0390`).
- **Dirección.** El navegador ata cada llave al dominio del sitio. El servidor compara el origen del navegador con la
  dirección por la que se abrió la pantalla (con `DotFoundry:PublicUrl`, la pública), exactamente, y rechaza marcos de
  otro sitio. Cambiar el dominio de la instancia deja inservibles las llaves existentes: las personas entran con su
  contraseña y añaden otras.
- **Desactivadas.** Con *Allow Passkeys* desactivado en [Ajustes de inicio de sesión](#ajustes-de-inicio-de-sesión), la
  pantalla de inicio de sesión no las ofrece y no se aceptan (`DF0555`); las llaves guardadas se conservan para cuando se
  vuelvan a activar.
- **Dispositivo perdido.** «Remove all passkeys» en la ficha del usuario (*Users*, *Platform users*) las quita y cierra
  las sesiones de la persona; la contraseña sigue funcionando.

Con `Oidc` aquí no hay llaves de acceso: el proveedor decide cómo se entra. Las pantallas Blazor no tienen petición HTTP,
así que `AccountPasskeys` comprueba la ceremonia en el circuito contra la dirección de la pantalla y guarda el desafío en
su memoria, de un solo uso; `wwwroot/js/passkeys.js` es la parte del navegador. Las llaves se guardan en
`dotfoundry_security.user_passkey` (versión 3 del esquema de Identity, migración `Passkeys`).

## Contraseñas olvidadas y enlaces de bienvenida

En el modo `Local`, una vez configurado el [correo de la instancia](email.md#correo-de-la-instancia) y con `DotFoundry:PublicUrl`:

- **«¿Has olvidado tu contraseña?»** en la pantalla de inicio de sesión abre `/account/forgot-password`. Sea cual sea la
  dirección que se escriba, la respuesta es la misma, así que la pantalla no revela quién tiene cuenta. Si la dirección
  es de un usuario que no está bloqueado, recibe un enlace a `/account/reset-password` que vale **una vez** y durante
  **30 minutos** (por defecto; ver [Ajustes de inicio de sesión](#ajustes-de-inicio-de-sesión)). Las peticiones se limitan a 5 por dirección y 20 por dirección IP cada hora (`DF0553`, solo en el
  registro).
- **Elegir la contraseña nueva** levanta un bloqueo temporal, confirma la dirección de correo, quita la marca de
  «tiene que cambiar la contraseña» y cierra todas las sesiones abiertas (cambia el sello de seguridad, que es también lo
  que hace que el enlace valga una sola vez). Después la persona entra como siempre, con la verificación en dos pasos si
  la tiene, y recibe un correo de «contraseña cambiada». Un enlace caducado o ya usado lo dice (`DF0552`).
- **Enlace de bienvenida.** Un usuario creado sin contraseña (*Usuarios*, *Usuarios de la plataforma*, miembros de una
  organización) recibe un enlace para elegirla, válido **24 horas** (por defecto). Sin el correo de la instancia el usuario se crea
  igual; un administrador puede ponerle una contraseña o enviarle el enlace más tarde.
- **«Enviar enlace para restablecer la contraseña»** en la ficha del usuario (*Usuarios* y *Usuarios de la
  plataforma*) envía el mismo enlace a petición de un administrador, en lugar de escribir una contraseña temporal.

Las plantillas de estos correos se editan en el centro de administración (*System Email Templates*). Con `Oidc` nada de
esto aplica: el proveedor gestiona las contraseñas.

## Ajustes de inicio de sesión

*Sign-in Settings* en el centro de administración (`/admin/sign-in-settings`, solo personal de la plataforma) reúne cómo
se entra en la instancia. Los valores viven en una fila de `dotfoundry_security.sign_in_settings` y cada nodo los lee con
una caché de 30 segundos (`SignInSettingsService`), así que un cambio llega a todo el clúster en ese tiempo.

| Ajuste | Por defecto | Qué hace |
| --- | --- | --- |
| Allow Password Reset | activado | Ofrece «¿Has olvidado tu contraseña?» ([Contraseñas olvidadas](#contraseñas-olvidadas-y-enlaces-de-bienvenida)). Un administrador puede seguir enviando un enlace desde la ficha del usuario |
| Reset Link Valid (Minutes) | 30 | Duración de un enlace de restablecimiento, de 5 a 240 minutos |
| Welcome Link Valid (Hours) | 24 | Duración de un enlace de bienvenida, de 1 a 168 horas |
| Allow Passkeys | activado | Añadir [llaves de acceso](#llaves-de-acceso-passkeys) y entrar con ellas |
| Require Two-Step Verification for Staff | desactivado | Administradores y técnicos la configuran al entrar ([Inicio de sesión local](#inicio-de-sesión-local)) |
| Require a Second Factor at the Provider | desactivado | Con `Oidc`: rechaza tokens sin un valor `amr` aceptado (`DF0558`) |
| Accepted Methods (amr) | `mfa, otp, hwk, swk, fido` | Los valores `amr` que cuentan como segundo factor |
| Max. API Credential Lifetime (Days) | 730 | Lo máximo que puede durar una [credencial de cliente API](#credenciales-y-rotación) nueva, hasta 1825 |

Con `Local` la ficha enseña los grupos de contraseñas y de llaves de acceso; con `Oidc`, el del proveedor externo; el de
clientes API, siempre. Hasta que el personal guarda la ficha, valen los valores por defecto. La duración de los enlaces se
comprueba contra el momento en que se creó cada enlace, así que acortarla también acorta los enlaces ya enviados.

## Personal y correo

Con un proveedor externo, una persona se enlaza la primera vez por su correo verificado. Para el personal de la plataforma
(roles `Administrator` y `Technician`) no basta un correo que solo da por bueno la configuración (`Oidc:TrustEmail`): hace
falta que el propio proveedor mande `email_verified` (auditoría S-15, 03/12/2026), porque con un proveedor que no verifica
correos cualquiera que pusiera ese correo en su cuenta entraría como administrador. Si no, la entrada falla con `DF0363`.
Con Entra ID (que no manda `email_verified`) el primer administrador se enlaza por su identificador con
`DOTFOUNDRY_ADMIN_SUBJECT` (el `oid`, o el claim configurado como `Subject`); al resto del personal se le da el papel después
de su primera entrada como usuario normal.

## Dirección pública y proxies

`DotFoundry:PublicUrl` (`DotFoundry__PublicUrl`, 03/12/2026, auditoría S-05) es la dirección con la que se llega a la
plataforma (`https://erp.contoso.com`). Con ella, el esquema, el servidor y la ruta base de cada petición son esos, no los
que diga la cabecera `Host`; el emisor de los tokens y las direcciones de retorno salen de ahí. Una dirección que no es
absoluta http(s) impide arrancar (`DF0393`). Sin ella, se usa la de la petición (desarrollo).

Las cabeceras `X-Forwarded-*` solo se aceptan de los proxies de `DotFoundry:Proxy:KnownNetworks` (por defecto las redes
privadas y *loopback*, que cubren a Coolify y Docker): de cualquier otro origen se ignoran, así que nadie falsea su IP para
saltarse el límite de intentos. En producción, mientras la lista es la de por defecto, el registro del servidor avisa al
arrancar (`DF0636`): cualquier otra cosa en una red privada (otro contenedor, una máquina de la red de la oficina) podría
hacerse pasar por cualquier dirección. Ponla a la red del propio proxy inverso
(`DotFoundry__Proxy__KnownNetworks__0=10.0.1.0/24`).

## Cabeceras de seguridad

`UseDotFoundrySecurityHeaders` (auditoría S-09) añade a toda respuesta una política de contenido: scripts solo del propio
sitio (`script-src 'self'`, sin `unsafe-inline` ni `unsafe-eval`), estilos del sitio y en línea (los necesita Blueprint),
imágenes y fuentes del sitio, `data:` y `blob:`, marcos del sitio y `blob:` (la vista previa de PDF), `object-src 'none'`,
`base-uri` y `form-action 'self'` y `frame-ancestors 'self'` (o la de las páginas incrustadas). También `nosniff`,
`Referrer-Policy: strict-origin-when-cross-origin` y una `Permissions-Policy` que apaga cámara, micrófono y ubicación. El
panel de Hangfire (`/jobs`) no la lleva (usa scripts en línea). Por eso la aplicación no tiene manejadores en línea: los
botones de reconexión de Blazor van en `wwwroot/js/reconnect.js`. Y por eso la web pide a OpenIddict el código en la dirección (`response_mode=query`) y no con `form_post`, cuya página
se envía sola con un script en línea que la política bloquearía.

## Otras protecciones

- **Cierre de sesión.** `/connect/logout` solo cierra la sesión si trae el `id_token_hint` de esa sesión (auditoría S-10): un enlace de otro sitio no saca a nadie.
- **Cambio de entorno y empresa.** `/session/select` exige sesión y solo acepta un entorno del que se es miembro; la dirección de vuelta es siempre de la aplicación (ni `//` ni `/\`) (auditoría S-11).
- **Filtros en la dirección.** Una lista solo acepta en la query los campos que la página enseña o filtra (columnas, campos de filtro, clave y relaciones): un parámetro con otro campo se ignora, así que la dirección no sirve para filtrar por lo que la página no deja ver (auditoría S-06; `PageRoutes.FiltersFrom`). No hay permisos por empresa ni por fila: las empresas de un entorno son de la misma organización.
- **Campos secretos.** `[Secret]` en un campo de texto lo guarda cifrado con Data Protection (`dfs1:…`), lo pinta como contraseña, lo deja fuera del registro de cambios, de Excel y de la API (auditoría S-07; ver [data.md](data.md#campos-secretos)). El inspector de página también lo muestra enmascarado.
- **Archivos sin fila.** Un archivo que no está enlazado a ningún registro (lo que sube una acción o el código de una extensión) solo lo descarga quien lo subió o quien lo puede todo (auditoría S-16).
- **Credenciales rechazadas** (`CredentialThrottle`). Antes de la autenticación, una dirección con más de 50 credenciales rechazadas en 15 minutos (un 401 en cualquier petición que lleve cabecera `Authorization` o `DotFoundry-Debug`, o un `/connect/token` rechazado) recibe 429 con `Retry-After` (`DF0631`; las llamadas del propio servidor desde una dirección de loopback nunca cuentan): los secretos de los clientes, las contraseñas del feed de símbolos, los tokens de la API y los códigos de inicio de sesión de desarrollo no se pueden adivinar a toda velocidad, y cada secreto equivocado ya no cuesta un hash completo gratis.
- **Jobs con identidad.** Un job que encola una extensión corre como el usuario que lo encoló (también un cliente M2M) y con sus permisos; si el usuario ya no existe, no corre. Se encola al confirmar la transacción.

## Extensiones: código de confianza

Una extensión es código .NET que corre en el proceso con los permisos de la plataforma; no hay caja de arena. Por eso
(03/12/2026: las extensiones las escribe y sube su propio equipo):

- Solo el personal de la plataforma (`Administrator`) sube, valida, instala, actualiza, desinstala o borra paquetes, también desde las galerías (`DF0120`). Quien monta su propia instancia es su personal.
- `dotnet dotfoundry publish` (19/12/2026) solo llega a sandboxes y actúa como un miembro del personal que lo aprobó en el navegador: un token de desarrollo guardado como hash por equipo y sandbox que dura 8 horas, solo funciona con la clave del equipo al que se emitió (`DF0632`), se anuncia por correo a cada superadministrador y se revoca en *Tokens de desarrollo* (`DF0520`, `DF0521`). Cuando la instancia arranca contenedores de entorno, solo publica en sandboxes con su propio contenedor (`DF0633`). Ver [Publicar en un sandbox desde el editor](developer-publish.md).
- La validación lee los ensamblados del paquete **sin cargarlos** (`AssemblyInspector`) y solo acepta las API de .NET de una lista blanca: nada de ensamblados internos (`DotFoundry.*` salvo el SDK, EF Core, Npgsql, ASP.NET Core, Hangfire, OpenIddict), archivos, procesos, variables de entorno, sockets, carga de ensamblados, emisión de código, reflexión que invoca ni código nativo (`DF0121`), ni llamadas a tipos o miembros que no existen en lo instalado (`DF0122`). Ver [Lista blanca de API de las extensiones](#lista-blanca-de-api-de-las-extensiones). Es una red de seguridad para errores del propio equipo, no una frontera contra código malicioso.
- El código de una extensión no puede pedir servicios internos de la plataforma al contenedor (`DF0123`).
- Cada entorno llega a PostgreSQL con su propio rol, y los paquetes nunca corren en el plano de control: ver [Aislamiento de los entornos](#aislamiento-de-los-entornos).

## Aislamiento de los entornos

Desde el 08/12/2026, el código de un entorno no puede llegar a los datos de otro entorno ni al plano de control a través
de la base de datos (`EnvironmentDatabaseRoles`, `src/DotFoundry.Runtime/Environments/`):

- **Un rol de PostgreSQL por entorno**, con el mismo nombre que su base (`dotfoundry_env_<cliente>_<entorno>`) y el
  comentario `dotfoundry:environment`. Es dueño de su base y de todo lo que contiene, no puede iniciar sesión en ninguna
  otra base y no tiene `SUPERUSER`, `CREATEDB` ni `CREATEROLE`. El pool de conexiones del entorno usa ese rol, nunca la
  conexión de la plataforma. A `PUBLIC` se le quitan `CONNECT` y `TEMPORARY` en todas las bases que gestiona la
  plataforma: el plano de control, cada entorno, la papelera y las copias.
- **La contraseña** son 32 bytes aleatorios, generados al crear el rol y guardados en
  `dotfoundry_control.environment.database_password` protegidos con Data Protection (decisión D1). Si se pierden las
  claves, el siguiente arranque genera otra y la cambia en PostgreSQL en lugar de fallar. Rotarla es vaciar la columna y
  reiniciar.
- **Migración**: en cada arranque `EnvironmentRegistry` crea el rol de cada entorno que no lo tiene, le da la propiedad
  de todos los esquemas, tablas, secuencias, rutinas y tipos de su base y quita `PUBLIC`. Una instancia existente se
  migra en su primer arranque con esta versión, sin pasos a mano. Si falla, el entorno arranca igualmente con la conexión
  de la plataforma y la lista *Environments* del centro de administración muestra el aviso con el motivo (`DF0129`).
- **Entornos borrados**: su rol se queda sin inicio de sesión (`NOLOGIN`) mientras la base está en la papelera y se
  elimina con ella. Las copias (`create database … template …`) reciben el rol del entorno nuevo.
- **La plataforma nunca trabaja como superusuario**: un superusuario se salta los roles. Si el usuario configurado lo
  es (el `dotfoundry` del compose es el superusuario de la imagen), al arrancar, antes de que se conecte nada más, el
  host crea o actualiza su propio rol `<usuario>_app` (`NOSUPERUSER CREATEDB CREATEROLE`, con una contraseña derivada de la del superusuario con HKDF-SHA256: la misma en cada arranque, no se guarda en ningún sitio y no devuelve la del superusuario), le da la
  base del plano de control y lo que el superusuario tenía en ella y en las bases de entorno que aún eran suyas, lo hace
  miembro (con `ADMIN`) de todos los roles de entorno y a partir de ahí se conecta con él
  (`EnvironmentDatabaseRoles.ApplicationRoleAsync`). Se ejecuta en cada arranque y no necesita pasos a mano
  ([despliegue](deployment.md#usuario-de-la-base-de-datos)). Si no puede, el host arranca como superusuario, registra
  `DF0125` con el motivo y lo muestra en el centro de administración (decisión D3). Un usuario que no es superusuario se
  usa tal cual y necesita `CREATEDB` y `CREATEROLE`.
- **El plano de control no admite paquetes** (`DF0128`): subir o instalar un paquete en el runtime `admin` se
  rechaza, y un paquete registrado ahí no se carga. El código de una extensión solo corre dentro de un entorno.
- **Los paquetes no pueden hacerse pasar por la plataforma**: un ensamblado de un paquete con un nombre reservado
  (`System`, `System.*`, `Microsoft.*`, `mscorlib`, `netstandard`, `DotFoundry`, `DotFoundry.*` o cualquier biblioteca
  que aporta el host, como `Npgsql`) lo rechaza la validación en lugar de tomarlo como código propio del paquete, porque
  al ejecutarse respondería en su lugar el ensamblado real del host. Los ids que empiezan por `dotfoundry.` son de la
  plataforma (su código se salta las comprobaciones de permisos por id), y un paquete que use uno se rechaza (`DF0121`).
- **Traducciones por entorno**: los textos de los `Translations/*.json` de un paquete solo sirven de respaldo a los
  paquetes del mismo entorno; los textos del host son de todos ([idiomas](languages.md)).

## Lista blanca de API de las extensiones

Desde el 08/12/2026 la validación comprueba las API de .NET que usa un paquete contra una **lista blanca** en lugar de
una lista de API prohibidas: lo que no está en la lista se rechaza (`DF0121`), así que una API nueva de .NET queda
cerrada hasta que alguien la abra. Las reglas están en `ExtensionApiRules` (`src/DotFoundry.Runtime/Extensions/`) y el
mismo archivo se compila en el analizador y en la herramienta `dotnet dotfoundry check`, así que los tres dicen lo mismo.

- **Granularidad** (decisión D1): espacios de nombres exactos (`System.Collections.Generic`, no `System.Collections.*`),
  después tipos denegados dentro de un espacio permitido (`System.Threading.Thread`, `System.Console`,
  `System.AppDomain`, los invocadores por reflexión `MethodInvoker` y `ConstructorInvoker`…), espacios donde solo se
  permiten algunos tipos (`System.IO`: flujos, lectores, escritores y
  `Path`; `System.Net`; partes de `System.Runtime.InteropServices`) y miembros denegados de tipos permitidos
  (`Type.GetType(string)`, `Assembly.Load*`, `Activator.CreateInstance(Type)`, `MethodInfo.Invoke`,
  `Expression.Compile`, `StreamReader(string)`, `XmlReader.Create(string)`, `XDocument.Load(string)`, los cargadores
  de archivo de `X509Certificate2`…). El genérico `Activator.CreateInstance<T>()` y `new T()` están permitidos.
- **Identidad, no nombres**: un tipo cuenta como .NET o como el SDK porque la referencia resuelve a un ensamblado que
  aporta el host (`System.*`, `netstandard`, `DotFoundry.Sdk`, las abstracciones de `Microsoft.Extensions` para
  inyección de dependencias, registro e `IHttpClientFactory`), nunca por el espacio de nombres que declare un paquete.
  Un paquete no puede traer un ensamblado con uno de esos nombres ([Aislamiento de los entornos](#aislamiento-de-los-entornos)).
- **Hilos** (decisión D3): `Task`, `Task.Run`, `Parallel` y `Task.WhenAll` están permitidos; `Thread`, `ThreadPool`,
  `Timer`, `PeriodicTimer` y `ExecutionContext.SuppressFlow` no (el trabajo que sobrevive a la petición va a la cola de
  trabajos).
- **Expresiones regulares** (decisión D4): `Regex` está permitido y toda expresión sin tiempo máximo propio recibe el de
  la instancia, `DotFoundry:Extensions:RegexTimeout` (2 segundos), para que un patrón no pueda bloquear el proceso.
- **Código inseguro**: `Unsafe`, `MemoryMarshal` y los punteros se rechazan en el código de la extensión. Se lee el IL de
  cada método para que los auxiliares que genera el compilador (`<PrivateImplementationDetails>`, arrays en línea,
  expresiones de colección) puedan seguir usando `Unsafe`. P/Invoke, el código no verificable e
  `IgnoresAccessChecksTo` se rechazan.
- **HTTP**: una extensión puede usar `IHttpClientFactory` y clientes tipados (`services.AddHttpClient<T>()` en su
  `IExtensionStartup`). Configure los manejadores que configure, el manejador principal de cada cliente es el canal
  saliente de la plataforma, con las mismas reglas que `IOutboundHttp`
  ([Llamadas salientes](#llamadas-salientes-de-las-extensiones)). `new HttpClient()` sigue rechazado.
- **Al escribir código**: el analizador `DF0121` de `DotFoundry.Sdk.Analyzers` avisa en el editor de las mismas API,
  solo en el proyecto que declara `[assembly: Extension]` (su proyecto de pruebas puede usar archivos o reflexión), y
  `dotnet dotfoundry check` también inspecciona las bibliotecas que trae la extensión.

### Bibliotecas que trae el paquete: consentimiento

Un paquete puede traer bibliotecas de terceros (sus dependencias NuGet). Se inspeccionan con las mismas reglas. Cuando
los únicos hallazgos están en esas bibliotecas, el paquete no queda *Invalid* sino **Needs consent** (`DF0410`): el
informe de validación lista cada biblioteca con su SHA-256 y lo que usa, y el personal de la plataforma puede aceptarlas
todas con **Consent to libraries** (05/12/2026):

- El consentimiento es para esa **versión del paquete**: el registro (`extension_package.library_consent`) guarda cada
  ensamblado, su SHA-256 y los hallazgos aceptados, además de quién dio el consentimiento y cuándo. Una versión nueva lo
  vuelve a pedir, y una biblioteca cuyos bytes cambian no queda cubierta.
- Tras el consentimiento el paquete se vuelve a validar; un paquete de galería con instalación automática se instala
  entonces.
- El ensamblado propio de la extensión (el que tiene `[assembly: Extension]`) nunca admite consentimiento, ni una
  biblioteca que referencia partes internas de la plataforma o tiene un nombre reservado.
- El consentimiento se guarda con el paquete, en el entorno donde se subió.

### Ajustes de la instancia

| Ajuste | Por defecto | Qué hace |
| --- | --- | --- |
| `DotFoundry:Extensions:Unrestricted` | `false` | `true` convierte los hallazgos de la lista blanca en avisos (se registra `DF0412` al arrancar y quedan en el informe de validación): los paquetes pueden usar archivos, reflexión y el resto. Las referencias a partes internas de la plataforma, los nombres de ensamblado reservados y las referencias rotas (`DF0122`) se siguen rechazando, y cada entorno conserva su propio rol de base de datos |
| `DotFoundry:Extensions:AllowedApis` | (vacío) | Entradas extra para la lista blanca: `namespace:System.IO.Pipelines`, `type:System.IO.File`, `member:System.Type.GetType`. Una entrada que no se puede leer detiene el host con `DF0411` |
| `DotFoundry:Extensions:RegexTimeout` | `00:00:02` | Tiempo máximo por defecto de toda expresión regular del proceso (D4) |

Como variables de entorno: `DotFoundry__Extensions__Unrestricted`, `DotFoundry__Extensions__AllowedApis__0`, `__1`…,
`DotFoundry__Extensions__RegexTimeout` ([despliegue](deployment.md#variables-de-entorno)).

Los servicios del SDK que sustituyen lo que cierra la lista blanca (fórmulas de fecha, archivos CSV y de ancho fijo,
importación de Excel, secretos, almacenamiento aislado, FTP/SFTP y envoltorios del SDK sobre bibliotecas de terceros)
llegan en pull requests posteriores (decisión D5).

## Límites de una sola instancia

DotFoundry está pensado para un solo proceso por base de datos (auditoría S-12, hallazgo 10 del informe de solidez): el
catálogo de extensiones cargadas, el límite de intentos por IP, los de las páginas públicas y la API, los tickets de inicio
de sesión, las sesiones activas y la cola del registro de cambios viven en la memoria del proceso. Dos réplicas detrás de un balanceador no se
avisan entre sí: instalar en una no cambia la otra y cada una cuenta sus propios límites. Un despliegue corta las sesiones
abiertas (se reconectan solas). Escalar en horizontal necesitaría avisar del cambio de modelo entre procesos y llevar esos
contadores a un almacén común. El [contenedor por entorno](hosting.md) no cambia esto: reparte los entornos entre procesos
(uno por contenedor de entorno), y cada uno es una sola instancia del suyo.

