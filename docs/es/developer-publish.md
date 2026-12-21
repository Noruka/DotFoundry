# Publicar en un sandbox desde el editor

[English](../developer-publish.md) · **Español**

El ciclo de desarrollo de una extensión (19/12/2026): **`dotnet dotfoundry publish`** comprueba la extensión, construye
el paquete, lo sube a un sandbox y lo instala en un solo paso, y VS Code lo ejecuta con **F5**, deteniéndose si se quiere
en los puntos de interrupción de una sesión de depuración en vivo. La primera vez, el desarrollador inicia sesión en el
navegador con su cuenta de siempre; no hay ningún token que crear ni copiar a mano.

Solo llega a entornos **sandbox** de una instancia, la local o cualquier otra, y necesita un administrador de la
plataforma (superadministrador), los únicos usuarios que instalan código (ver [Seguridad](security.md)). Producción
mantiene el ciclo habitual: subir en la página Extensiones e instalar ([Instalar un paquete](sdk/install-upgrade.md#instalar-un-paquete)).

## El proyecto: `dotfoundry.json`

`dotnet dotfoundry new` escribe un `dotfoundry.json` junto al `.csproj` con los destinos en los que se publica la
extensión. El asistente pregunta por el primero (`--dev-url`, por defecto `https://localhost:7501`, el host de
desarrollo; `--dev-environment`, por defecto `default/sandbox`); se pueden añadir más a mano:

```json
{
  "defaultTarget": "local",
  "targets": {
    "local": { "url": "https://localhost:7501", "environment": "default/sandbox" },
    "test": { "url": "https://erp.example.com", "environment": "contoso/test" }
  }
}
```

`environment` es `organización/entorno`. El archivo no tiene secretos y va al control de versiones. Admite comentarios y
comas finales. Una instancia local empieza solo con un entorno de producción: crea un sandbox una vez en el Centro de
administración (*Entornos*, *Nuevo*, tipo *Sandbox*).

## `dotnet dotfoundry publish`

```bash
dotnet dotfoundry publish                    # el destino por defecto
dotnet dotfoundry publish test --open        # otro destino, y después abrirlo en el navegador
dotnet dotfoundry publish --debug            # y después abrir una sesión de depuración en vivo
```

En la carpeta de la extensión, el comando:

1. Empaqueta el proyecto en `Debug` (`dotnet pack`, en `obj/dotfoundry/publish`); un error de compilación lo detiene.
2. Comprueba el ensamblado compilado como [`dotnet dotfoundry check`](sdk/create-extension.md): los errores del
   modelo y las APIs que una extensión no puede usar lo detienen antes de que nada llegue a la instancia (`DF0523`). No
   compara con la versión publicada anterior: un sandbox sirve para probar cambios, también los incompatibles.
3. Inicia sesión si no tiene token para ese sandbox (ver abajo).
4. Sube el paquete a `/{organización}/{entorno}/_dev/packages`. Las publicaciones anteriores de la misma extensión que no
   están instaladas se borran, y se puede volver a publicar la misma versión: sustituye a la instalada.
5. Espera a que terminen la validación y la instalación e imprime los avisos y errores del informe (`-v` lo imprime
   entero, con los cambios de esquema). Un paquete que no se instala termina con `DF0523`; uno con bibliotecas incluidas
   que necesitan consentimiento espera en la página Extensiones del sandbox.

| Opción | Para qué |
| --- | --- |
| `[target]` | Un destino de `dotfoundry.json`. Por defecto: `defaultTarget`, o el único |
| `--project <carpeta>` | La carpeta de la extensión. Por defecto: la actual |
| `--url`, `--environment` | En lugar de los del destino |
| `--debug` | Después, abrir una sesión de depuración en vivo y el navegador (ver "F5 en VS Code") |
| `--open` | Después, abrir el sandbox en el navegador |
| `--timeout <segundos>` | Cuánto esperar a la validación y la instalación. Por defecto: 300 |
| `-v`, `--verbose` | El informe de validación entero |
| `--sign-out` | Revocar el token del sandbox en la instancia, olvidarlo y terminar |

Errores: `DF0522` (sin destino, la instancia no responde o lo rechaza, no se ha permitido el inicio de sesión,
`dotnet pack` ha fallado), `DF0523` (la comprobación o la validación han rechazado el paquete), `DF0524` (un
`--dev-url` o `--dev-environment` incorrecto en `new`). En la instancia, `DF0520` (no es un sandbox) y `DF0521` (token
rechazado).

## Iniciar sesión en el navegador

Sin token para el sandbox, `publish` abre el navegador en `/account/developer-authorize` de la instancia (e imprime la
dirección, por si no se abre). Tras el inicio de sesión habitual (contraseña local o el
[proveedor OIDC](security.md) configurado), una pantalla pide permitir que `dotnet dotfoundry publish` suba e instale
extensiones en ese sandbox. *Permitir* devuelve un código de un solo uso a la línea de comandos, que escucha en
`http://127.0.0.1` en un puerto libre; la línea de comandos crea un par de claves ECDSA P-256, cambia el código y la
clave pública por un **token de desarrollo** y guarda el token con la clave privada en `~/.dotfoundry/tokens.json`
(solo lo lee el usuario), por instancia y sandbox. Las siguientes publicaciones los usan sin preguntar.

- La pantalla rechaza a un usuario que no es superadministrador (`DF0120`) y un entorno que no es un sandbox
  (`DF0520`); solo envía el código a una dirección local (loopback).
- El código vale durante dos minutos y una sola vez, y solo con el verificador PKCE de la línea de comandos que lo pidió
  (`POST /{organización}/{entorno}/_dev/token`). Del token solo se guarda su SHA-256 (tabla `developer_token` del plano
  de control), con su propietario, sandbox y caducidad.
- Un token dura 8 horas (`DotFoundry:DeveloperPublish:TokenHours`, de 1 a 168) y solo abre su sandbox. Deja de
  funcionar cuando caduca, cuando su propietario se bloquea o deja de ser administrador de la plataforma, cuando el
  entorno se borra o deja de ser un sandbox, o cuando se borra. Cuando la instancia rechaza el token guardado
  (`DF0521`), `publish` vuelve a iniciar sesión una vez.
- Un token solo funciona desde el equipo al que se emitió: cada petición lleva una cabecera `DotFoundry-Proof`
  (`t=<segundos Unix>;n=<nonce>;s=<firma>`), la firma ECDSA de `MÉTODO\nruta-y-consulta\nt\nn` con la clave privada.
  La instancia la comprueba con la clave pública guardada con el token, la acepta durante cinco minutos alrededor de su
  reloj y una sola vez; si no, responde 401 con `DF0632`. Un token copiado de un registro o de un proxy no sirve sin la
  clave. Un token emitido por una versión anterior no tiene clave: la siguiente publicación vuelve a iniciar sesión.
- Cada superadministrador con correo recibe un mensaje cuando se emite un token (si el correo de la instancia está
  configurado), con quién lo permitió, para qué sandbox y hasta cuándo.
- Cuando la instancia puede arrancar [contenedores de entorno](hosting.md), publicar desde la línea de comandos solo
  funciona en sandboxes con su propio contenedor (`DF0633`): el código publicado desde el equipo de un desarrollador
  nunca se ejecuta dentro de la instancia principal junto a todos los demás entornos.
  `DotFoundry:DeveloperPublish:RequireIsolatedSandbox` (`true` o `false`) cambia ese valor por defecto. En modo
  contenedor la instancia principal atiende el inicio de sesión y el canje del token y reenvía el resto al contenedor
  del sandbox.
- **Tokens de desarrollo** en el Centro de administración (`/admin/developer-tokens`, superadministradores) lista todos
  los tokens con su propietario, sandbox, primeros caracteres, caducidad y último uso; borrar uno cierra la sesión de
  ese equipo. `publish --sign-out` hace lo mismo desde la línea de comandos.
- `DOTFOUNDRY_DEV_TOKEN` sustituye al token guardado (en un pipeline, por ejemplo), junto con `DOTFOUNDRY_DEV_KEY`: la
  clave privada a la que se emitió (PKCS#8, base64), tal como la guarda `tokens.json`.

## F5 en VS Code

El proyecto también recibe `.vscode/tasks.json` y `.vscode/launch.json`:

- **`dotfoundry: publish`**, la tarea de compilación por defecto (Ctrl+Mayús+B): `dotnet dotfoundry publish`.
- **`dotfoundry: publish and debug`**: `publish --debug`, que tras instalar abre una sesión de depuración en vivo sobre
  la siguiente sesión del navegador del desarrollador en el sandbox y escribe lo que necesita el depurador en
  `obj/dotfoundry/debug-session.json` (instancia, entorno, sesión y su token).
- **F5** ejecuta esa tarea y conecta el depurador de DotFoundry de la extensión de VS Code (`tools/vscode-dotfoundry`)
  con `"sessionFile"`: la pestaña del navegador que se abre se detiene en los puntos de interrupción. Ver
  [Depuración en vivo en un sandbox](debugging.md#depuración-en-vivo-en-un-sandbox).

## Rider y Visual Studio

El proyecto también recibe `Properties/launchSettings.json` con un perfil `Executable`, **DotFoundry: publish**, que
ejecuta `dotnet dotfoundry publish --open` en la carpeta del proyecto. Rider y Visual Studio lo muestran como
configuración de ejecución: *Run* publica en el sandbox y lo abre. La depuración en vivo con puntos de interrupción
necesita un depurador que hable el Debug Adapter Protocol, que de momento solo es la extensión de VS Code: desde Rider o
Visual Studio, publica con el perfil y conecta desde VS Code, o reproduce allí una instantánea.

## Endpoints

Bajo `/{organización}/{entorno}/_dev` de un sandbox (`DeveloperPublishEndpoints`), con el token de desarrollo en
`Authorization: Bearer` (`DeveloperTokenAuthenticationHandler`, política `DotFoundry.Developer`), actuando como su
propietario:

| Petición | Respuesta |
| --- | --- |
| `POST packages?file=<nombre>` con el `.nupkg` como cuerpo | 202 con `id`, `extensionId`, `version`, `status` y `report`; se instala en cuanto la validación lo acepta |
| `GET packages/{id}` | Lo mismo, hasta `Installed`, `Invalid`, `Failed` o `NeedsConsent` |
| `POST debug` con `{ "minutes": 30 }` | Una sesión de depuración en vivo sobre la siguiente sesión del navegador de quien llama: `session`, `environment`, `token`, `expiresAt` |
| `POST token` (sin token) | Cambia `code`, `codeVerifier` y `redirectUri` del inicio de sesión en el navegador por `token` y `expiresAt` |
| `DELETE token` | Revoca el token que llama |

Los errores son `{ "error": { "code", "message" } }`: 401 sin un token válido (`DF0521`), 403 fuera de un sandbox
(`DF0520`) o sin permiso (`DF0120`), 400 para un paquete que no se puede leer.

## Decisiones (19/12/2026)

- Solo sandboxes: producción mantiene el ciclo revisado de la página Extensiones.
- Inicio de sesión en el navegador en lugar de tokens creados a mano: el desarrollador usa la cuenta y el segundo factor
  que ya tiene, con el modo de identidad que use la instancia, y aprueba cada equipo de forma explícita.
- La comprobación se ejecuta en el equipo del desarrollador antes de subir, así un error del modelo no necesita un viaje
  de ida y vuelta.
