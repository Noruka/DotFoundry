# Despliegue en Coolify y variables de entorno

[English](../deployment.md) · **Español**

El repositorio trae un `Dockerfile` (host web) y un `docker-compose.yml` (host web + PostgreSQL 18) que sirven tal cual en
Coolify. El host web escucha en HTTP en el puerto 8080; el proxy de Coolify pone el TLS y el dominio. Para montar una
instancia en un servidor propio sin Coolify (Docker Compose con Caddy, otro proxy o sin Docker), la guía es
[self-hosting.md](self-hosting.md); las variables de entorno de abajo valen para las dos.

## Pasos en Coolify

1. **Nuevo recurso → Docker Compose** sobre este repositorio de GitHub, rama `master`, archivo `docker-compose.yml`.
2. **Variables de entorno**: define `POSTGRES_PASSWORD` (la contraseña del usuario `dotfoundry` de PostgreSQL) y el primer administrador, `DOTFOUNDRY_ADMIN_EMAIL` y `DOTFOUNDRY_ADMIN_PASSWORD` (opcional `DOTFOUNDRY_ADMIN_NAME`). El compose se niega a arrancar sin ellas. El administrador se crea en el primer arranque si no existe un usuario con ese correo; después las variables se ignoran (puedes dejarlas).
3. **Dominio**: el de la instancia, por ejemplo `https://erp.example.com`. El compose lleva `SERVICE_FQDN_WEB_8080`, así que Coolify ofrece el campo de dominio del servicio `web` y enruta el tráfico al puerto 8080 del contenedor; si lo escribes a mano, ponlo con el puerto (`https://erp.example.com:8080`). El TLS lo pide Coolify a Let's Encrypt, así que el puerto 80 y el 443 del servidor tienen que llegar al proxy de Coolify.
4. **Deploy**. En el primer arranque el host crea en la base `dotfoundry` el plano de control (`dotfoundry_control`), la seguridad y las tablas de Hangfire, y además la base de datos del entorno por defecto, `dotfoundry_env_default_production`, con sus esquemas y tablas (`SchemaSynchronizer`); no hay migraciones que lanzar a mano. Cada entorno que se cree después desde la página *Environments* es otra base de datos en el mismo PostgreSQL (el usuario `dotfoundry` del contenedor es superusuario, así que puede crearlas); todas quedan en el volumen `dotfoundry-postgres`. Ver `docs/es/environments.md`.

El servicio `postgres` no publica ningún puerto: solo lo ve el host web por la red interna del compose. Sus datos quedan en el volumen `dotfoundry-postgres`, las claves de sesión y los certificados de tokens en `dotfoundry-keys` y los archivos (adjuntos y campos `[Media]`) en `dotfoundry-files`; Coolify conserva los tres entre despliegues.

## Variables de entorno

Lo único que hay que definir en Coolify (pegable en su *Developer mode*):

```
POSTGRES_PASSWORD=pon-aqui-una-contraseña-larga
DOTFOUNDRY_ADMIN_EMAIL=tu@correo.com
DOTFOUNDRY_ADMIN_PASSWORD=otra-contraseña-larga
DOTFOUNDRY_ADMIN_NAME=Administrator
```

El resto ya lo fijan `docker-compose.yml` y el `Dockerfile`; solo se ponen en Coolify para cambiar su valor:

| Variable | Valor en el compose | Para qué |
| --- | --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` | Entorno de ASP.NET Core |
| `ASPNETCORE_HTTPS_PORT` | `443` | Puerto público https al que redirigir una petición http |
| `ASPNETCORE_URLS` | `http://+:8080` | Donde escucha el contenedor (Dockerfile) |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` | Leer `X-Forwarded-*` del proxy (Dockerfile) |
| `ConnectionStrings__dotfoundry` | `Host=postgres;Port=5432;Database=dotfoundry;Username=${DOTFOUNDRY_DB_USER:-dotfoundry};Password=${POSTGRES_PASSWORD}` | Base de datos del plano de control (`dotfoundry_control`), de la seguridad (`dotfoundry_security`) y de Hangfire; los entornos son otras bases en el mismo servidor (`dotfoundry_env_*`), con esta misma cadena cambiando `Database` y el usuario por el rol propio del entorno |
| `DOTFOUNDRY_DB_USER` | `dotfoundry` | Usuario de PostgreSQL del host. Solo cambia en una instancia pasada con `deploy/postgres/move-to-app-user.sql` (`dotfoundry_app`); ver [Usuario de la base de datos](#usuario-de-la-base-de-datos) |
| `DOTFOUNDRY_KEYS_PATH` | `/app/keys` (volumen `dotfoundry-keys`) | Claves de Data Protection (cookies, antiforgery) y certificados de OpenIddict; sin volumen se perdían en cada despliegue y las sesiones caducaban |
| `DOTFOUNDRY_ADMIN_EMAIL`, `DOTFOUNDRY_ADMIN_PASSWORD`, `DOTFOUNDRY_ADMIN_NAME` | (los pones en Coolify) | Primer administrador (rol `Administrator`), ver `docs/es/security.md`. Con los modos `Hub` u `Oidc` basta el correo: se enlaza al entrar por el proveedor |
| `POSTGRES_USER` | `postgres` | Superusuario del contenedor de PostgreSQL, solo accesible desde dentro; `deploy/postgres/initdb` crea el usuario `dotfoundry` del host y su base cuando el volumen es nuevo |
| `DotFoundry__PublicUrl` | (el compose pone `SERVICE_URL_WEB`, la dirección del recurso en Coolify; no `SERVICE_URL_WEB_8080`, que lleva el puerto interno) | Dirección pública de la instancia (`https://erp.example.com`). Con ella toda petición se trata como llegada a esa dirección, diga lo que diga la cabecera `Host`: el emisor de los tokens, los enlaces de la API y las vueltas del inicio de sesión no se pueden falsear. Vacía (desarrollo), la de la petición. Mal escrita, el host no arranca (`DF0393`). Ver `docs/es/security.md`, «Dirección pública y proxies» |
| `DotFoundry__Proxy__KnownNetworks__0` (y `__1`…) | (sin valor: `127.0.0.0/8`, `::1/128`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7`) | Redes CIDR de las que se aceptan `X-Forwarded-For` y `X-Forwarded-Proto` (el proxy de Coolify o de Docker). Una petición de otra red no puede cambiar la IP del visitante ni el esquema |
| `DotFoundry__Api__RequestsPerMinute` | `600` | Peticiones por minuto a la API OData de cada cliente M2M (o de cada IP sin token). Al pasarse, 429 con `Retry-After` (`DF0387`) |
| `DOTFOUNDRY_ADMIN_SUBJECT` | (vacía) | Con los modos `Hub` u `Oidc`: el `sub` del primer administrador en el proveedor. Con él se enlaza por identificador y no por correo; sin él, el correo solo enlaza si el proveedor lo da por verificado (ver `docs/es/security.md`, «Personal y correo») |
| `DotFoundry__SnapshotRetentionDays`, `DotFoundry__EnvironmentMaxPoolSize` | `7`, `20` | Días que se guardan la base de un entorno borrado y la copia de producción previa a actualizar una extensión; conexiones como mucho por entorno cuando `ConnectionStrings__dotfoundry` no fija `Maximum Pool Size` (entornos activos × este número tiene que caber en el `max_connections` de PostgreSQL, 100 por defecto). Ver `docs/es/environments.md`, «Papelera y copias» |
| `DotFoundry__PublicPages__OpensPerMinute`, `DotFoundry__PublicPages__SubmissionsPerWindow`, `DotFoundry__PublicPages__SubmissionWindowMinutes` | `60`, `5`, `10` | Límites por dirección IP de las páginas públicas: aperturas por minuto y envíos de formulario por ventana (ver `docs/es/security.md`). En desarrollo, 50 envíos |
| `DotFoundry__Culture` | `en-US` | Idioma y región de quien no ha elegido los suyos en «My settings» y cuyo navegador no pide ningún idioma con traducción (`es-ES`, `en-GB`…; ver `docs/es/languages.md`) |
| `DotFoundry__Embedding__AllowedOrigins__0` (y `__1`…) | (ninguno: solo la propia aplicación) | Orígenes que pueden meter en un iframe las páginas incrustadas (`https://intranet.example.com`); van en `frame-ancestors`. Ver `docs/es/extensions.md`, «Páginas incrustadas» |
| `DotFoundry__Branding__AppName`, `DotFoundry__Branding__Subtitle`, `DotFoundry__Branding__Icon` | `DotFoundry`, «Platform» traducido, `anvil` | Nombre, línea bajo el nombre (vacía, no se pinta) e icono de Lucide de la cabecera, la pantalla de inicio de sesión y el título del navegador. El personal de la plataforma puede cambiarlos en la página *Branding* del Admin center. Ver `docs/es/ui.md`, «Tema y marca» |
| `DotFoundry__Branding__Favicon`, `DotFoundry__Branding__AppleTouchIcon`, `DotFoundry__Branding__IconBackground`, `DotFoundry__Branding__IconForeground` | vacío, vacío, `#b45000`, `#fcfaf7` | Icono de la pestaña: archivo propio (y el de iOS) o, vacíos, el icono de la marca dibujado con esos colores. Ver `docs/es/ui.md`, «Tema y marca» |
| `DotFoundry__TimeZone` | (sin valor: UTC) | Zona horaria IANA (`Europe/Madrid`) con la que se cortan días, semanas y meses de los gráficos por periodo cuando ni el usuario (*My settings* o su navegador) ni el entorno (ficha del entorno) tienen una; ver `docs/es/extensions.md`, «Zona horaria». La imagen tiene la base de zonas de .NET (ICU) |
| `Storage__Provider` | `Local` | Dónde van los archivos: `Local` (carpeta `Storage__LocalPath`, volumen `dotfoundry-files` en `/app/files`) o `S3` (un servicio compatible con S3). Ver «Archivos» abajo |
| `Storage__S3__ServiceUrl`, `Storage__S3__Region`, `Storage__S3__Bucket`, `Storage__S3__AccessKey`, `Storage__S3__SecretKey` | (vacías; región `us-east-1`) | El servicio S3 con `Storage__Provider=S3`. Sin `ServiceUrl`, AWS por la región |
| `Storage__S3__ForcePathStyle`, `Storage__S3__Prefix`, `Storage__S3__PresignedDownloads`, `Storage__S3__DownloadLinkMinutes` | `true`, vacío, `true`, `5` | Direcciones `servicio/bucket` (MinIO y la mayoría de compatibles), prefijo común en el bucket, descarga por enlace firmado y su duración |
| `Storage__MaxFileSize`, `Storage__OrphanGraceHours` | `52428800` (50 MB), `24` | Tamaño máximo de una subida; horas que la limpieza diaria respeta un archivo sin referenciar |
| `DotFoundry__Api__Webhooks__AllowPrivateNetworks` | (sin valor: `false`) | `true` deja que una suscripción de la API avise a una dirección privada o de la propia máquina (un ERP en la red interna). Por defecto se rechazan para que un cliente no use la plataforma contra la red interna (ver `docs/es/security.md`) |
| `DotFoundry__Data__LockTimeout` | `00:00:10` | Cuánto espera una transacción a que otra suelte una fila bloqueada; después, el usuario ve que otra sesión está cambiando el registro |
| `DotFoundry__Outbound__Timeout`, `__MaxResponseBytes` | `00:00:30`, `10485760` | Llamadas salientes de las extensiones (`IOutboundHttp`, ver `docs/es/security.md`): tiempo máximo y tamaño máximo de la respuesta |
| `DotFoundry__Email__Interval`, `__BatchSize`, `__MaxAttachmentBytes`, `__StuckAfter`, `__Timeout` | `00:01:00`, `50`, `26214400`, `00:10:00`, `00:01:00` | Envío del correo saliente (ver `docs/es/email.md`): cada cuánto mira la bandeja, correos por pasada, tamaño máximo de los adjuntos, cuándo vuelve a la cola un envío colgado y espera de cada conexión; `__GraphLogin`/`__GraphApi` para otra nube de Microsoft |
| `DotFoundry__JobQueue__Interval`, `__BatchSize`, `__LogRetentionDays`, `__StuckGrace` | `00:01:00`, `50`, `30`, `00:05:00` | Cola de trabajos (ver `docs/es/job-queue.md`): cada cuánto la mira el despachador, entradas por pasada, días del registro y margen antes de dar por caída una entrada en proceso |
| `DotFoundry__Outbound__AllowPrivateNetworks` | (sin valor: `false`) | `true` deja que una extensión llame a una dirección privada o de la propia máquina; como en los webhooks, decisión del operador |
| `DotFoundry__Extensions__Unrestricted` | (sin valor: `false`) | `true` deja que los paquetes usen API fuera de la lista blanca de las extensiones (archivos, reflexión…): los hallazgos pasan a avisos y el host registra `DF0412`. Las partes internas de la plataforma siguen cerradas (ver `docs/es/security.md`) |
| `DotFoundry__Extensions__AllowedApis__0`, `__1`… | (ninguna) | Entradas extra de la lista blanca: `namespace:…`, `type:…` o `member:Tipo.Miembro`; una que no se puede leer detiene el host (`DF0411`) |
| `DotFoundry__Extensions__RegexTimeout` | `00:00:02` | Tiempo máximo por defecto de las expresiones regulares que no tienen uno propio |
| `DotFoundry__Api__Webhooks__AllowHttp` | (sin valor: `false`; `true` en desarrollo) | Admitir receptores `http://` además de `https://` |
| `DotFoundry__Api__Webhooks__Interval`, `__Lifetime`, `__DisableAfter` | `00:00:30`, `3.00:00:00`, `1.12:00:00` | Cada cuánto se envían los avisos, cuánto dura una suscripción sin renovar y tras cuánto tiempo fallando se desactiva |
| `DotFoundry__Api__Webhooks__HandshakeTimeout`, `__NotificationTimeout`, `__MaxChanges`, `__Parallelism` | `00:00:05`, `00:00:10`, `1000`, `4` | Espera del *handshake* y de cada aviso, cambios por aviso antes de mandar un `collection`, avisos a la vez por entorno |
| `DotFoundry__PackageFeeds__AllowPrivateNetworks`, `__AllowHttp` | (sin valor: `false`; `true` en desarrollo) | Admitir galerías de extensiones en redes privadas o `http://`. `AllowPrivateNetworks` hace falta también si la salida a Internet pasa por un proxy interno. Las galerías se dan de alta en `/admin/package-feeds`, no aquí; ver `docs/es/galleries.md` |
| `DotFoundry__PackageFeeds__CacheLifetime`, `__MaxSearchResults`, `__Timeout`, `__UpdateCheckHourUtc` | `00:10:00`, `300`, `00:00:30`, `5` | Memoria de lo leído de una galería, resultados de búsqueda que se examinan, espera de cada respuesta y hora UTC de la comprobación diaria de actualizaciones |
| `DotFoundry__SymbolFeed__Enabled`, `__PlatformPackagesAddress` | `true`, `https://api.nuget.org/v3-flatcontainer/` | El feed de símbolos de cada entorno (`/{organización}/{entorno}/_feed`) y de dónde se descargan los paquetes de la plataforma que lista; ver `docs/debugging.md` |
| `DotFoundry__Debugging__Enabled`, `__MaxSessionMinutes`, `__MaxSessionsPerEnvironment`, `__DebugModeHours`, `__SnapshotRetentionDays` | `true`, `30`, `5`, `24`, `7` | Sesiones de depuración: si se pueden abrir (y se instrumentan los paquetes), su duración y cuántas por entorno, cuánto dura el modo depuración de un entorno de producción y cuánto se guardan las instantáneas. Los límites de la grabación (`__MaxEvents`, `__MaxSnapshotBytes`, `__ValueDepth`, `__ValueItems`, `__ValueTextLength`) en `docs/debugging.md` |
| `DotFoundry__Identity__Mode` | (sin valor: `Local`) | `Hub` inicia sesión en Dynasoft Hub y comprueba con él las licencias de las extensiones; `Oidc` inicia sesión en cualquier proveedor OpenID Connect (Entra ID, Google, Keycloak…); `Local`, todo en la plataforma. Ver `docs/es/licensing.md` y `docs/es/security.md` |
| `DotFoundry__Identity__Oidc__Authority`, `DotFoundry__Identity__Oidc__ClientId` | (vacías) | Con el modo `Oidc`: el emisor del proveedor (`https://…`) y el client id de la aplicación web. Sin ellas el host no arranca (`DF0360`). En el proveedor, la vuelta es `https://<dominio>/signin-oidc` y la salida `https://<dominio>/signout-callback-oidc` |
| `DotFoundry__Identity__Oidc__ClientSecret` | (vacía) | Con el modo `Oidc`: el secreto de la aplicación web, como variable secreta de Coolify. Vacía, cliente público con PKCE |
| `DotFoundry__Identity__Oidc__DisplayName`, `__NewUsers`, `__AllowedEmailDomains__0`, `__TrustEmail`, `__SignOutAtProvider`, `__Scopes__0`, `__Claims__Subject`, `__Claims__Email`, `__Claims__Name`, `__Claims__Organizations` | `Single sign-on`, `Existing`, (todos), `false`, `true`, `openid profile email`, `sub`, `email`, `name`, (vacío) | Con el modo `Oidc`: nombre del proveedor en pantalla, quién entra la primera vez, dominios permitidos, correo verificado sin `email_verified`, salir también del proveedor, ámbitos, claims que se leen y el de las organizaciones. Ver `docs/es/security.md`, «Identidad externa: cualquier proveedor OpenID Connect» |
| `DotFoundry__Licensing__BaseProduct`, `__GraceDays`, `__SeatsFeature`, `__CheckHourUtc` | vacío, `30`, `seats-required`, `4` | Producto base de la plataforma, días de gracia sin licencia base antes de borrar el entorno, funcionalidad de los planes por asiento y hora UTC del latido diario |
| `Hub__ProductKey` | (sin valor: `DotFoundry__Licensing__BaseProduct` o `dotfoundry`) | Con el modo `Hub`: la clave del producto base en el catálogo del Hub. Es lo único que no es secreto: el SDK encuentra el Hub, su autoridad y su proyecto en el Discovery (no se configuran `Hub__HubUrl`, `Hub__Authority` ni `Hub__ProjectId`, que solo sirven para apuntar a un Hub local) |
| `Hub__Credential__ClientId`, `Hub__Credential__ClientSecret` | (vacías) | Con el modo `Hub`: la cuenta de servicio del producto base (rol `product-service`). El secreto, como variable secreta de Coolify |
| `Hub__Webhooks__Secret` | (vacía) | Con el modo `Hub`: el secreto de la firma de los avisos (`/hub/webhooks`). Variable secreta |
| `DotFoundry__Hub__ClientSecret`, `DotFoundry__Hub__WebApplication` | (vacía), `DotFoundry Web` | Con el modo `Hub`: el secreto de la aplicación web dada de alta a mano en el Hub (variable secreta) y su nombre; el client id lo pide la plataforma al Hub por ese nombre |
| `DotFoundry__Hosting__Provider`, `__NewEnvironments`, `__IdleMinutes`, `__Docker__*` | `None`, `InProcess`, `30` | Contenedor por entorno opcional (`deploy/docker-compose.containers.yml` las pone junto con un proxy del socket de Docker). Ver [hosting.md](hosting.md) |
| `DotFoundry__Quotas__Enabled`, `__DefaultPlan`, `__GraceDays`, `__MeasureEveryMinutes` | `false`, vacío, `7`, `60` | Cuotas por organización opcionales: planes en el centro de administración, número de entornos, almacenamiento, niveles y peticiones por minuto. Ver [quotas.md](quotas.md) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | (sin valor) | Opcional: colector OpenTelemetry para trazas y métricas |
| `SERVICE_FQDN_WEB_8080` | (la rellena Coolify) | Dominio del servicio `web` (`erp.example.com`). Fuera de Coolify no hace nada |
| `DOTFOUNDRY_HUB` | `true` | Argumento de construcción de la imagen: `false` compila el host sin la integración opcional con Dynasoft Hub (`-p:DotFoundryHub=false`). Con `true` no hace nada mientras el modo de identidad no sea `Hub` |
| `DOTFOUNDRY_DOMAIN` | (solo con `deploy/docker-compose.caddy.yml`) | Dominio que sirve Caddy con su certificado; fija también `DotFoundry__PublicUrl`. Ver [self-hosting.md](self-hosting.md) |

## Usuario de la base de datos

El host se conecta a PostgreSQL con un usuario **sin permisos de superusuario**, para que el rol de cada entorno se
respete ([seguridad](security.md#aislamiento-de-los-entornos)). Necesita `CREATEDB` y `CREATEROLE`.

- **Volumen nuevo**: `deploy/postgres/initdb/10-dotfoundry-user.sh` (montado en `/docker-entrypoint-initdb.d`) se
  ejecuta una vez. Crea el usuario `dotfoundry` (`NOSUPERUSER CREATEDB CREATEROLE`, contraseña `POSTGRES_PASSWORD`) y su
  base `dotfoundry`, quita `CONNECT` a `PUBLIC` y deja al superusuario `postgres` sin contraseña: solo se puede usar
  desde dentro del contenedor (`docker exec … psql -U postgres`). En Coolify la ruta relativa del montaje se resuelve
  desde el directorio base del repositorio.
- **Instancia creada antes del 08/12/2026** (compose con `POSTGRES_USER=dotfoundry`, que hacía del usuario del host el
  superusuario del clúster; el centro de administración muestra `DF0125`). El primer arranque con esta versión ya da a
  cada entorno su rol; después, una vez (decisión D4):
  1. Haz una copia de las bases.
  2. Desde el servidor: `docker exec -i <contenedor de postgres> sh -c 'psql -U dotfoundry -d dotfoundry -v app_password="$POSTGRES_PASSWORD"' < deploy/postgres/move-to-app-user.sql`.
     Crea `dotfoundry_app` (`NOSUPERUSER CREATEDB CREATEROLE`, misma contraseña), le pasa la base del plano de control y
     lo que era del usuario antiguo, lo hace miembro de todos los roles de entorno y quita la contraseña del superusuario
     antiguo.
  3. Pon `DOTFOUNDRY_DB_USER=dotfoundry_app` en el recurso y vuelve a desplegar. El aviso `DF0125` desaparece.

  Las copias con `pg_dumpall` usan entonces el superusuario antiguo desde dentro del contenedor (`-U dotfoundry`).

## Qué cambia respecto al entorno de desarrollo

- La cadena de conexión llega por la variable `ConnectionStrings__dotfoundry` (el compose ya la compone con el usuario `dotfoundry`, o `DOTFOUNDRY_DB_USER`, y la base `dotfoundry`); en desarrollo la pone Aspire o `appsettings.Development.json`.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (en el Dockerfile) hace que la app lea `X-Forwarded-Proto` y `X-Forwarded-For` del proxy de Coolify, de modo que la redirección a HTTPS y HSTS funcionan detrás de él, y los límites de las páginas públicas y de la API cuentan por la IP del visitante y no por la del proxy. Solo se aceptan de las redes de `DotFoundry__Proxy__KnownNetworks` (por defecto, la máquina y las redes privadas, nunca Internet).
- El inicio de sesión es OpenID Connect contra el propio host (ver `docs/es/security.md`): el emisor de los tokens y las direcciones de vuelta salen de `DotFoundry__PublicUrl` (el compose la rellena con la dirección del recurso de Coolify); sin ella, del `Host` y de `X-Forwarded-Proto` de la petición, y un `Host` falso cambiaría el emisor. Define siempre la dirección pública en producción. El canje del código va del host a sí mismo por la dirección local de Kestrel (`http://+:8080` en la imagen), sin salir al proxy; no hace falta abrir nada más.
- Las direcciones de la app llevan el cliente y el entorno (`https://erp.example.com/default/production/customers`); el dominio raíz redirige al último entorno usado. El proxy no necesita reglas propias: todo lo sirve el mismo host.
- Los webhooks de la API: en desarrollo (`appsettings.Development.json`) se admiten receptores `http://` y en la propia máquina (`AllowPrivateNetworks`), y los avisos salen cada 5 segundos; en producción, solo `https://` públicos y cada 30 segundos, salvo que se cambien las variables `DotFoundry__Api__Webhooks__*`.
- `/alive` responde siempre (comprobación de vida sin tocar la base de datos). `/health` existe en todos los entornos y solo devuelve el estado (`Healthy`, `Degraded`, `Unhealthy`), sin detalles: comprueba la base del plano de control y queda en `Degraded` si algún entorno activo no se pudo cargar (el motivo está en el centro de administración, *Environments*).
- Toda respuesta lleva las cabeceras de seguridad (política de contenido, `X-Content-Type-Options`, `Referrer-Policy`…; ver `docs/es/security.md`, «Cabeceras de seguridad»). Si el proxy añade las suyas, que no las dupliquen con valores distintos.
- La instancia es **una sola réplica**: los límites por IP, los bloqueos de los jobs y la memoria de las galerías viven en el proceso. No escales el servicio `web` a varias réplicas (ver `docs/es/security.md`, «Límites de una sola instancia»).
- Toda la aplicación exige sesión (`/account/login`); el panel de Hangfire (`/jobs`, «Open dashboard» en «Platform background jobs») exige además el rol `Administrator` y fuera de desarrollo es de solo lectura (se ven colas y trabajos, no se reencolan ni se borran). Antes solo admitía peticiones locales, y detrás del proxy de Coolify ninguna lo es: devolvía 401 y la pestaña quedaba en blanco.
- Los informes en segundo plano corren en el mismo servidor de Hangfire (cola `reports`) y guardan su archivo en el almacenamiento de la plataforma (disco o S3, como los adjuntos). La fuente de los PDF (Inter) va dentro del ensamblado `DotFoundry.Reporting`: la imagen no necesita fuentes instaladas. No hay variables nuevas.
- Los datos de seguridad (usuarios, roles, conjuntos de permisos, clientes de OpenIddict) van en el esquema `dotfoundry_security` de la misma base; sus migraciones se aplican solas al arrancar.

## Copias de seguridad

- **PostgreSQL**: haz un `pg_dump` (o `pg_dumpall`, que incluye todas las bases de los entornos) programado, por ejemplo con
  las copias de bases de datos de Coolify, y guárdalo fuera del servidor. Junto con él, el volumen `dotfoundry-files` (si
  los archivos van en disco) y `dotfoundry-keys` (sin las claves, los campos `[Secret]` y los secretos de las galerías no
  se pueden descifrar).
- **Papelera de entornos**: borrar un entorno no borra su base; la renombra como papelera y la conserva
  `DotFoundry__SnapshotRetentionDays` días (7). Ver `docs/es/environments.md`, «Papelera y copias».
- **Antes de actualizar una extensión en producción** la plataforma copia la base del entorno (misma retención). La copia
  ocupa lo mismo que la base: deja sitio en el disco de PostgreSQL.

## Archivos: disco local o S3

Los adjuntos y los campos `[Media]` (ver [extensions.md](extensions.md#archivos-adjuntos-y-campos-media)) guardan sus
bytes fuera de PostgreSQL, en un almacén único para toda la plataforma con un prefijo por entorno
(`env/<base de datos del entorno>/files/<id>`):

- **Local** (por defecto): la carpeta `/app/files` del contenedor, en el volumen `dotfoundry-files`. Vale para un solo
  servidor; hay que incluir el volumen en las copias de seguridad junto con `dotfoundry-postgres`.
- **S3**: cualquier servicio compatible (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi). En Coolify:
  `Storage__Provider=S3`, `Storage__S3__ServiceUrl` (por ejemplo `https://s3.eu-west-1.amazonaws.com` o la URL pública de
  un MinIO creado como otro recurso de Coolify), `Storage__S3__Bucket` (ya creado), `Storage__S3__AccessKey` y
  `Storage__S3__SecretKey`. La descarga redirige al navegador a un enlace firmado de `DownloadLinkMinutes` minutos, así
  que la URL del servicio tiene que ser accesible desde fuera; si solo lo es desde la red interna (un MinIO del mismo
  compose sin dominio), pon `Storage__S3__PresignedDownloads=false` y la aplicación enviará el contenido.

Copiar un entorno desde la página *Environments* copia también su prefijo (en S3, con `CopyObject` en el propio servicio) y borrarlo lo
vacía. Una limpieza diaria (job recurrente de Hangfire `dotfoundry:storage-cleanup`, 03:00 UTC) borra los objetos sin fila y
los archivos que ya no referencia ninguna fila. Cambiar de `Local` a `S3` no mueve los archivos existentes: hay que
copiarlos al bucket con la misma clave (por ejemplo con `mc mirror /app/files <alias>/<bucket>`).

## Entornos en su propio contenedor en Coolify

Opcional ([hosting.md](hosting.md)). Coolify lee un solo archivo compose: copia el servicio `docker-proxy` y las variables
de `web` de `deploy/docker-compose.containers.yml` en el compose del recurso (o apunta el recurso a un archivo que tenga
ambos) y vuelve a desplegar. Los contenedores `dotfoundry-env-*` se unen a la red del recurso pero Coolify no los
gestiona: se recrean solos cuando un despliegue trae una imagen nueva, y si borras el recurso hay que eliminarlos a mano
(`docker rm -f $(docker ps -aq --filter label=dotfoundry.environment)`).

## Construir la imagen a mano

```bash
docker compose build
POSTGRES_PASSWORD=cambiame docker compose up
```

La imagen se construye con `dotnet publish src/DotFoundry.Host.Web -c Release`; solo entra en ella el host web, sin extensiones. Las extensiones (las de [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) o las creadas con la plantilla) se suben ya desplegado desde la página *Extensions* (Ctrl+K) o se instalan desde una galería NuGet ([galleries.md](galleries.md)). Con `docker compose up` a secas el host no publica ningún puerto: en un servidor propio usa el compose de Caddy o un `docker-compose.override.yml` (ver [self-hosting.md](self-hosting.md)).
