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
| `ConnectionStrings__dotfoundry` | `Host=postgres;Port=5432;Database=dotfoundry;Username=dotfoundry;Password=${POSTGRES_PASSWORD}` | Base de datos del plano de control (`dotfoundry_control`), de la seguridad (`dotfoundry_security`) y de Hangfire; los entornos son otras bases en el mismo servidor (`dotfoundry_env_*`), con esta misma cadena cambiando `Database` y el usuario por el rol propio del entorno; el host se conecta como `dotfoundry_app` ([Usuario de la base de datos](#usuario-de-la-base-de-datos)) |
| `DOTFOUNDRY_KEYS_PATH` | `/app/keys` (volumen `dotfoundry-keys`) | Claves de Data Protection (cookies, antiforgery) y certificados de OpenIddict; sin volumen se perdían en cada despliegue y las sesiones caducaban |
| `DOTFOUNDRY_ADMIN_EMAIL`, `DOTFOUNDRY_ADMIN_PASSWORD`, `DOTFOUNDRY_ADMIN_NAME` | (los pones en Coolify) | Primer administrador (rol `Administrator`), ver `docs/es/security.md`. Con el modo `Oidc` basta el correo: se enlaza al entrar por el proveedor |
| `POSTGRES_DB`, `POSTGRES_USER` | `dotfoundry`, `dotfoundry` | Base y superusuario que crea el contenedor de PostgreSQL; el host se pasa a `dotfoundry_app` al arrancar |
| `DotFoundry__PublicUrl` | (el compose pone `SERVICE_URL_WEB`, la dirección del recurso en Coolify; no `SERVICE_URL_WEB_8080`, que lleva el puerto interno) | Dirección pública de la instancia (`https://erp.example.com`). Con ella toda petición se trata como llegada a esa dirección, diga lo que diga la cabecera `Host`: el emisor de los tokens, los enlaces de la API y las vueltas del inicio de sesión no se pueden falsear. Vacía (desarrollo), la de la petición. Mal escrita, el host no arranca (`DF0393`). Ver `docs/es/security.md`, «Dirección pública y proxies» |
| `DotFoundry__Proxy__KnownNetworks__0` (y `__1`…) | (sin valor: `127.0.0.0/8`, `::1/128`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7`) | Redes CIDR de las que se aceptan `X-Forwarded-For` y `X-Forwarded-Proto` (el proxy de Coolify o de Docker). Una petición de otra red no puede cambiar la IP del visitante ni el esquema. En producción el registro avisa (`DF0636`) hasta que se pone la red del propio proxy |
| `DotFoundry__Api__RequestsPerMinute` | `600` | Peticiones por minuto a la API OData de cada cliente M2M (o de cada IP sin token). Al pasarse, 429 con `Retry-After` (`DF0387`) |
| `DotFoundry__Api__IdempotencyHours` | `24` | Horas que se guardan una `Idempotency-Key` de la API y su respuesta para contestar una petición repetida ([Páginas API](sdk/api-pages.md#base-de-datos-ocupada-y-peticiones-repetidas)) |
| `DOTFOUNDRY_ADMIN_SUBJECT` | (vacía) | Con el modo `Oidc`: el `sub` del primer administrador en el proveedor. Con él se enlaza por identificador y no por correo; sin él, el correo solo enlaza si el proveedor lo da por verificado (ver `docs/es/security.md`, «Personal y correo») |
| `DotFoundry__Notifications__RetentionDays` | `90` | Días que se guardan los mensajes de las bandejas de los usuarios; `0` los guarda todos (trabajo recurrente `dotfoundry:notification-retention`, 2:00 UTC; [Notificaciones](sdk/notifications.md#notificaciones-de-usuario-inotifications)) |
| `DotFoundry__SnapshotRetentionDays`, `DotFoundry__EnvironmentMaxPoolSize` | `7`, `20` | Días que se guardan la base de un entorno borrado y la copia de producción previa a actualizar una extensión; conexiones como mucho por entorno cuando `ConnectionStrings__dotfoundry` no fija `Maximum Pool Size` (entornos activos × este número tiene que caber en el `max_connections` de PostgreSQL, 100 por defecto). Ver `docs/es/environments.md`, «Papelera y copias» |
| `DotFoundry__PublicPages__OpensPerMinute`, `DotFoundry__PublicPages__SubmissionsPerWindow`, `DotFoundry__PublicPages__SubmissionWindowMinutes` | `60`, `5`, `10` | Límites por dirección IP de las páginas públicas: aperturas por minuto y envíos de formulario por ventana (ver `docs/es/security.md`). En desarrollo, 50 envíos |
| `DotFoundry__Culture` | `en-US` | Idioma y región de quien no ha elegido los suyos en «My settings» y cuyo navegador no pide ningún idioma con traducción (`es-ES`, `en-GB`…; ver `docs/es/languages.md`) |
| `DotFoundry__Embedding__AllowedOrigins__0` (y `__1`…) | (ninguno: solo la propia aplicación) | Orígenes que pueden meter en un iframe las páginas incrustadas (`https://intranet.example.com`); van en `frame-ancestors`. Ver [Páginas incrustadas](sdk/public-embedded-pages.md#páginas-incrustadas) |
| `DotFoundry__Branding__AppName`, `DotFoundry__Branding__Subtitle`, `DotFoundry__Branding__Icon` | `DotFoundry`, «Platform» traducido, `anvil` | Nombre, línea bajo el nombre (vacía, no se pinta) e icono de Lucide de la cabecera, la pantalla de inicio de sesión y el título del navegador. El personal de la plataforma puede cambiarlos en la página *Branding* del Admin center. Ver `docs/es/ui.md`, «Tema y marca» |
| `DotFoundry__Branding__Favicon`, `DotFoundry__Branding__AppleTouchIcon`, `DotFoundry__Branding__IconBackground`, `DotFoundry__Branding__IconForeground` | vacío, vacío, `#ad4a00`, `#fcfaf7` | Icono de la pestaña: archivo propio (y el de iOS) o, vacíos, el icono de la marca dibujado con esos colores. Ver `docs/es/ui.md`, «Tema y marca» |
| `DotFoundry__TimeZone` | (sin valor: UTC) | Zona horaria IANA (`Europe/Madrid`) con la que se cortan días, semanas y meses de los gráficos por periodo cuando ni el usuario (*My settings* o su navegador) ni el entorno (ficha del entorno) tienen una; ver [Zona horaria](sdk/role-centers.md#zona-horaria). La imagen tiene la base de zonas de .NET (ICU) |
| `Storage__Provider`, `Storage__LocalPath`, `Storage__S3__*`, `Storage__MaxFileSize`, `Storage__OrphanGraceHours` | (ninguno) | **Obsoletas**: el almacenamiento de ficheros se configura en el centro de administración (página *Almacenamiento de ficheros*). Si existen en el primer arranque tras actualizar, se copian allí una vez, con un aviso en el log, y después se ignoran. Ver «Archivos» abajo |
| `DotFoundry__Api__Webhooks__AllowPrivateNetworks` | (sin valor: `false`) | `true` deja que una suscripción de la API avise a una dirección privada o de la propia máquina (un ERP en la red interna). Por defecto se rechazan para que un cliente no use la plataforma contra la red interna (ver `docs/es/security.md`) |
| `DotFoundry__Data__LockTimeout` | `00:00:10` | Cuánto espera una transacción a que otra suelte una fila bloqueada; después, el usuario ve que otra sesión está cambiando el registro |
| `DotFoundry__JobQueue__TransientRetries` | `2` | Veces que se repite la ejecución de un job tras un bloqueo agotado, un interbloqueo o un fallo de serialización, pasados 1 y 5 segundos; 0 lo desactiva ([cola de trabajos](job-queue.md#intentos-tiempo-máximo-y-categorías)) |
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
| `DotFoundry__PackageFeeds__AllowPrivateNetworks`, `__AllowHttp` | (sin valor: `false`; `true` en desarrollo) | Admitir galerías de extensiones en redes privadas o `http://`. `AllowPrivateNetworks` es también la única forma de que las galerías usen un proxy de salida (`HTTPS_PROXY`); las llamadas de las extensiones y los webhooks nunca lo usan. Las galerías se dan de alta en `/admin/package-feeds`, no aquí; ver `docs/es/galleries.md` |
| `DotFoundry__PackageFeeds__CacheLifetime`, `__MaxSearchResults`, `__Timeout`, `__UpdateCheckHourUtc` | `00:10:00`, `300`, `00:00:30`, `5` | Memoria de lo leído de una galería, resultados de búsqueda que se examinan, espera de cada respuesta y hora UTC de la comprobación diaria de actualizaciones |
| `DotFoundry__SymbolFeed__Enabled`, `__PlatformPackagesAddress` | `true`, `https://api.nuget.org/v3-flatcontainer/` | El feed de símbolos de cada entorno (`/{organización}/{entorno}/_feed`) y de dónde se descargan los paquetes de la plataforma que lista; ver `docs/debugging.md` |
| `DotFoundry__Debugging__Enabled`, `__MaxSessionMinutes`, `__MaxSessionsPerEnvironment`, `__DebugModeHours`, `__SnapshotRetentionDays` | `true`, `30`, `5`, `24`, `7` | Sesiones de depuración: si se pueden abrir (y se instrumentan los paquetes), su duración y cuántas por entorno, cuánto dura el modo depuración de un entorno de producción y cuánto se guardan las instantáneas. Los límites de la grabación (`__MaxEvents`, `__MaxSnapshotBytes`, `__ValueDepth`, `__ValueItems`, `__ValueTextLength`) en `docs/debugging.md` |
| `DotFoundry__Identity__Mode` | (sin valor: `Local`) | `Oidc` inicia sesión en cualquier proveedor OpenID Connect (Entra ID, Google, Keycloak…); `Local`, todo en la plataforma. Ver `docs/es/security.md` |
| `DotFoundry__Identity__Oidc__Authority`, `DotFoundry__Identity__Oidc__ClientId` | (vacías) | Con el modo `Oidc`: el emisor del proveedor (`https://…`) y el client id de la aplicación web. Sin ellas el host no arranca (`DF0360`). En el proveedor, la vuelta es `https://<dominio>/signin-oidc` y la salida `https://<dominio>/signout-callback-oidc` |
| `DotFoundry__Identity__Oidc__ClientSecret` | (vacía) | Con el modo `Oidc`: el secreto de la aplicación web, como variable secreta de Coolify. Vacía, cliente público con PKCE |
| `DotFoundry__Identity__Oidc__DisplayName`, `__NewUsers`, `__AllowedEmailDomains__0`, `__TrustEmail`, `__SignOutAtProvider`, `__Scopes__0`, `__Claims__Subject`, `__Claims__Email`, `__Claims__Name`, `__Claims__Organizations` | `Single sign-on`, `Existing`, (todos), `false`, `true`, `openid profile email`, `sub`, `email`, `name`, (vacío) | Con el modo `Oidc`: nombre del proveedor en pantalla, quién entra la primera vez, dominios permitidos, correo verificado sin `email_verified`, salir también del proveedor, ámbitos, claims que se leen y el de las organizaciones. Ver `docs/es/security.md`, «Identidad externa: cualquier proveedor OpenID Connect» |
| `DotFoundry__Hosting__Provider`, `__NewEnvironments`, `__IdleMinutes`, `__Docker__*` | `None`, `InProcess`, `30` | Contenedor por entorno opcional (`deploy/docker-compose.containers.yml` las pone junto con un proxy del socket de Docker). Ver [hosting.md](hosting.md) |
| `DotFoundry__Quotas__Enabled`, `__DefaultPlan`, `__GraceDays`, `__MeasureEveryMinutes` | `false`, vacío, `7`, `60` | Cuotas por organización opcionales: planes en el centro de administración, número de entornos, almacenamiento, niveles y peticiones por minuto. Ver [quotas.md](quotas.md) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | (sin valor) | Opcional: colector OpenTelemetry para trazas, métricas y logs, incluida la telemetría de las extensiones ([Telemetría](telemetry.md)) |
| `DotFoundry__Telemetry__LongRunningAction`, `__LongRunningQuery`, `__RecentEvents` | `00:00:10`, `00:00:02`, `50` | Umbrales de las señales de acción lenta (`DFT0001`) y comando de base de datos lento (`DFT0004`), y cuántos eventos enviados a cada publicador muestra el Admin center ([Telemetría](telemetry.md#adónde-van-los-eventos)) |
| `SERVICE_FQDN_WEB_8080` | (la rellena Coolify) | Dominio del servicio `web` (`erp.example.com`). Fuera de Coolify no hace nada |
| `DOTFOUNDRY_DOMAIN` | (solo con `deploy/docker-compose.caddy.yml`) | Dominio que sirve Caddy con su certificado; fija también `DotFoundry__PublicUrl`. Ver [self-hosting.md](self-hosting.md) |

## Usuario de la base de datos

El usuario `dotfoundry` del compose es el superusuario de la imagen de PostgreSQL, y un superusuario se saltaría el rol
de cada entorno ([seguridad](security.md#aislamiento-de-los-entornos)). El host nunca trabaja con él: en cada arranque
se pasa a su propio rol `dotfoundry_app` (sin permisos de superusuario, con `CREATEDB` y `CREATEROLE`, una contraseña
derivada de `POSTGRES_PASSWORD` que no la revela), le da el plano de control y las bases de los entornos y a partir de ahí se conecta con él. Una
instancia nueva y una creada antes de este cambio se comportan igual, sin variables ni comandos que añadir. Las copias
con `pg_dumpall` siguen usando el superusuario desde dentro del contenedor (`-U dotfoundry`). Si el paso falla, el host
arranca igualmente y el centro de administración muestra `DF0125` con el motivo.

## Qué cambia respecto al entorno de desarrollo

- La cadena de conexión llega por la variable `ConnectionStrings__dotfoundry` (el compose ya la compone con el usuario `dotfoundry` y la base `dotfoundry`); en desarrollo la pone Aspire o `appsettings.Development.json`.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (en el Dockerfile) hace que la app lea `X-Forwarded-Proto` y `X-Forwarded-For` del proxy de Coolify, de modo que la redirección a HTTPS y HSTS funcionan detrás de él, y los límites de las páginas públicas y de la API cuentan por la IP del visitante y no por la del proxy. Solo se aceptan de las redes de `DotFoundry__Proxy__KnownNetworks` (por defecto, la máquina y las redes privadas, nunca Internet).
- El inicio de sesión es OpenID Connect contra el propio host (ver `docs/es/security.md`): el emisor de los tokens y las direcciones de vuelta salen de `DotFoundry__PublicUrl` (el compose la rellena con la dirección del recurso de Coolify); sin ella, del `Host` y de `X-Forwarded-Proto` de la petición, y un `Host` falso cambiaría el emisor. Define siempre la dirección pública en producción. El canje del código va del host a sí mismo por la dirección local de Kestrel (`http://+:8080` en la imagen), sin salir al proxy; no hace falta abrir nada más.
- Las direcciones de la app llevan el cliente y el entorno (`https://erp.example.com/default/production/customers`); el dominio raíz redirige al último entorno usado. El proxy no necesita reglas propias: todo lo sirve el mismo host.
- Los webhooks de la API: en desarrollo (`appsettings.Development.json`) se admiten receptores `http://` y en la propia máquina (`AllowPrivateNetworks`), y los avisos salen cada 5 segundos; en producción, solo `https://` públicos y cada 30 segundos, salvo que se cambien las variables `DotFoundry__Api__Webhooks__*`.
- `/alive` responde siempre (comprobación de vida sin tocar la base de datos). `/health` existe en todos los entornos y solo devuelve el estado (`Healthy`, `Degraded`, `Unhealthy`), sin detalles: comprueba la base del plano de control y queda en `Degraded` si algún entorno activo no se pudo cargar (el motivo está en el centro de administración, *Environments*).
- Toda respuesta lleva las cabeceras de seguridad (política de contenido, `X-Content-Type-Options`, `Referrer-Policy`…; ver `docs/es/security.md`, «Cabeceras de seguridad»). Si el proxy añade las suyas, que no las dupliquen con valores distintos.
- La instancia es **una sola réplica**: los límites por IP, los bloqueos de los jobs y la memoria de las galerías viven en el proceso. No escales el servicio `web` a varias réplicas (ver `docs/es/security.md`, «Límites de una sola instancia»).
- Toda la aplicación exige sesión (`/account/login`); el panel de Hangfire (`/jobs`, «Open dashboard» en «Platform background jobs») exige además el rol `Administrator` y fuera de desarrollo es de solo lectura (se ven colas y trabajos, no se reencolan ni se borran). Antes solo admitía peticiones locales, y detrás del proxy de Coolify ninguna lo es: devolvía 401 y la pestaña quedaba en blanco.
- Los informes en segundo plano corren en el mismo servidor de Hangfire (cola `reports`) y guardan su archivo en el almacenamiento de la plataforma (base de datos, disco o S3, como los adjuntos). La fuente de los PDF (Inter) va dentro del ensamblado `DotFoundry.Reporting`: la imagen no necesita fuentes instaladas. No hay variables nuevas.
- Los datos de seguridad (usuarios, roles, conjuntos de permisos, clientes de OpenIddict) van en el esquema `dotfoundry_security` de la misma base; sus migraciones se aplican solas al arrancar.

## Copias de seguridad

- **PostgreSQL**: haz un `pg_dump` (o `pg_dumpall`, que incluye todas las bases de los entornos) programado, por ejemplo con
  las copias de bases de datos de Coolify, y guárdalo fuera del servidor (con el almacén por defecto incluye los
  archivos). Junto con él, el volumen `dotfoundry-files` (solo si los archivos se guardan en una carpeta) y `dotfoundry-keys` (sin las claves, los campos `[Secret]` y los secretos de las galerías no
  se pueden descifrar).
- **Papelera de entornos**: borrar un entorno no borra su base; la renombra como papelera y la conserva
  `DotFoundry__SnapshotRetentionDays` días (7). Ver `docs/es/environments.md`, «Papelera y copias».
- **Antes de actualizar una extensión en producción** la plataforma copia la base del entorno (misma retención). La copia
  ocupa lo mismo que la base: deja sitio en el disco de PostgreSQL.

## Archivos: base de datos, disco local o S3

Los adjuntos y los campos `[Media]` (ver [Adjuntos y campos multimedia](sdk/files.md)) guardan una fila
en `dotfoundry.stored_file` (nombre, tipo, tamaño, hash) y sus bytes en un almacén que elige el personal de la plataforma
en el centro de administración, para toda la plataforma (página *Almacenamiento de ficheros*) o para un entorno (ficha del
entorno); ver [Almacenamiento de ficheros](file-storage.md). En un despliegue:

- **Base de datos** (por defecto): los bytes van a la propia base PostgreSQL del entorno. No hay nada más que configurar
  ni que copiar: una copia de la base incluye los archivos, y copiar, hacer copia de seguridad, mandar a la papelera o
  restaurar un entorno lleva sus archivos con él. Los archivos cuentan en el tamaño de la base (y de sus copias), así que
  deja sitio en el disco de PostgreSQL.
- **Carpeta**: una carpeta del contenedor, que tiene que ser un volumen (`/app/files`, volumen `dotfoundry-files`)
  incluido en las copias de seguridad junto con `dotfoundry-postgres`.
- **S3**: cualquier servicio compatible (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi), con su dirección, su bucket
  (ya creado) y sus claves en la página *Almacenamiento de ficheros*. Las descargas redirigen al navegador a un enlace
  firmado, así que el servicio tiene que ser accesible desde fuera; si solo lo es desde la red interna (un MinIO del mismo
  compose sin dominio), desactiva *Descargas directas* y la aplicación envía el contenido. Un servicio en una dirección
  privada necesita además su entrada en la página *Red privada*.

Cambiar el almacén mueve los archivos existentes con una tarea de migración, en segundo plano y comprobando archivo a
archivo; no hay nada que copiar a mano. Una limpieza diaria (job recurrente de Hangfire `dotfoundry:storage-cleanup`,
03:00 UTC) borra, en cada almacén, los objetos sin fila y los archivos que ya no referencia ninguna fila. Los archivos que
dejó en `/app/files` una instalación anterior que usaba la carpeta se mueven a la base de cada entorno al arrancar cuando
el almacén es Base de datos.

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
