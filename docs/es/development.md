# Desarrollo y pruebas

[English](../development.md) · **Español**

Cómo compilar, ejecutar y probar el repositorio, las convenciones del código y cómo mantener esta documentación.

## Requisitos

- SDK de .NET 10 (Blazor Blueprint 4.1 exige `net10.0`).
- PostgreSQL 18: con Docker lo levanta Aspire; sin Docker, uno local.
- Node 22 solo para recompilar Tailwind (`tools/tailwind`) y para los recorridos de Playwright (`tests/e2e`).

En una sesión de Claude Code en la nube, `.claude/hooks/session-start.sh` instala el SDK, restaura `DotFoundry.slnx`,
arranca un PostgreSQL local en el puerto 5432 (datos en `/tmp/dotfoundry-pg`) y exporta `DOTFOUNDRY_TEST_PG`. Fuera de la nube no
hace nada.

## Ejecutar

Con Aspire (PostgreSQL 18 en Docker + host web):

```bash
dotnet run --project src/DotFoundry.Host.AppHost
```

Sin Aspire, contra un PostgreSQL local (la cadena está en `src/DotFoundry.Host.Web/appsettings.Development.json`; ejecútalo
desde la carpeta del host, porque el directorio de contenido importa):

```bash
cd src/DotFoundry.Host.Web
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="https://localhost:7501;http://localhost:5501" dotnet run
```

Entra con `admin@dotfoundry.local` / `Admin12345678`. Sin Aspire, la base `dotfoundry` tiene que existir antes de arrancar (Hangfire
la abre al registrarse); el primer arranque crea en ella los esquemas y después el entorno
`dotfoundry_env_default_production` con la empresa `Main`, sin extensiones: el inicio es el del administrador, con
información técnica del entorno. Las extensiones de ejemplo (Acme y las Northwind) se instalan como paquetes desde la
página *Extensions*; `tests/e2e/install-samples.mjs` las empaqueta e instala todas (ver [ejemplos](samples.md)).

## Pruebas unitarias y de integración

```bash
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

- xunit v3. Sin `DOTFOUNDRY_TEST_PG`, las pruebas que necesitan base de datos se saltan. El almacén S3 se prueba contra un
  servicio compatible si se define `DOTFOUNDRY_TEST_S3` (por ejemplo `http://localhost:5055` con `moto_server -p 5055` de
  `pip install "moto[server]"`, o un MinIO); sin ella se salta. El almacén en la base de datos (`DatabaseFileStorageTests`) y el de disco local se prueban siempre; el kit de pruebas sigue con el disco local.
- El código que lee texto escrito por usuarios o administradores (la sintaxis de filtros, los comodines, las fórmulas de
  fecha, las entradas de red privada) tiene además pruebas de propiedades con FsCheck (`PropertyTests`): la entrada
  generada, sesgada hacia los caracteres de cada sintaxis, se acepta o se rechaza con su error documentado, nunca con otra
  excepción. Un analizador nuevo añade allí su propiedad.
- Una clase con base de datos implementa `IClassFixture<PostgresFixture>` y usa un **id de extensión propio por prueba**
  (cada id es un esquema). `PostgresFixture` borra al final las bases que crea.
- `Support/PlatformServices` monta el contenedor de servicios como el host con `AddDotFoundryTestPlatform` del
  [kit de pruebas](extension-testing.md) (el mismo registro que usan las pruebas de una extensión);
  `TestingKitTests` prueba el propio kit; `Support/DynamicAssembly` y `TestPackages`
  compilan extensiones y paquetes en memoria; `Support/DenyTables` simula permisos.
- Las extensiones de ejemplo `Northwind.*` sí se referencian: `SampleExtensionsTests` compila su modelo y recorre sus
  flujos de negocio (ver [ejemplos](samples.md)); `SamplePackagesTests` las instala además como paquetes con su
  ensamblado ya cargado en el proceso, como pasa en el host.
- La muestra `Fabrikam.Vehicles` no se referencia desde el proyecto de pruebas: su paquete de prueba se llama
  `Fabrikam.Vehicles.Pkg` para no chocar con el ensamblado real.
- Si `dotnet test` informa de que no corrió ninguna prueba, ejecuta el ensamblado directamente:
  `dotnet tests/DotFoundry.Tests/bin/Debug/net10.0/DotFoundry.Tests.dll`.

La suite completa en un solo proceso puede ocupar más de 10 GB de memoria. En una máquina más pequeña se ejecuta por
partes con `-class "DotFoundry.Tests.EmailTests"` (se puede repetir) sobre el ensamblado.

Hay una clase de prueba por área (`MetadataCompilerTests`, `SchemaSynchronizerTests`, `TableServiceTests`,
`PageActionTests`, `RelationsAndFlowFieldsTests`, `ExtensibilityTests`, `EnvironmentsTests`, `SecurityTests`,
`DiagramTests`, `AutoIncrementAndDelayedInsertTests`, `SampleExtensionsTests`, `AnalyzerTests`…).

## Recorridos en el navegador

`tests/e2e` tiene scripts de Playwright que entran en el host de desarrollo y hacen lo que haría una persona; fallan con
cualquier error de consola o respuesta 4xx/5xx y dejan capturas en `OUT` (por defecto `out/`). Todos inician sesión con
`signin.mjs`. Qué cubre cada uno, qué datos de partida necesita y en qué orden se lanzan está en
[`tests/e2e/README.md`](../../tests/e2e/README.md).

```bash
cd tests/e2e && npm install && OUT=out npm run smoke
```

Los datos de partida por `psql` van en la base del entorno por defecto (`dotfoundry_env_default_production`) con
`company_name = 'Main'`. Tras tocar pantallas, pasa el recorrido del área contra el host de desarrollo.

## Convenciones

Las reglas completas están en [`CLAUDE.md`](../../CLAUDE.md). Las principales:

- Todo lo del repositorio en inglés (código, comentarios, mensajes, pruebas, scripts, workflows, commits y PR) salvo `docs/es/`, la traducción al español de la documentación; los textos de interfaz se escriben en inglés con su traducción en `Translations/*.es.json`.
- Una extensión solo referencia `DotFoundry.Sdk`: lo que necesite se declara ahí como atributo, clase base o interfaz.
- Nombres físicos en snake_case; sin ids numéricos; sin migraciones escritas a mano; sin una API de registros aparte de EF Core.
- `UnitOfWorkScope` alrededor de cada acción, nunca un `DbContext` por circuito.
- UI solo con componentes de Blazor Blueprint ([ui.md](ui.md#reglas-de-la-interfaz)).
- `.editorconfig` tiene el formato y las reglas del analizador que la compilación exige en `src` y `tools` (usings, campos
  y asignaciones sin usar, un token de cancelación que no se pasa, expresiones regulares que no se generan al compilar…).
  Los avisos son errores, así que un incumplimiento rompe la compilación; `dotnet format` corrige la mayoría.
- Una clase grande se reparte en archivos parciales por tema (`MetadataCompiler.Pages.cs`, `ListView.Editing.cs`).
- Cada paquete con su versión en `Directory.Packages.props`. Al actualizar Blazor Blueprint, `IconTests` falla si sus
  iconos de Lucide cambiaron y deja el nuevo `Icon.g.cs` junto al ensamblado de pruebas: se copia a
  `src/DotFoundry.Sdk/Pages/` (un icono que desaparece rompe extensiones; ver [Iconos](sdk/icons-personalization.md#iconos)).
- Un código de error nuevo va en `MetadataErrorCodes`, en el analizador si aplica y en [errors.md](errors.md).

## Flujo de trabajo

- CI en GitHub (04/12/2026, al abrir el código): cada PR y cada push a `master` compilan, pasan las pruebas y empaquetan (ver «Calidad y seguridad del repositorio»). Las pruebas se siguen ejecutando en local antes de subir; los recorridos de `tests/e2e` no corren en CI.
- Los desarrollos grandes van en **un solo PR** contra `master`.
- Notas de versión (04/12/2026): no hay changelog que editar en los PR; cada versión de GitHub genera sus notas a partir
  de los PR fusionados, agrupados por etiqueta (`.github/release.yml`). El título del PR es la línea de las notas, así que
  es un resumen claro en inglés para quien actualiza («Add …», «Fix …»), y cada PR lleva una etiqueta de categoría:
  `breaking-change` (la descripción dice qué tiene que cambiar una extensión o una instancia), `security`, `enhancement`,
  `bug`, `documentation`, `dependencies`, o `ignore-for-release` para las subidas de versión.
  `.github/workflows/pr-labels.yml` etiqueta un PR nuevo de una rama de este repositorio que no tenga ninguna según su título o sus archivos (solo
  documentación: `documentation`; «Fix…»: `bug`; «Add…», «Support…», «Allow…», «Show…», «Let…»: `enhancement`); los PR de forks
  los etiqueta un mantenedor, y antes de sacar versión se revisan las etiquetas. `CHANGELOG.md` queda congelado en la 0.1.1.
- El despliegue no es automático al fusionar: la instancia del proyecto se redespliega en Coolify cuando hace falta
  ([deployment.md](deployment.md)); cada instancia propia se actualiza a mano ([self-hosting.md](self-hosting.md)).
- Contribuciones de fuera: [CONTRIBUTING.md](../../CONTRIBUTING.md); fallos de seguridad, [SECURITY.md](../../SECURITY.md).

## Publicar los paquetes

Licencia y metadatos (03/12/2026: código abierto con MPL-2.0). El código del repositorio es MPL-2.0 (`LICENSE`);
`templates/` y `tests/Fixtures/` son MIT-0 (su propio `LICENSE`), como los repositorios DotFoundry-samples y DotFoundry-extension-template, para que lo que genera la plantilla o se copia de un ejemplo sea
de quien lo usa. Los avisos de terceros están en `THIRD-PARTY-NOTICES.md`: una dependencia nueva se añade allí con su
licencia, y una que cambie de licencia al subir de versión se queda en la última compatible (como PDFsharp-MigraDoc 6.2.x).

Qué se publica en NuGet, todo con la versión `DotFoundryVersion` de `Directory.Build.props`:

| Paquete | Proyecto |
| --- | --- |
| `DotFoundry.Sdk` (con el analizador y las correcciones en `analyzers/dotnet/cs`) | `src/DotFoundry.Sdk` |
| `DotFoundry.Metadata`, `DotFoundry.Data`, `DotFoundry.ControlPlane`, `DotFoundry.Runtime`, `DotFoundry.Security` | `src/…`, dependencias del kit de pruebas |
| `DotFoundry.Testing` | `src/DotFoundry.Testing` |
| `DotFoundry.Templates` | `templates/DotFoundry.Templates.csproj` |
| `DotFoundry.Tool` | `tools/DotFoundry.Cli` |
| `DotFoundry.Translations` | `tools/DotFoundry.Translations` |

Por defecto ningún proyecto se empaqueta (`IsPackable=false` en `Directory.Build.props`); lo hace el que lo pide en su
`.csproj`. Los metadatos comunes (autores, copyright, licencia, repositorio, Source Link, icono `packaging/icon.png`,
etiquetas) los pone `Directory.Build.targets` a todo paquete cuyo id empieza por `DotFoundry.`; no hay `.snupkg`
aparte, porque cada ensamblado lleva su PDB incrustado (`Directory.Build.props`). El
README de cada uno es `packaging/readmes/<id>.md`: un paquete nuevo necesita el suyo o `dotnet pack` falla. Las muestras
llevan MIT-0 y el repositorio. El `.csproj` solo pone `PackageId`, `Description` e `IsPackable`.

### Tres repositorios (04/12/2026)

| Repositorio | Contenido | Referencia a DotFoundry |
| --- | --- | --- |
| [DotFoundry](https://github.com/Noruka/DotFoundry) | El framework (`src/`), las herramientas, la plantilla de `dotnet new`, las pruebas y una copia de prueba de los ejemplos en `tests/Fixtures/` (ver [ejemplos](samples.md)). Publica los paquetes. | Proyectos |
| [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) | Las extensiones de ejemplo (`Acme.Customers`, `Fabrikam.Vehicles`, `Northwind.*`), MIT-0. | Paquete `DotFoundry.Sdk` en la versión `DotFoundryVersion` de su `Directory.Build.props` |
| [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) | Repositorio plantilla de GitHub (*Use this template*): la salida de `dotnet new dotfoundry-extension -n MyCompany.MyExtension` más `rename.sh`, MIT-0. | Paquetes `DotFoundry.Sdk` y `DotFoundry.Testing` |

La plantilla vive aquí (`templates/`), porque sale en el paquete `DotFoundry.Templates` y dentro de `DotFoundry.Tool`;
el repositorio plantilla se regenera a partir de ella al publicar una versión que la cambie (ver más abajo). Los tres
repositorios empezaron sin historial: el de desarrollo anterior no se publica.

### Sacar una versión

La publica el workflow `.github/workflows/publish.yml` al subir una etiqueta `v<versión>` (los PR y los push a `master`
pasan por `ci.yml`). Comprueba que la etiqueta coincide con `DotFoundryVersion`,
ejecuta las pruebas contra un PostgreSQL 18 de servicio, empaqueta en modo publicación (`-p:DotFoundryRelease=true`, que
activa la compilación determinista de Source Link), sube los paquetes a nuget.org (la plataforma primero; `--skip-duplicate`
deja repetir el workflow) y crea la versión de GitHub con los `.nupkg` adjuntos y notas generadas (*prerelease* si la
versión lleva guion); si la versión ya se creó a mano desde GitHub, solo le adjunta los paquetes. Volver a ejecutar el
workflow usa el código de la etiqueta: si falla por algo que se corrige en `master`, hay que mover la etiqueta (borrarla
y volver a crearla sobre el `master` corregido) o publicar otra versión.

1. Sube `DotFoundryVersion` en `Directory.Build.props` y el `defaultValue` de `dotfoundryVersion` en
   `templates/DotFoundry.Extension/.template.config/template.json` (empaquetar la plantilla falla si no coinciden), en un PR.
   Ese PR lleva la etiqueta `ignore-for-release`. Comprueba que los PR fusionados desde la última versión tienen su
   etiqueta de categoría.
2. Ya fusionado, crea la versión en GitHub (*Releases → Draft a new release*, etiqueta nueva `v0.2.0` sobre `master`,
   *Generate release notes*, retoca las notas si hace falta y publica), o simplemente etiqueta `master`:
   `git tag v0.2.0 && git push origin v0.2.0`. En los dos casos corre `publish.yml` y la versión lleva las notas generadas.
3. Cuando los paquetes estén en nuget.org (unos minutos tras subirlos), en DotFoundry-samples sube `DotFoundryVersion`
   y copia los cambios de `tests/Fixtures/`; en DotFoundry-extension-template, si la plantilla cambió, regenérala con
   `dotnet new dotfoundry-extension -n MyCompany.MyExtension -p MyCompany` y conserva `README.md` (su cabecera), `rename.sh`,
   `LICENSE` y los archivos propios del repositorio en `.github/` (el `.github/workflows/check.yml` generado va junto a ellos).

Para comprobar los paquetes en local antes de etiquetar, empaqueta como el workflow:

```bash
for p in src/DotFoundry.Sdk src/DotFoundry.Metadata src/DotFoundry.Data src/DotFoundry.ControlPlane \
         src/DotFoundry.Runtime src/DotFoundry.Security src/DotFoundry.Testing \
         templates/DotFoundry.Templates.csproj tools/DotFoundry.Cli tools/DotFoundry.Translations; do
  dotnet pack "$p" -c Release -o artifacts -p:DotFoundryRelease=true
done
```

y compila DotFoundry-samples y una extensión nueva de la plantilla contra ellos con
`dotnet build -p:RestoreAdditionalProjectSources=<ruta>/artifacts` (con sus pruebas: el analizador marca un nombre físico que no
es snake_case con `DF0003`). Ojo: un paquete restaurado así se queda en la caché de NuGet (`~/.nuget/packages/dotfoundry.*`)
con esa versión; bórralo antes de probar el publicado.

### Trusted Publishing en nuget.org

El workflow no usa ninguna API key guardada: pide un token OIDC a GitHub (`permissions: id-token: write`) y la acción
`NuGet/login` lo cambia en nuget.org por una clave temporal (una hora) que solo vale para ese push. Lo que hay que
configurar una vez, fuera del repositorio:

1. En nuget.org, menú de usuario → **Trusted Publishing** → nueva política: propietario de los paquetes = la cuenta de
   nuget.org que publica, repositorio `Noruka` / `DotFoundry`, workflow `publish.yml` (el nombre del archivo, sin ruta),
   sin entorno. Con el repositorio privado, la política nace activa solo 7 días: el primer login correcto la deja
   permanente; si caducan, se reactiva desde la misma página.
2. En GitHub, *Settings → Secrets and variables → Actions* del repositorio: secreto `NUGET_USER` con el nombre de esa
   cuenta de nuget.org (no el correo).
3. Si el repositorio cambia de nombre o el workflow de archivo, la política se edita en nuget.org o el login falla.

Los ids `DotFoundry.*` se reservan en nuget.org como prefijo de la cuenta que publica (*ID prefix reservation*): se pide por
correo a account@nuget.org con el nombre de la cuenta y el prefijo `DotFoundry.`. Así ningún tercero publica paquetes con
ese prefijo, y los nuestros salen con la marca de verificado.

### Imagen de contenedor

El job `image` de `publish.yml` compila el `Dockerfile` y lo sube a `ghcr.io/noruka/dotfoundry` con la etiqueta de la versión y,
en las versiones estables, `latest` (autoalojamiento con `deploy/docker-compose.image.yml`, ver [self-hosting.md](self-hosting.md#con-la-imagen-publicada)).
El paquete de GitHub tiene que ser público (*Packages → dotfoundry → Package settings → Change visibility*) para descargarlo sin iniciar sesión.

También puede subir las mismas etiquetas a Docker Hub. Una vez, fuera del repositorio:

1. En Docker Hub, crea el repositorio (público, por ejemplo `<usuario>/dotfoundry`) y un token de acceso con permiso
   *Read & Write* (*Account settings → Personal access tokens*).
2. En GitHub, *Settings → Secrets and variables → Actions*: los secretos `DOCKERHUB_USERNAME` (el usuario de Docker Hub) y
   `DOCKERHUB_TOKEN` (el token), y la variable `DOCKERHUB_IMAGE` con el repositorio (`<usuario>/dotfoundry`).

Sin la variable `DOCKERHUB_IMAGE` el job solo sube a GitHub. La atestación de procedencia va en la imagen de GitHub.

## Calidad y seguridad del repositorio

Prácticas de repositorio de código abierto (04/12/2026, revisadas contra los estándares de comunidad de GitHub y OpenSSF
Scorecard):

| Qué | Dónde | Notas |
| --- | --- | --- |
| CI | `.github/workflows/ci.yml` | En cada PR y push a `master`: compila `DotFoundry.Host.Web` y el AppHost de Aspire, pasa `tests/DotFoundry.Tests` contra un PostgreSQL 18 de servicio y empaqueta lo mismo que `publish.yml`. Un paquete con un aviso de seguridad conocido rompe la compilación (`TreatWarningsAsErrors`), también en el AppHost. El check *Build and test* es obligatorio en el ruleset de `master`. |
| Publicación | `.github/workflows/publish.yml` | Ver «Sacar una versión». Además de subir los paquetes, firma su procedencia (`actions/attest-build-provenance`): `gh attestation verify DotFoundry.Sdk.0.2.0.nupkg --repo Noruka/DotFoundry` comprueba que salió de este repositorio y de qué commit. La misma procedencia firmada va en la release como `DotFoundry.<versión>.intoto.jsonl`, para verificar sin la API de attestations (`gh attestation verify <paquete> --bundle DotFoundry.<versión>.intoto.jsonl --repo Noruka/DotFoundry`). |
| Sitio de documentación | `.github/workflows/docs.yml` | En cada PR que toca la documentación, el SDK o el kit de pruebas: genera el sitio con DocFX y falla con cualquier enlace o ancla rota. En cada push a `master`: lo publica en GitHub Pages. Ver «Sitio de documentación». |
| Scorecard | `.github/workflows/scorecard.yml` | Cada push a `master` y cada lunes; resultados en la pestaña *Security* y en el badge del README. Checks que quedan bajos a propósito: *Code-Review* y la parte de aprobaciones de *Branch-Protection* (un solo mantenedor, PRs fusionadas sin segunda aprobación), *Maintained* (repositorio con menos de 90 días) y *Contributors*. *Signed-Releases* cuenta el fichero `.intoto.jsonl` de las cinco últimas releases; *Fuzzing* se cumple con las pruebas de propiedades de FsCheck. |
| Dependencias | `.github/dependabot.yml` | PR semanales de NuGet (agrupados por familia), acciones y Docker. No propone versiones mayores de los paquetes `Microsoft.*` y `Npgsql*` ni de las imágenes (.NET 11, PostgreSQL 19): cambiar de versión mayor es una migración planificada. PDFsharp-MigraDoc se queda en 6.2.x (la 6.5 es AGPL), Z.Blazor.Diagrams se salta la 3.0.5 (el SDK de .NET 10 ignora sus archivos estáticos; si faltan, la compilación del host falla) y los `System.Security.Cryptography.*` y `Microsoft.Bcl.Cryptography` fijados van en el grupo de OpenIddict, que es quien marca su versión mínima. Cuando un aviso afecta a un paquete transitivo, se fija la versión corregida en `Directory.Packages.props` con un comentario que diga qué paquete lo trae y qué aviso es, y se referencia desde el proyecto cuya restauración falla (`Microsoft.Bcl.Cryptography` en `DotFoundry.Security`, `Microsoft.Extensions.Validation` en las pruebas). Las imágenes base del `Dockerfile` van fijadas por digest y Dependabot propone el nuevo cada semana. |
| Acciones | todos los workflows | Fijadas por SHA con la versión en un comentario (Dependabot las actualiza); permisos por defecto de solo lectura y los de escritura solo en el job que los necesita; `persist-credentials: false` en el checkout; ningún secreto interpolado dentro de un `run`. |
| Comunidad | `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `SECURITY.md`, `.github/ISSUE_TEMPLATE/`, `.github/pull_request_template.md`, `.github/CODEOWNERS` | Las vulnerabilidades, por el reporte privado de GitHub; las preguntas, en Discussions. |
| Cambios por versión | `.github/release.yml`, `.github/workflows/pr-labels.yml` | Las notas de cada versión de GitHub se generan de los PR fusionados, agrupados por etiqueta (ver «Flujo de trabajo»). `CHANGELOG.md` solo guarda la 0.1.0 y la 0.1.1. |

Los repositorios DotFoundry-samples y DotFoundry-extension-template tienen su propio `ci.yml` (compilan y prueban contra
el paquete publicado) y su `dependabot.yml`. En el repositorio plantilla, todo `.github/` se copia a los repositorios que
se crean con *Use this template*, así que allí solo hay lo que le sirve también a una extensión nueva; al regenerarlo
(ver «Sacar una versión»), conserva `.github/`.

## Mantener la documentación

Regla (12/10/2026): **todo PR que cambie el comportamiento, la arquitectura, el SDK, el esquema, la
configuración o la interfaz actualiza la documentación en el mismo PR.** Un PR sin cambios de documentación tiene que poder
justificar que no los necesita (una corrección interna que no cambia nada visible ni ninguna API).

Qué documento toca cada cambio:

| Cambio | Documento |
| --- | --- |
| Atributo, clase base, builder o contrato nuevo en `DotFoundry.Sdk` | La página de su funcionalidad en `docs/sdk/` (guía con ejemplo; una funcionalidad nueva tiene su propia página, enlazada desde [sdk-overview.md](sdk-overview.md) y los dos `toc.yml`) y, si es un control o layout, [components.md](components.md) |
| Proyecto nuevo, dependencia entre proyectos o paso de arranque | [architecture.md](architecture.md) |
| Compilador de metadatos, `TableService`, consultas, acciones, eventos, jobs, colas, instalación de extensiones, servicios sustituibles | [runtime.md](runtime.md) |
| Columnas de sistema, tablas de sistema, reglas del sincronizador, nombres físicos, claves | [data.md](data.md) |
| Pantallas, navegación, barra de acciones, paneles, tema, reglas de Blueprint | [ui.md](ui.md) |
| Entornos, empresas, plano de control | [environments.md](environments.md) |
| Contenedor por entorno, proveedores, niveles; cuotas y planes por organización | [hosting.md](hosting.md), [quotas.md](quotas.md) |
| Centro de administración, organizaciones y sus miembros, roles por organización o entorno | [admin-center.md](admin-center.md) |
| Autenticación, permisos, clientes de la API | [security.md](security.md) |
| Galerías NuGet de extensiones, compatibilidad con el SDK, actualizaciones | [galleries.md](galleries.md) |
| Símbolos en los paquetes, el feed de símbolos, `dotnet dotfoundry symbols`, sesiones de depuración, instrumentación, instantáneas, `dotnet dotfoundry debug`, `tools/vscode-dotfoundry` | [debugging.md](debugging.md) |
| `dotnet dotfoundry publish`, los endpoints `_dev`, los tokens de desarrollo y su pantalla de aprobación, `dotfoundry.json` y los archivos `.vscode` de la plantilla | [developer-publish.md](developer-publish.md) |
| `dotnet dotfoundry check` contra una versión anterior (`ModelCompatibility`, `BaselineCheck`), las líneas de compatibilidad de la validación de paquetes y el `.github/workflows/check.yml` de la plantilla | [sdk/breaking-changes.md](sdk/breaking-changes.md) |
| Variables de entorno, Dockerfile, compose, arranque en producción | [deployment.md](deployment.md) |
| Textos nuevos de la interfaz o mensajes al usuario (con su traducción en `Translations/*.es.json`), idiomas o regiones | [languages.md](languages.md) |
| Informes: SDK, motores PDF y Excel, petición, bandeja | [reports.md](reports.md) |
| Consultas declarativas: SDK, traducción a SQL, drill-down | [queries.md](queries.md) |
| Cómo responden las páginas API a un cliente: direcciones, opciones de consulta, escrituras, acciones, `$batch`, webhooks, códigos de estado | [api.md](api.md) y [sdk/api-pages.md](sdk/api-pages.md) |
| Correo saliente: buzones, conectores, bandeja, `IEmail` | [email.md](email.md) |
| Almacenes de ficheros, `FileStoreHandler`, migraciones de ficheros, lista blanca de red privada | [file-storage.md](file-storage.md) |
| Cola de trabajos: entradas, programación, despachador, registro, `IJobQueue` | [job-queue.md](job-queue.md) |
| Telemetría: `ITelemetry<T>`, las señales `DFT`, los destinos de los publicadores y su permiso | [telemetry.md](telemetry.md) |
| El servidor MCP: sus direcciones, las herramientas generadas desde las páginas API, sus resultados y errores | [mcp.md](mcp.md) |
| Preguntas al usuario, triggers de página, estado de página, AssistEdit | [dialogs-triggers.md](dialogs-triggers.md) |
| Código `DF` nuevo o tramo nuevo | [errors.md](errors.md) |
| Forma de compilar, probar o recorrer en el navegador | este documento y [`tests/e2e/README.md`](../../tests/e2e/README.md) |
| Paquete NuGet nuevo, licencia, dependencia de terceros | «Publicar los paquetes» de este documento, `packaging/readmes/` y `THIRD-PARTY-NOTICES.md` |
| Cómo se monta o actualiza una instancia propia (compose, proxy, copias) | [self-hosting.md](self-hosting.md) |
| Kit de pruebas para extensiones (`DotFoundry.Testing`) | [extension-testing.md](extension-testing.md) |
| Decisión que cambia una regla | `CLAUDE.md`, con fecha, y el documento del área |
| Hito de la hoja de ruta | [`README.md`](../../README.md) |
| Cambio que rompe el SDK o algo que el usuario de una instancia nota | El título y la descripción del PR (son las notas de versión) y la etiqueta `breaking-change` |
| Extensión de ejemplo nueva, o un hueco de la lista de ejemplos que el framework ya cubre | [samples.md](samples.md) |

Idiomas (4/12/2026): la documentación se escribe en inglés en `docs/` y en español en `docs/es/`, en el mismo PR. Los dos
árboles tienen los mismos nombres de archivo y los mismos encabezados en el mismo orden (las anclas cambian, la estructura
no), y cada página empieza con un enlace a su gemela debajo del título. Un documento nuevo se crea en los dos idiomas y se
enlaza desde los dos índices; un cambio en una página se hace también en su gemela. Los códigos de error van en
`errors.md` y en `../errors.md`.

Estilo: frases completas, decisiones fechadas (fechas ISO en inglés, «2026-12-04»; «4/12/2026» en español), nombres de tipos y archivos entre
comillas invertidas tal como están en el código, y enlaces entre documentos en vez de repetir. Si un documento deja de ser
verdad, se corrige o se borra la parte vieja; no se añaden notas de «antes era así» salvo que expliquen una decisión.
Un documento nuevo se enlaza desde el índice [docs/README.md](README.md) y desde la barra lateral del sitio, `docs/toc.yml`.

## Sitio de documentación

La documentación también se publica como sitio web (16/12/2026) en <https://noruka.github.io/DotFoundry/>, generado con
[DocFX](https://dotnet.github.io/docfx/) a partir de los mismos archivos Markdown, así que solo hay una copia de cada
página:

- **Guide** y **Guía (español)**: `docs/*.md` y `docs/es/*.md`, con las barras laterales en `docs/toc.yml` y
  `docs/es/toc.yml` (mismos grupos, mismo orden).
- **Referencia de la API**: se genera de los comentarios XML de `DotFoundry.Sdk` y `DotFoundry.Testing`, así que los
  comentarios `///` de cada tipo público de esos dos paquetes son documentación para el usuario. Se lee de los
  ensamblados compilados (`src/DotFoundry.Testing/bin/Release/net10.0`).
- La portada y la barra de navegación están en `docs/site/` (`index.md`, `toc.yml`, `api/index.md`); la configuración es
  `docfx.json` en la raíz y la versión de la herramienta está fijada en `.config/dotnet-tools.json`.
- **Aspecto**: la plantilla `modern` de DocFX más `docs/site/template/public/main.css`, que da al sitio el tema Ember (los
  colores de `src/DotFoundry.UI/wwwroot/css/theme.css` pasados a sRGB, claro y oscuro) y la fuente Inter; el logo y el
  favicon son el `src/DotFoundry.UI/wwwroot/favicon/favicon.svg` de la aplicación. Un cambio en los colores del tema
  actualiza también ese archivo.

Para verlo en local:

```bash
dotnet build src/DotFoundry.Testing -c Release
dotnet tool restore
dotnet docfx docfx.json --serve          # http://localhost:8080; con --warningsAsErrors comprueba los enlaces como CI
```

Los enlaces entre páginas siguen siendo relativos (`sdk/tables.md#declarar-una-tabla`), como en GitHub; la generación
los resuelve y falla si falta una página o un ancla. Una página nueva en `docs/` va en los dos `toc.yml` además de en los
dos índices. `.github/workflows/docs.yml` publica el sitio en cada push a `master`; necesita **Settings → Pages → Source:
GitHub Actions** en el repositorio, una sola vez.

### Capturas del README

La animación y las capturas del principio del README están en `.github/assets/` (fuera de la imagen del contenedor por
`.dockerignore` y copiadas al sitio como recursos por `docfx.json`). Cada captura tiene un archivo `-light` y otro
`-dark`; el README muestra con `<picture>` el que corresponde al tema de GitHub de quien lo lee. Se sacan del host de
desarrollo con el ejemplo Acme instalado y clientes de demostración (direcciones `example.com`) en la empresa `Main`, a
1440×860 las capturas y a 1280×760 la animación, grabada con Playwright y convertida a GIF con `ffmpeg` (10 fps, 960 px
de ancho, menos de 4 MB). Se rehacen cuando cambia de forma visible el aspecto de las listas, las fichas o las páginas
de inicio.
