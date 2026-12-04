# Licencias, organizaciones y Dynasoft Hub

Este documento trata de las licencias **de las extensiones** que se venden a través de Dynasoft Hub, una integración
opcional. La licencia del código de DotFoundry (MPL-2.0) está en [`LICENSE`](../LICENSE) y lo que pide a quien monta una
instancia, en [autoalojamiento.md](autoalojamiento.md#licencia-qué-te-pide-la-mpl-20).

DotFoundry es el host, y cada extensión que se vende es un producto propio del Hub. El Hub es la
base donde los productos se registran, si quieren, para usar el licenciamiento de Dynasoft. Dynasoft emite la licencia y
la comprueba (Shiruka, 24/11/2026). El plan aprobado está en el documento
«DotFoundry con Dynasoft Hub» del proyecto.

El framework **no depende del Hub** (Shiruka, 24/11/2026): sin él, la autenticación es local con OpenIddict y todo vive en
la plataforma, que es la versión de código abierto. El núcleo solo sabe de licencias, organizaciones y asientos en
abstracto. Todo lo que habla con el Hub está en el proyecto `src/DotFoundry.Hub`, que es el único que referencia el SDK
`Dynasoft.Hub.Sdk.*` (`ArchitectureTests` lo comprueba).

## Modos de identidad

`DotFoundry__Identity__Mode` (sección `DotFoundry:Identity`, `PlatformIdentityOptions` en `DotFoundry.Security`) elige el modo:

| Modo | Personas | Licencias | Qué carga |
| --- | --- | --- | --- |
| `Local` (por defecto) | Usuarios locales de ASP.NET Core Identity; la web entra contra el OpenIddict propio | Ninguna: toda extensión es libre (`LicenseStatus.NotRequired`) | Solo el núcleo |
| `Hub` | Inicio de sesión en el Hub; cada persona tiene un usuario local «sombra» con sus roles y conjuntos de permisos | Las emite y comprueba el Hub | `DotFoundry.Hub` (`AddDotFoundryHub`, `MapDotFoundryHub`) |
| `Oidc` (26/11/2026) | Inicio de sesión en cualquier proveedor OpenID Connect con usuarios sombra, como el Hub; organizaciones locales o por claim ([seguridad](seguridad.md#identidad-externa-cualquier-proveedor-openid-connect)) | Ninguna, como en `Local` | Solo el núcleo (`OidcSignIn` en `DotFoundry.Security`) |

El host compila `DotFoundry.Hub` salvo con `-p:DotFoundryHub=false` (`dotnet build -p:DotFoundryHub=false`). En ese caso la imagen no
lleva el SDK del Hub y el modo `Hub` no hace nada. En los modos `Local` y `Oidc`, `[Extension(LicenseProduct = …)]` se ignora.

## Productos y licencias de las extensiones

Una extensión vendible declara su producto del Hub. El producto no tiene por qué coincidir con el id de la extensión:

```csharp
[assembly: Extension("northwind.helpdesk", Name = "Helpdesk", LicenseProduct = "helpdesk")]
```

Sin `LicenseProduct`, la extensión es libre. El producto base de la plataforma se
configura en `DotFoundry:Licensing:BaseProduct`.

La licencia de una extensión en el entorno de la sesión es la de su producto en la última comprobación
(`IEntitlements.Of(id)`, `ExtensionLicense`). Sus estados (`LicenseStatus`):

| Estado | Se puede usar | Cuándo |
| --- | --- | --- |
| `NotRequired` | Sí | La extensión no declara producto, o no hay licenciamiento |
| `Active`, `Trial`, `Free` | Sí, hasta `ValidUntil` | El Hub lo dice. Un sandbox nace `Free` 90 días y una producción `Trial` 30 días; después, de pago |
| `Pending` | No | El Hub aún no lo ha decidido (sin suscripción o pendiente de activar) |
| `Expired`, `Blocked` | No | La prueba venció o la suscripción se desactivó |
| `Unlicensed` | No | El producto no viene en la respuesta, o pasaron más de `OfflineDays` (15) días sin una comprobación correcta (`ExtensionLicense.Offline`) |

La plataforma decide sola con la última respuesta guardada (`EnvironmentLicenseSnapshot.StatusOf`), sin preguntar
al licenciador. Un estado que se puede usar vence al pasar `ValidUntil`, y deja de valer tras `OfflineDays` sin comprobar.

### Qué se aplica solo

`PrincipalPermissions` cruza los permisos de los roles con la licencia de la extensión dueña de la tabla, la página o el
informe. La extensión se busca por los metadatos del modelo del entorno.

- **Sin licencia usable**, la extensión queda de solo lectura: se abren sus páginas y se leen sus datos, pero no se
  inserta, modifica ni borra, y no se ejecutan sus acciones (`PermissionActionAuthorizer`). Los datos se conservan.
- **Sin asiento**, si el plan se vende por asiento (`DotFoundry:Licensing:SeatsFeature`, `seats-required` por defecto), la
  persona no ve nada de la extensión, como si no tuviera permiso.
- **Un proceso del sistema** (jobs de plataforma, sincronizar, copiar empresa, el periodo de gracia) no pasa por las
  licencias.

El mensaje de un permiso denegado dice el motivo con su código (`LicensingErrors.Explain`: `DF0331`, `DF0334`, `DF0335`).

### Lo que una extensión pregunta

Para lo que depende de un módulo, una funcionalidad o un límite del plan, la extensión recibe `IEntitlements` por
inyección:

```csharp
public sealed class EscalateTicket(IEntitlements entitlements, IUsageEvents usage)
{
    public async Task RunAsync(Ticket ticket)
    {
        var license = entitlements.Of("northwind.helpdesk");
        if (!license.HasModule("sla")) throw new PlatformException(T("SLA escalation is not included in your plan."));
        if (license.GetLimit("tickets") is { } limit && ticket.MonthCount >= limit) throw new PlatformException(T("…"));
        await usage.SendAsync("helpdesk.ticket.escalated", new Dictionary<string, object?> { ["tickets"] = 1 }, id: ticket.No);
    }
}
```

`IUsageEvents` mide consumos: sin licenciador solo deja traza (`LoggedUsageEvents`). Con el Hub va a su cola en PostgreSQL
(`HubUsageEvents`, `UsePostgreSqlOutbox` del SDK) con la organización del cliente (`organizationId`, la que empareja el
evento con la suscripción), el entorno, el cliente, si es sandbox y la empresa añadidos, y sobrevive a un reinicio.

Reglas de un evento de uso (26/11/2026, guía del Hub), las mismas con o sin Hub (`UsageEventTypes`, `DF0337`):

- El **tipo** va en minúsculas, dígitos, `.`, `_` y `-`, hasta 200 caracteres, y **empieza por el producto** de una
  extensión del entorno (o el producto base) y un punto: `helpdesk.ticket.escalated`. Es el mismo tipo que declara el
  consumo del producto en el catálogo del Hub; si no coincide, el evento se guarda pero no cuenta.
- Se envían **hechos** (un ticket escalado, un documento enviado), no cantidades facturables: el consumo lo calcula el Hub.
- Pasa siempre el **`id`**: un reintento con el mismo id es un duplicado y no un segundo consumo. Sin id, cada envío cuenta.

Las extensiones del sistema y las páginas de la plataforma no tienen producto: son siempre libres.

## Comprobación diaria (latido)

`LicenseHeartbeat` (`DotFoundry.Runtime/Licensing`) envía cada entorno de cliente al licenciador (`ILicenseChecker`). Es un
latido diario:

- **Cuándo**: cada día a `DotFoundry:Licensing:CheckHourUtc` (las 4 UTC por defecto, job `dotfoundry:license-check` en la cola
  `environments`). También al instalar o desinstalar una extensión (`ExtensionPackageService`), al crear o copiar un
  entorno (`EnvironmentProvisioner`) y con la acción *Check licenses now* de la página *Environments*.
- **Qué envía**: el entorno, su cliente y organización, si es sandbox, el número de empresas y las extensiones instaladas
  que no son del sistema (`appId`, nombre, editor, versión y producto).
- **Dónde guarda la respuesta**: en `dotfoundry_control.environment_license` (`EnvironmentLicense`): productos en JSON, token
  firmado, organización, hora de la última comprobación correcta y último error.
- **Si falla**: el entorno sigue con la última respuesta válida. Un fallo pasajero se reintenta en la siguiente pasada y
  un rechazo se registra con `DF0332`.

`LicensingState` (singleton) guarda en memoria lo leído del plano de control (licencias por entorno y organización de cada
cliente) y se invalida al guardar.

Sin licenciador registrado (`ILicenseChecker`), nada de esto hace nada y todo es libre.

### Licencia por instalación del Hub

El Hub reconoce el latido con una licencia `Identification` del producto base:

- **Tipo de evento**: `{producto base}.environment`, por ejemplo `dotfoundry.environment` (26/11/2026: lleva el prefijo del
  producto, como pide la guía; antes era `netplatform.environment`). `DotFoundry:Hub:EnvironmentEventType` lo cambia.
- **Valor fijo**: `$.apps[*].appId`.
- **Clasificador**: `$.sandbox` (sandbox gratis 90 días, producción en prueba 30 días y después de pago).

El id del evento es `entorno:aaaammdd`, así dos comprobaciones del mismo día no cuentan dos veces.

## Licencia base y periodo de gracia

Sin una licencia base válida, el entorno se conserva **30 días** y después se borra (Shiruka, 24/11/2026;
`DotFoundry:Licensing:GraceDays`). Durante la gracia se trabaja con normalidad, con un aviso arriba de cada página
(`MainLayout`: «This environment has no valid license»). El correo a los propietarios y administradores de la
organización lo envía el Hub, no la plataforma.

Solo abre la gracia un estado firmado por el licenciador: `Expired` o `Blocked` del producto base (`LicenseHeartbeat.GraceUntil`).
Ni `Pending`, ni un fallo de comunicación, ni que el producto no venga en la respuesta borran un entorno. La gracia se
guarda en `dotfoundry_control.environment.license_grace_until` (`DF0336` en el registro al abrirse), se cierra sola cuando la
licencia vuelve a valer y el job `dotfoundry:license-grace` (una hora después del latido) borra los entornos cuya fecha pasó
con `ControlPlaneService.RequestDeleteAsync`.

## Organizaciones, personas y asientos

- **Organización = cliente de la plataforma.** `dotfoundry_control.customer` tiene `external_organization_id` (el id de la
  organización en el Hub, único) y `blocked`. Un cliente creado por el Hub tiene como código el GUID de la organización.
  Los dos campos se ven en las páginas *Organizations* y *Organization* del [centro de administración](centro-administracion.md).
- **Miembros** (26/11/2026): el Hub manda. `HubUsers` copia las organizaciones de cada persona a
  `dotfoundry_control.customer_member` con origen *External* al iniciar sesión y con el aviso `user.accepted` (añade, cambia el
  papel y quita lo que ya no da); un `owner` o `admin` del Hub es propietario de la organización en el centro de
  administración y recibe su `Superuser` por defecto en sus entornos. En modo Hub no hay inicio de sesión local.
- **Pertenencia** (`IEnvironmentMembership`): con identidad externa, una persona solo trabaja en los entornos de los
  clientes de sus organizaciones (`ClaimEnvironmentMembership` en `DotFoundry.Security`). Sin pertenencia, sus permisos en
  ese entorno son ninguno (`DF0330`) y el entorno no sale en el selector. Pasan siempre los administradores de la
  plataforma y los clientes M2M locales (los limita su lista de entornos). Un cliente bloqueado solo deja entrar a los
  administradores de la plataforma.
- **Asientos** (`ISeatLicenses`): `ClaimSeatLicenses` mira los claims de la persona. Los clientes M2M, los procesos y los
  visitantes sin sesión no ocupan asiento.
- **Claims** (`LicensingClaims`): `dotfoundry:org` = `organización|rol` (`owner`, `admin` o `member`) y `dotfoundry:license` =
  `organización|producto`. Los pone `AppClaimsPrincipalFactory` a partir de `AppUser.ExternalOrganizations` y
  `AppUser.ExternalLicenses`, y se renuevan con el sello de seguridad (cada 5 minutos).
- **Permisos**: los conjuntos de permisos y los roles siguen en DotFoundry, asignados por organización o por entorno
  ([centro de administración](centro-administracion.md#roles-por-organización-y-por-entorno)). Los roles de organización
  del Hub deciden quién es propietario (administra la organización aquí y en el Hub), no los permisos dentro del entorno,
  salvo el `Superuser` por defecto del propietario, que se le puede quitar.

## Integración con el Hub (`DotFoundry.Hub`)

La integración sigue la guía genérica del Hub (SDK `Dynasoft.Hub.Sdk.*` 2026.11.26.3, 26/11/2026). DotFoundry es un host:
la instalación usa la cuenta de servicio de su **producto base** y cada extensión vendible es otro producto del Hub que
llega en la respuesta de la comprobación del entorno.

### Capacidades

| # | Capacidad de la guía | En DotFoundry |
| --- | --- | --- |
| C1 | Autenticación de usuarios | Sí. La web (Blazor Server) entra con OpenID Connect contra el Hub como aplicación web con secreto, y la API acepta tokens del Hub con la audiencia del proyecto |
| C2 | Organización y pertenencia | Sí. Las organizaciones y el papel de cada persona se leen del Hub (`GET api/v1/organizations/context`) al iniciar sesión y con cada token de la API |
| C3 | Manifiesto | No. Ver «Huecos del Hub» |
| C4 | Permisos del Hub | No: los permisos siguen en DotFoundry (conjuntos de permisos y roles). Del Hub solo sale quién es propietario de una organización |
| C5 | Licencias | Sí, por instalación (el latido de cada entorno) y por titular (asientos del claim `licenses`) |
| C6 | Consumos | Sí (`IUsageEvents`) |
| C7 | Gestión desde el producto | Registrado (`AddDynasoftHubManagement`), sin uso todavía |
| C8 | Webhooks | Sí (`/hub/webhooks`) |
| C9 | Aprovisionamiento | No: los entornos los crea la plataforma (`EnvironmentProvisioner`) |
| C10 | Resolver URLs | Lo usa el SDK para encontrar el Hub; la plataforma no llama a otros servicios |

### Piezas

`AddDotFoundryHub(builder)`, después de `AddDotFoundrySecurity`, registra lo siguiente si el modo es `Hub`:

| Pieza | Qué hace |
| --- | --- |
| SDK | `AddDynasoftHubClient` con `Hub:ProductKey` (sin él, `DotFoundry:Licensing:BaseProduct` o `dotfoundry`), `AddDynasoftHubLicensing`, `AddDynasoftHubManagement`, `AddDynasoftHubWebhooks` y `AddDynasoftHubEvents`. Si `DotFoundry:Licensing:BaseProduct` está vacío, el producto base es esa misma clave |
| `HubLicenseChecker` | El `ILicenseChecker`: `IHubLicensing.CheckInstallationAsync` con el evento del entorno; traduce `HubProductStatus` a `LicenseStatus` (`Unknown` es `Unlicensed`) |
| `HubWebClient` | El client id de la web, pedido al Hub por el nombre de la aplicación (`DotFoundry:Hub:WebApplication`, `IHubApplications.GetClientIdAsync`) la primera vez que hace falta, y el ámbito de la audiencia del proyecto (`urn:zitadel:iam:org:project:id:{proyecto}:aud`) |
| `HubSignIn` | Reconfigura el esquema OIDC de la web (`SecurityDefaults.OidcScheme`): la configuración del proveedor la da `HubOidcConfigurationManager` del SDK, y el client id y el ámbito de la audiencia se ponen en cada petición. Al volver lee las organizaciones del Hub y crea la cookie de Identity del usuario sombra. Si el Hub no responde o la aplicación no existe, iniciar sesión responde 503 |
| `HubOrganizations` | Las pertenencias de una persona (`IHubClient.GetOrganizationContextAsync`, 30 s en memoria). Si el Hub no responde se usan las organizaciones del token |
| `HubUsers` | Usuarios sombra: enlaza por `sub` (`AppUser.ExternalSubject`, único). La primera vez enlaza por correo verificado con un usuario existente o crea uno sin roles. Renueva organizaciones y asientos en cada inicio de sesión |
| Tokens del Hub en la API | Esquema JWT `DotFoundry.Hub` junto a los clientes M2M locales, con la configuración del SDK y la audiencia del proyecto (o `Hub:Api:Audience`). La organización llega en `X-Hub-Organization` (`Hub:Api:OrganizationHeader`) o en el claim `org`; tiene que ser cliente de la plataforma (`DF0333`) y la persona, miembro según el Hub (`DF0330`). El token se convierte en su usuario sombra con solo esa organización. `ApiPolicy` acepta un claim `dotfoundry:client_id` o `dotfoundry:org` |
| `HubWebhookHandler` | Avisos en `DotFoundry:Hub:WebhooksPath` (`/hub/webhooks`, firma con `Hub:Webhooks:Secret`). `user.accepted` añade la organización a la sombra; `seat.released` quita el asiento; `license.changed` vuelve a comprobar los entornos del cliente; `subscription.changed` además crea el cliente si es una suscripción al producto base. Una organización desconocida no falla |
| `HubUsageEvents` | `IUsageEvents` sobre `IHubEvents` con la cola en PostgreSQL del SDK |

Si el Discovery o el Hub no responden al arrancar, el host arranca igual: el SDK lo registra y reintenta cada 30 segundos
(`HubConnection`), y hasta entonces no se puede iniciar sesión con el Hub.

### Inicio de sesión, cuentas y salida

- La aplicación web es del tipo **web con secreto** (Blazor Server), así que no se declara desde el SDK
  (`Hub:Applications` es para aplicaciones PKCE): se da de alta a mano en *Catálogo → Productos → {producto base} →
  Aplicaciones* con el nombre de `DotFoundry:Hub:WebApplication` (`DotFoundry Web`), la URI de redirección
  `https://{dominio}/signin-oidc` y la de cierre de sesión `https://{dominio}/signout-callback-oidc`.
- **Cambiar de cuenta** (menú de usuario, solo con el Hub): `/account/challenge?prompt=select_account` muestra el selector
  de cuentas del Hub. `/account/challenge` solo admite `select_account` y `login` como `prompt`.
- **Salir** cierra la sesión local y la del Hub (`end_session`), que cierra todas las cuentas guardadas en el navegador.

### Secretos

Ningún secreto va en `appsettings`. En desarrollo, con user-secrets del host (`UserSecretsId` `dotfoundry-host-web`):

```bash
cd src/DotFoundry.Host.Web
dotnet user-secrets set "DotFoundry:Identity:Mode" "Hub"
dotnet user-secrets set "Hub:ProductKey" "dotfoundry"
dotnet user-secrets set "Hub:Credential:ClientId" "<client id de la cuenta de servicio>"
dotnet user-secrets set "Hub:Credential:ClientSecret" "<secreto de la cuenta de servicio>"
dotnet user-secrets set "Hub:Webhooks:Secret" "<secreto del webhook del producto>"
dotnet user-secrets set "DotFoundry:Hub:ClientSecret" "<secreto de la aplicación DotFoundry Web>"
```

En el despliegue sigue Coolify (Shiruka, 26/11/2026: la regla de la guía de desplegar solo en Azure no se aplica a
DotFoundry). Las mismas claves van como variables de la aplicación, con las de secreto marcadas como secretas:
`DotFoundry__Identity__Mode`, `Hub__ProductKey`, `Hub__Credential__ClientId`, `Hub__Credential__ClientSecret`,
`Hub__Webhooks__Secret` y `DotFoundry__Hub__ClientSecret` (ver [despliegue](despliegue.md)).

### Paquetes del SDK

Todos los `Dynasoft.Hub.Sdk.*` en la misma versión (`DynasoftHubSdkVersion` en `Directory.Packages.props`, ahora
2026.11.26.3). El feed `dynasoft-products` de Azure DevOps pide credenciales y la imagen se construye en Coolify sin ellas,
así que los `.nupkg` siguen en `packages/hub` (fuente `dynasoft-hub` de `NuGet.Config`, limitada a `Dynasoft.Hub.Sdk.*`),
empaquetados desde `src/Sdk` de la rama `hub/migracion` del Hub en la versión publicada. Para actualizarlos: `dotnet pack`
de cada paquete con `-p:Version=<versión>`, copiar los `.nupkg` y cambiar `DynasoftHubSdkVersion`. El SDK depende de
ASP.NET Core y EF Core 10.0.15, así que la plataforma va en esa versión.

## Huecos del Hub (26/11/2026)

Lo que falta en el Hub para DotFoundry. No se simula en la plataforma: se anota aquí y se avisa.

| Hueco | Efecto en DotFoundry | Mientras tanto |
| --- | --- | --- |
| Una cuenta de servicio está ligada a **un solo producto**, y el SDK publica un manifiesto por aplicación (`ForProduct`) | La instalación no puede publicar el manifiesto (permisos, licencias, consumos, módulos) de cada extensión vendible, que son productos distintos | Sin manifiesto (C3): las licencias, módulos y consumos de cada producto se definen a mano en su ficha del catálogo |
| Clientes de API por organización (M2M de clientes, propuesta `IHubApiClients`) | Un cliente no puede crear sus credenciales de API en el Hub | Los clientes de la API siguen siendo locales, bajo su organización, en el [centro de administración](centro-administracion.md) |
| El claim `licenses` y `GetHolderLicenseAsync` solo existen para titulares **con asiento** | Un producto sin asientos (solo consumo) no da módulos ni funcionalidades en el token | Los módulos y funcionalidades salen de la comprobación del entorno, no del token |
| Las aplicaciones web con secreto no se declaran desde el SDK | La aplicación `DotFoundry Web` se da de alta a mano, y su secreto se guarda a mano | Alta manual; el client id sí lo pide la plataforma por el nombre |
| El feed `dynasoft-products` pide credenciales | La imagen de Coolify no puede restaurar del feed | `.nupkg` en `packages/hub` |
| No hay API de perfil | `user.accepted` no trae el correo; el nombre y el correo salen del token | Datos del token (`sub`, `email`, `name`) |
| `subscription.changed` no dice a qué entorno va una suscripción | Un cliente con varias suscripciones del producto base no se distingue por `SubscriptionId` | Se vuelven a comprobar todos los entornos del cliente |
| `Tenancy:Provisioner = Simulated` y sin autoaprovisionamiento | El Hub no crea entornos en DotFoundry | Los crea la plataforma (C9 sin usar) |
| El correo del periodo de gracia a propietarios y administradores | Lo tiene que enviar el Hub | Aviso en la cabecera del entorno |
| La firma del claim `licenses` no se verifica aparte | Se confía en el token validado | |

## Configuración

| Clave | Por defecto | Qué es |
| --- | --- | --- |
| `DotFoundry:Identity:Mode` | `Local` | `Local` o `Hub` |
| `DotFoundry:Licensing:BaseProduct` | vacío | Producto base de la plataforma (abre la gracia) |
| `DotFoundry:Licensing:GraceDays` | `30` | Días de gracia sin licencia base |
| `DotFoundry:Licensing:SeatsFeature` | `seats-required` | Funcionalidad que hace que un plan se venda por asiento |
| `DotFoundry:Licensing:CheckHourUtc` | `4` | Hora UTC del latido diario |
| `Hub:ProductKey` | `DotFoundry:Licensing:BaseProduct` o `dotfoundry` | Clave del producto base en el catálogo del Hub |
| `Hub:Credential:ClientId`, `Hub:Credential:ClientSecret` | vacías | Cuenta de servicio del producto base (el secreto, en user-secrets o variable secreta) |
| `Hub:Webhooks:Secret` | vacío | Secreto de la firma de los avisos |
| `Hub:Api:OrganizationHeader`, `Hub:Api:Audience` | `X-Hub-Organization`, vacía (el proyecto del Hub) | Cabecera con la organización elegida y audiencia de los tokens del Hub en la API (SDK) |
| `Hub:HubUrl`, `Hub:Authority`, `Hub:ProjectId`, `Hub:DiscoveryUrl` | vacías | Solo para apuntar a otro Hub (el AppHost local del Hub): sin ellas, el Discovery |
| `DotFoundry:Hub:WebApplication` | `DotFoundry Web` | Nombre de la aplicación web en el Hub, de donde sale su client id |
| `DotFoundry:Hub:ClientSecret` | vacío | Secreto de la aplicación web |
| `DotFoundry:Hub:Scopes` | `openid profile email` | Ámbitos de la web, más el de la audiencia del proyecto |
| `DotFoundry:Hub:EnvironmentEventType` | `{producto base}.environment` | Tipo de evento del latido |
| `DotFoundry:Hub:WebhooksPath` | `/hub/webhooks` | Ruta de los avisos |

Como variables de entorno, con doble guion bajo: `DotFoundry__Identity__Mode=Hub`, `Hub__ProductKey=…` (ver
[despliegue](despliegue.md)).

## Páginas

- *Extension licenses* (`extension-licenses`, `Platform/LicensePages.cs`): una fila por extensión del entorno con su
  producto, estado, fecha, si quien mira ocupa asiento y sus módulos.
- *Environments*: columnas *License* (estado del producto base) y *Deleted on* (fin de la gracia), grupo *Licensing* en la
  ficha y la acción *Check licenses now*.
- *Organizations* (centro de administración): *External organization* y *Blocked*, que solo cambia el personal de la plataforma.

## Pruebas

- `LicensingTests`: estados, JSON del plano de control, periodo de gracia, permisos con licencia y asiento, claims y
  mensajes con código.
- `HubTests`: el latido con `FakeHubLicensing` del SDK y su tipo con el producto base, la traducción de estados, los
  asientos del token, las pertenencias del Hub, las reglas del tipo de un evento de uso y que el modo Hub arranca con solo
  `Hub:ProductKey` y la credencial aunque el Discovery no responda (casos de la guía del Hub). Solo se compilan con el Hub.
- `ArchitectureTests`: solo `DotFoundry.Hub` referencia el SDK, y solo el host referencia `DotFoundry.Hub`, con condición.
