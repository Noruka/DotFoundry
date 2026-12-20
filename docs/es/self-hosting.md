# Montar tu propia instancia

[English](../self-hosting.md) · **Español**

DotFoundry es código abierto (licencia [MPL-2.0](../../LICENSE)) y cada uno monta su propia instancia:
una aplicación web y un PostgreSQL 18 en un servidor propio. Esta guía es para quien la monta por primera vez sin conocer
el proyecto. Para Coolify hay una guía aparte, [deployment.md](deployment.md), que además tiene la tabla completa de
variables de entorno.

## Qué hace falta

- Un servidor Linux con Docker y el plugin `docker compose` (v2). Orientativo para empezar: 2 núcleos y 4 GB de memoria; la
  memoria crece con los entornos activos y las extensiones instaladas.
- Un dominio (`erp.example.com`) cuyo DNS apunte al servidor, y los puertos 80 y 443 abiertos hacia él. Caddy pide el
  certificado a Let's Encrypt por esos puertos.
- Correo y contraseña del primer administrador.

## Arrancar en cinco pasos

```bash
git clone https://github.com/Noruka/DotFoundry.git && cd DotFoundry
cp .env.example .env            # y rellénalo: contraseñas, administrador y dominio
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml logs -f web   # hasta «Application started»
```

1. **Clona** el repositorio (o descarga la versión publicada que quieras usar).
2. **Rellena `.env`** a partir de [`.env.example`](../../.env.example): `POSTGRES_PASSWORD` (larga y aleatoria,
   `openssl rand -base64 32`), `DOTFOUNDRY_ADMIN_EMAIL`, `DOTFOUNDRY_ADMIN_PASSWORD` (12 caracteres como mínimo) y
   `DOTFOUNDRY_DOMAIN` (el dominio, sin `https://`). `.env` no se sube al repositorio.
3. **Arranca** con el compose principal y el de Caddy (`deploy/docker-compose.caddy.yml`). La primera vez compila la
   imagen, unos minutos. Se levantan tres contenedores: `web` (la aplicación en el puerto 8080 interno), `postgres` (sin
   puertos publicados) y `caddy` (80 y 443, con TLS automático).
4. **Entra** en `https://<tu dominio>` con el administrador. El primer arranque crea la organización `default`, su entorno
   `production` y la empresa `Main` (ver [environments.md](environments.md)). Activa la verificación en dos pasos en *My settings*
   (ver [security.md](security.md#inicio-de-sesión-local)).
5. **Instala extensiones**: la instancia arranca vacía, con el inicio del administrador. Una extensión es un `.nupkg`
   que se sube en *Extensions* (Ctrl+K) o se instala desde una galería NuGet dada de alta en el centro de administración,
   `/admin/package-feeds` (ver [galleries.md](galleries.md)). Para probar, las extensiones de ejemplo del repositorio
   [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) se empaquetan con `dotnet pack Acme.Customers -c Release`
   (ver [samples.md](samples.md)).

Para escribir tus propias extensiones: `dotnet tool install --global DotFoundry.Tool` y `dotnet dotfoundry new` (ver
[Crear una extensión](sdk/create-extension.md)).

## Con la imagen publicada

Cada versión publica también la imagen del host web en `ghcr.io/noruka/dotfoundry` (`:<versión>` y `:latest`), así que el
servidor no tiene que compilarla. Añade `deploy/docker-compose.image.yml` después de los otros compose y elige la versión en
`.env` con `DOTFOUNDRY_VERSION=0.4.1` (sin ella, `latest`, la última versión estable):

```bash
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml -f deploy/docker-compose.image.yml up -d
```

Los ficheros compose siguen haciendo falta, así que clona el repositorio (o descárgalos de la etiqueta de esa versión). En
producción fija una versión: la instancia solo cambia de versión cuando cambias `DOTFOUNDRY_VERSION`. `DOTFOUNDRY_IMAGE`
apunta a otro registro con la misma imagen, como una copia en Docker Hub. La imagen la compila el workflow de publicación y
su procedencia va firmada: `gh attestation verify oci://ghcr.io/noruka/dotfoundry:0.4.1 --repo Noruka/DotFoundry`.

## Con otro proxy (nginx, Traefik, el de tu proveedor)

Si el servidor ya tiene un proxy con TLS, no uses el compose de Caddy: publica el puerto del host web solo en la máquina y
dile a la aplicación su dirección pública. Un `docker-compose.override.yml` junto al principal (Docker lo lee solo):

```yaml
services:
  web:
    ports:
      - "127.0.0.1:8080:8080"
    environment:
      DotFoundry__PublicUrl: https://erp.example.com
```

El proxy tiene que:

- reenviar `X-Forwarded-For` y `X-Forwarded-Proto`. La aplicación solo los acepta de `DotFoundry:Proxy:KnownNetworks`,
  que por defecto son la propia máquina y las redes privadas; si el proxy llega desde otra red, añádela
  (`DotFoundry__Proxy__KnownNetworks__0=203.0.113.0/24`);
- dejar pasar **WebSocket** (`Upgrade`/`Connection`): la interfaz es Blazor Server y sin él no funciona;
- no cachear nada de la aplicación.

Con nginx, por ejemplo:

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $connection_upgrade;   # map $http_upgrade $connection_upgrade { default upgrade; '' close; }
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 1h;
}
```

`DotFoundry__PublicUrl` es obligatoria en producción: con ella el emisor de los tokens y las vueltas del inicio de sesión
no dependen de la cabecera `Host` (ver [security.md](security.md), «Dirección pública y proxies»).

## Sin Docker

El host es una aplicación ASP.NET Core normal: `dotnet publish src/DotFoundry.Host.Web -c Release -o /opt/dotfoundry` con
el SDK de .NET 10, un PostgreSQL 18 cuyo usuario pueda crear bases de datos (cada entorno es una base) y las mismas
variables que pone el compose (`ConnectionStrings__dotfoundry`, `DOTFOUNDRY_KEYS_PATH`, `Storage__LocalPath`,
`DOTFOUNDRY_ADMIN_*`, `DotFoundry__PublicUrl`, `ASPNETCORE_URLS`, `ASPNETCORE_FORWARDEDHEADERS_ENABLED`), por ejemplo en un
servicio de systemd. Las carpetas de claves y de archivos tienen que sobrevivir a las actualizaciones.

## Qué guardar

| Qué | Dónde | Por qué |
| --- | --- | --- |
| Bases de datos | volumen `dotfoundry-postgres` | El plano de control, la seguridad, Hangfire y una base por entorno |
| Claves | volumen `dotfoundry-keys` | Cookies, tokens y todo lo cifrado (`[Secret]`, contraseñas de galerías). Sin ellas no se descifra |
| Archivos | volumen `dotfoundry-files` (o el bucket S3) | Adjuntos, campos `[Media]` e informes de la bandeja |
| Configuración | `.env` | Contraseñas y dominio |

Copia de las bases, con la instancia en marcha:

```bash
docker compose exec -T postgres pg_dumpall -U dotfoundry | gzip > dotfoundry-$(date +%F).sql.gz
```

Llévala fuera del servidor junto con una copia de los volúmenes `dotfoundry-keys` y `dotfoundry-files`. Restaurar es
arrancar PostgreSQL vacío, cargar el volcado con `psql` y devolver los dos volúmenes antes de arrancar `web`. Más detalle
(papelera de entornos, copia previa a actualizar una extensión) en [deployment.md](deployment.md#copias-de-seguridad).

## Actualizar

```bash
git pull                     # o cambia a la etiqueta de la versión nueva
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
```

Con la imagen publicada, cambia `DOTFOUNDRY_VERSION` en `.env` (y actualiza los ficheros compose a esa etiqueta) y ejecuta
`docker compose ... -f deploy/docker-compose.image.yml pull web` seguido del mismo `up -d` sin `--build`.

Haz antes la copia de seguridad. Al arrancar, el host aplica los cambios de esquema que solo añaden o amplían
(`SchemaSynchronizer`) y las migraciones de la seguridad; no hay migraciones que lanzar a mano. Las extensiones
instaladas se vuelven a cargar al arrancar; una que no carga (por ejemplo, porque le falta una dependencia) queda como
*Failed* con el motivo en *Extensions*, sin impedir que arranque el resto. Si la versión nueva cambia `DotFoundry.Sdk`,
comprueba antes que tus extensiones compilan contra él (`dotnet dotfoundry check`) y lee las notas de la versión antes de
saltar varias.

## Decisiones que conviene conocer

- **Una sola réplica.** Los límites por IP, los bloqueos de los jobs y la memoria de las galerías viven en el proceso: no
  escales `web` a varias réplicas (ver [security.md](security.md), «Límites de una sola instancia»).
- **Quién sube extensiones.** Solo el personal de la instancia (rol `Administrator`): una extensión corre con plena
  confianza dentro del proceso, y la inspección del IL es una red de seguridad, no una frontera
  ([security.md](security.md)). Instala solo extensiones de quien te fíes.
- **Usuario de la base de datos.** El host se pasa al arrancar a un rol de PostgreSQL sin permisos de superusuario
  (`dotfoundry_app`) y cada entorno se conecta con su propio rol; no hay nada que configurar
  ([deployment.md](deployment.md#usuario-de-la-base-de-datos)).
- **Inicio de sesión.** Por defecto, usuarios locales (`DotFoundry__Identity__Mode=Local`). Para entrar con Entra ID,
  Google, Keycloak u otro proveedor OpenID Connect, `Oidc` (ver [security.md](security.md)).
- **Archivos.** Se guardan por defecto en la base de cada entorno (se copian con ella). Para sacarlos de PostgreSQL,
  elige S3 (cualquier servicio compatible) o una carpeta en un volumen en la página *Almacenamiento de ficheros* del
  centro de administración, o un almacén que añada una extensión (ver [file-storage.md](file-storage.md) y
  [deployment.md](deployment.md#archivos-base-de-datos-disco-local-o-s3)). `Storage__LocalPath` solo da el valor inicial de
  la carpeta de esa página en el primer arranque.
- **Marca.** Nombre, icono y colores de la cabecera y de la pestaña salen de `DotFoundry__Branding__*` (ver
  [deployment.md](deployment.md#variables-de-entorno) e [ui.md](ui.md)). El personal de la plataforma también puede
  cambiarlos, y los colores del tema, en la página *Branding* del Admin center sin volver a desplegar
  ([ui.md](ui.md#marca-desde-el-admin-center)).
- **Correo para las personas.** Los enlaces para restablecer la contraseña y de bienvenida necesitan la cuenta de correo
  propia de la instancia: configúrala tras el primer arranque en la página *Instance Email* del Admin center y edita los
  textos de los correos en *System Email Templates* ([email.md](email.md#correo-de-la-instancia)). Hasta entonces, solo un
  administrador puede poner contraseñas.
- **Vender entornos.** Para ejecutar entornos en su propio contenedor y limitar lo que usa cada organización, añade
  `deploy/docker-compose.containers.yml` al comando de compose y activa las cuotas si las necesitas
  ([hosting.md](hosting.md), [quotas.md](quotas.md)). Ambas cosas están desactivadas por defecto.

## Licencia: qué te pide la MPL-2.0

- Puedes usar la instancia para lo que quieras, también con fines comerciales, y cobrar por ella.
- Las **extensiones** que escribes con `DotFoundry.Sdk` son archivos tuyos: pueden ser privadas y tener la licencia que
  quieras. La plantilla y los ejemplos van con MIT-0 para que el código que generan o copias sea tuyo sin condiciones.
- Si **modificas archivos de DotFoundry** y distribuyes el resultado (una imagen, un paquete, un binario), tienes que
  publicar el código de esos archivos modificados con la misma licencia. La forma más sencilla es proponer el cambio al
  proyecto ([CONTRIBUTING.md](../../CONTRIBUTING.md)).
- Conserva los avisos de licencia y los de terceros ([THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md)).

Esto es un resumen; lo que vale es el texto de la [licencia](../../LICENSE).
