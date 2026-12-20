# Centro de administración

[English](../admin-center.md) · **Español**

El centro de administración (26/11/2026) es una aplicación aparte dentro del host, en `/admin`, donde se
administra la plataforma: entornos, organizaciones, sus miembros, los clientes de la API, las operaciones de la
plataforma y, para su personal, los usuarios de toda la plataforma. Cada entorno sigue teniendo lo suyo (extensiones,
empresas, usuarios y roles del entorno, trabajos de sus extensiones) en su propia dirección `/{organización}/{entorno}/`.

## Quién entra y qué ve

`IAdminCenterAccess.ScopeAsync` (runtime) da el **ámbito** de quien actúa (`AdminCenterScope`: un nivel y, si es
propietario, sus organizaciones). Con la seguridad registrada lo calcula `PlatformAdminCenterAccess`:

| Nivel | Quién | Qué administra |
| --- | --- | --- |
| `Super` (superadministrador) | Rol de plataforma `Administrator` (el primer administrador, `DOTFOUNDRY_ADMIN_*`) | Todo |
| `Technician` (técnico) | Rol de plataforma `Technician` | Todo, salvo cambiar o borrar superadministradores y técnicos (`DF0352`) |
| `Owner` (propietario) | Miembro `Owner` de una organización (`customer_member`) | Solo sus organizaciones (`DF0351` fuera de ellas) |
| `None` | El resto, los clientes de la API y los visitantes | Nada: no ve el centro (`DF0350`) |

Un proceso del sistema (jobs, arranque) es superadministrador. Sin seguridad (pruebas) `AllowAllAdminCenterAccess` da
`Super`.

Lo que puede cada nivel:

- **Organizaciones** (`organizations`): crear y borrar, solo el personal de la plataforma; un propietario ve las suyas y
  cambia su nombre y su correo de contacto, nunca el código, la organización externa ni el bloqueo. Su ficha enseña sus
  entornos y sus miembros. El código `admin` está reservado.
- **Entornos** (`environments`): un propietario crea, copia y borra sandbox de sus organizaciones y crea producciones;
  borrar una producción es del personal de la plataforma (`DF0355`).
- **Miembros** (`members`): quién entra en los entornos de cada organización y quién es su propietario. Añadir un miembro
  con un correo que no tiene usuario lo crea (con la contraseña de la ficha). Una organización no se queda sin
  propietario (`DF0353`). Con el modo `Oidc` y el claim de organizaciones, los miembros vienen del proveedor (origen
  *External*) y aquí solo se leen (`DF0354`). Con inicio de sesión externo (`Oidc`) no hay
  contraseñas (`DF0364`): un miembro nuevo se enlaza por su correo la primera vez que entra.
- **Clientes de la API** (`api-clients`): cada uno es de una organización y solo entra en sus entornos (`DF0357`); uno
  sin organización es de toda la plataforma y solo lo crea el personal.
- **Galerías de paquetes** (`package-feeds`): las galerías NuGet de las que los entornos instalan extensiones
  ([galleries.md](galleries.md)). Las comunes (sin organización) son del personal de la plataforma; un propietario las ve
  y administra las de sus organizaciones, que solo ven sus entornos. La contraseña o el token se guarda cifrado y no
  se enseña.
- **Operaciones** (`operations`): los trabajos de la plataforma (crear, copiar y borrar entornos, validar paquetes…). Un
  propietario ve los de los entornos de sus organizaciones.
- **Usuarios de la plataforma** (`platform-users`): solo para el personal. Todas las personas, sus roles de plataforma
  (`Administrator`, `Technician`) y sus organizaciones. *External sign-in* dice si están enlazadas con una identidad del
  proveedor (`Oidc`); la acción **Unlink sign-in** la olvida (cierra sus sesiones y la próxima entrada vuelve a
  enlazar por el correo, por ejemplo al cambiar de proveedor).
- **Marca** (`branding`): solo para el personal. Nombre, icono y colores del tema de toda la instancia, por encima de la
  configuración del host ([ui.md](ui.md#marca-desde-el-admin-center)).

Las extensiones se instalan **por entorno**: siguen en la página *Extensions* de cada entorno, que abren el
personal de la plataforma y los propietarios de su organización (`PlatformErrors.ManagesEnvironment`), igual que
*Extension gallery*, que instala desde las galerías configuradas aquí. Un propietario ve lo instalado y los informes,
pero **subir, validar, instalar, actualizar, desinstalar o borrar** un paquete es solo del personal (`Administrator`;
`DF0120`, auditoría S-01, 03/12/2026): una extensión es código con plena confianza en el servidor. Ver
[seguridad](security.md#extensiones-código-de-confianza).

## Páginas del centro y de los entornos

Las páginas del centro llevan `[AdminCenterPage]` (`DotFoundry.Runtime.Environments`) y solo se ejecutan en el plano de
control; el resto, solo en los entornos (`AdminCenter.Fits`, comprobado en `PrincipalPermissions.CanRun`). Así Ctrl+K
enseña en cada sitio lo suyo. En el plano de control, quien entra en el centro tiene permisos `SUPER` y son los orígenes
de las páginas (`PlatformCustomerSource`, `PlatformEnvironmentSource`, `OrganizationMemberSource`…) los que filtran las
filas y rechazan lo que no le toca con su ámbito (`scope.Require(organización)`, `scope.RequireStaff()`).

| Página | Dirección | Ensamblado |
| --- | --- | --- |
| `PlatformEnvironmentList` / `PlatformEnvironmentCard` | `/admin/environments` (el inicio del centro) | Runtime |
| `PlatformCustomerList` / `PlatformCustomerCard` | `/admin/organizations` | Runtime |
| `PlatformBackgroundJobList` / `PlatformBackgroundJobCard` | `/admin/operations` | Runtime |
| `PlatformPackageFeedList` / `PlatformPackageFeedCard` | `/admin/package-feeds` | Runtime |
| `OrganizationMemberList` / `OrganizationMemberCard` (y la parte `OrganizationMemberPart` en la ficha de la organización) | `/admin/members` | Security |
| `PlatformApiClientList` / `PlatformApiClientCard` | `/admin/api-clients` | Security |
| `CenterUserList` / `CenterUserCard` | `/admin/platform-users` | Security |
| `PlatformBrandingCard` | `/admin/branding` | Runtime |
| `PlatformDeveloperTokenList` (solo personal; ver [Publicar en un sandbox](developer-publish.md)) | `/admin/developer-tokens` | Runtime |
| `PlatformFileSettingsCard` (solo personal) | `/admin/file-storage` | Runtime |
| `PlatformFileStoreList` / `PlatformFileStoreCard` con su `PlatformFileStoreSettingPart` (solo personal) | `/admin/file-stores` | Runtime |
| `PlatformPrivateNetworkList` / `PlatformPrivateNetworkCard` (solo personal) | `/admin/private-network` | Runtime |
| `PlatformInstanceEmailCard` (solo personal; ver [Correo de la instancia](email.md#correo-de-la-instancia)) | `/admin/instance-email` | Runtime |
| `PlatformSystemEmailTemplateList` / `PlatformSystemEmailTemplateCard` (solo personal) | `/admin/system-email-templates` | Runtime |
| `PlatformInstanceEmailOutboxList` / `PlatformInstanceEmailOutboxCard` (solo personal) | `/admin/instance-email-outbox` | Runtime |
| `PlatformSignInSettingsCard` (solo personal; ver [Ajustes de inicio de sesión](security.md#ajustes-de-inicio-de-sesión)) | `/admin/sign-in-settings` | Security |
| `PlatformExtensionTelemetryList` / `PlatformExtensionTelemetryCard` con su `PlatformSentTelemetryEventPart` (solo personal; ver [Permitir un publicador](telemetry.md#permitir-un-publicador)) | `/admin/extension-telemetry` | Runtime |
| `PlatformQuotaPlanList` / `PlatformQuotaPlanCard` (solo con cuotas activadas) | `/admin/plans` | Runtime |
| `PlatformEnvironmentTierList` / `PlatformEnvironmentTierCard` (solo con contenedores o cuotas activados) | `/admin/environment-tiers` | Runtime |

Con las [cuotas](quotas.md) activadas, la ficha de la organización tiene un grupo *Plan y consumo* (plan, almacenamiento
usado y límite, solo lectura); solo el personal de la plataforma cambia el plan. Con un [proveedor de contenedores](hosting.md),
la ficha del entorno tiene un grupo *Alojamiento* (en proceso o contenedor, siempre encendido, estado del
contenedor) y el personal tiene las acciones *Mover a su propio contenedor* y *Mover a la instancia principal*. Con
contenedores o cuotas activados, su grupo *Tamaño* tiene el nivel; un propietario puede elegir un nivel hasta el máximo
de su plan. Para el personal de la plataforma, su grupo *Ficheros* elige el [almacén de ficheros](file-storage.md) del
entorno y muestra su última migración de ficheros, con las acciones *Cancelar migración de ficheros* y *Reintentar
migración de ficheros*.

Las direcciones antiguas dentro de un entorno (`environments`, `platform-customers`, `platform-background-jobs`,
`api-clients`, `admin`) llevan a su página del centro con recarga (`PageHost`, `PageRoutes.MovedTo`).

## La dirección y el shell

`EnvironmentAddress` reconoce el prefijo `/admin` como el plano de control (`EnvironmentAddress.AdminPrefix`,
`<base href="/admin/">`); abrirlo no cambia el entorno recordado en la cookie. `/admin` sin barra redirige a `/admin/` y
el inicio (`Pages/Home`) lleva a `environments`.

`Routes.razor` pinta el centro con `Shell/AdminCenterLayout`: una barra lateral de Blueprint (`BbSidebar`) con las
secciones que quien entra puede abrir (`TableService.CanOpen`), los entornos en los que es miembro («Open environment»,
con recarga a su dirección) y su menú de usuario con su nivel; arriba, el buscador (Ctrl+K) y el modo oscuro. Desde un
entorno, el menú de usuario tiene «Admin center» y, en su lista de entornos, «Manage environments», si el ámbito lo permite.

## Roles por organización y por entorno

Los roles de la **plataforma** (`Administrator`, `Technician`, `Anonymous`; `SecurityDefaults.PlatformRoles`) siguen en
Identity (`user_role`) y en los claims. Los demás se asignan **en una organización o en uno de sus entornos**, en la tabla
`dotfoundry_security.user_role_assignment` (usuario, rol, organización, entorno o nulo para toda la organización); un rol
de la plataforma no se asigna así (`DF0356`). `RoleAssignments` (singleton) los guarda en memoria y
`PrincipalPermissions` suma a los roles de la sesión los que valen en el entorno actual (`RolesIn`).

Un rol y un conjunto de permisos pueden ser de una organización (`CustomerCode` en `role` y `permission_set`): solo se
ven y se asignan en ella (`DF0351`). Los compartidos (sin organización) los crea y cambia el personal de la plataforma.

En la página *Users* de un entorno se ven los miembros de su organización; añadir uno lo hace miembro (y lo crea si no
existe, salvo cuando las organizaciones vienen del proveedor de identidad) y quitarlo lo saca de la organización y de sus roles allí. Su subpágina de roles tiene
«Applies to»: *Environment* (solo este entorno) u *Organization* (todos los de la organización).

### El SUPER por defecto de los propietarios

Un propietario recibe el rol del sistema `Superuser` (con el conjunto `SUPER`) en cada entorno de su organización: al
hacerse propietario, al crearse un entorno nuevo (`SecurityLifecycleEvents`, un `IEnvironmentLifecycleEvents` que llama
`ControlPlaneService`) y, cuando las organizaciones vienen del proveedor de identidad, al iniciar sesión. Se apunta en `owner_default_grant`, así que si alguien se lo quita
dentro del entorno no vuelve solo. Borrar un entorno o una organización se lleva sus asignaciones, y la
organización también sus roles y conjuntos propios.

## Miembros: Local y External

La pertenencia vive en el plano de control, `dotfoundry_control.customer_member` (organización, usuario, papel
`Member`/`Owner`, origen `Local`/`External`), con la caché `OrganizationMembers` (runtime).
`OrganizationEnvironmentMembership` deja entrar en un entorno a los miembros de su organización y al personal de la
plataforma; un cliente de la API, solo en los de su organización. Una organización bloqueada solo deja entrar al personal
de la plataforma.

- **Local** (por defecto): los miembros se añaden y se quitan en el centro de administración.
- **External**: en el modo `Oidc` con el claim de organizaciones, `ExternalUsers` copia las organizaciones del token a
  `customer_member` con origen `MemberSource.External` en cada inicio de sesión: añade, cambia el papel (`owner` y
  `admin` son propietarios) y quita lo que el proveedor ya no da. Los clientes de la API siguen siendo locales, bajo su
  organización.

## Errores (`DF0350`–`DF0359`)

Constantes en `AdminCenterErrors` (runtime); detalle en [errors.md](errors.md#centro-de-administración-df0350df0359).

## Pruebas

`AdminCenterAccessTests` (niveles, pertenencia, orígenes por ámbito, producción que un propietario no borra) y
`AdminCenterRoleTests` (roles por ámbito, SUPER por defecto que no vuelve, roles de la plataforma y de otra organización);
recorrido `tests/e2e/admincenter.mjs`.
