# Desarrollo y pruebas

Cómo compilar, ejecutar y probar el repositorio, las convenciones del código y cómo mantener esta documentación.

## Requisitos

- SDK de .NET 10 (Blazor Blueprint 4.1 exige `net10.0`).
- PostgreSQL 18: con Docker lo levanta Aspire; sin Docker, uno local.
- Node 22 solo para recompilar Tailwind (`tools/tailwind`) y para los recorridos de Playwright (`tests/e2e`).

En una sesión de Claude Code en la nube, `.claude/hooks/session-start.sh` instala el SDK, restaura `DotFoundry.slnx`,
arranca un PostgreSQL local en el puerto 5432 (datos en `/tmp/dotfoundry-pg`) y exporta `DOTFOUNDRY_TEST_PG`. En el ordenador de
Shiruka no hace nada.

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
página *Extensions*; `tests/e2e/install-samples.mjs` las empaqueta e instala todas (ver [ejemplos](ejemplos.md)).

## Pruebas unitarias y de integración

```bash
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

- xunit v3. Sin `DOTFOUNDRY_TEST_PG`, las pruebas que necesitan base de datos se saltan. El almacén S3 se prueba contra un
  servicio compatible si se define `DOTFOUNDRY_TEST_S3` (por ejemplo `http://localhost:5055` con `moto_server -p 5055` de
  `pip install "moto[server]"`, o un MinIO); sin ella se salta y el resto usa el disco local.
- Una clase con base de datos implementa `IClassFixture<PostgresFixture>` y usa un **id de extensión propio por prueba**
  (cada id es un esquema). `PostgresFixture` borra al final las bases que crea.
- `Support/PlatformServices` monta el contenedor de servicios como el host con `AddDotFoundryTestPlatform` del
  [kit de pruebas](pruebas-extensiones.md) (el mismo registro que usan las pruebas de una extensión);
  `TestingKitTests` prueba el propio kit; `Support/DynamicAssembly` y `TestPackages`
  compilan extensiones y paquetes en memoria; `Support/DenyTables` simula permisos.
- Las extensiones de ejemplo `Northwind.*` sí se referencian: `SampleExtensionsTests` compila su modelo y recorre sus
  flujos de negocio (ver [ejemplos](ejemplos.md)); `SamplePackagesTests` las instala además como paquetes con su
  ensamblado ya cargado en el proceso, como pasa en el host.
- La muestra `Fabrikam.Vehicles` no se referencia desde el proyecto de pruebas: su paquete de prueba se llama
  `Fabrikam.Vehicles.Pkg` para no chocar con el ensamblado real.
- Si `dotnet test` informa de que no corrió ninguna prueba, ejecuta el ensamblado directamente:
  `dotnet tests/DotFoundry.Tests/bin/Debug/net10.0/DotFoundry.Tests.dll`.

Hay una clase de prueba por área (`MetadataCompilerTests`, `SchemaSynchronizerTests`, `TableServiceTests`,
`PageActionTests`, `RelationsAndFlowFieldsTests`, `ExtensibilityTests`, `EnvironmentsTests`, `SecurityTests`,
`DiagramTests`, `AutoIncrementAndDelayedInsertTests`, `SampleExtensionsTests`, `AnalyzerTests`…).

## Recorridos en el navegador

`tests/e2e` tiene scripts de Playwright que entran en el host de desarrollo y hacen lo que haría una persona; fallan con
cualquier error de consola o respuesta 4xx/5xx y dejan capturas en `OUT` (por defecto `out/`). Todos inician sesión con
`signin.mjs`. Qué cubre cada uno, qué datos de partida necesita y en qué orden se lanzan está en
[`tests/e2e/README.md`](../tests/e2e/README.md).

```bash
cd tests/e2e && npm install && OUT=out npm run smoke
```

Los datos de partida por `psql` van en la base del entorno por defecto (`dotfoundry_env_default_production`) con
`company_name = 'Main'`. Tras tocar pantallas, pasa el recorrido del área contra el host de desarrollo.

## Convenciones

Las reglas completas están en [`CLAUDE.md`](../CLAUDE.md). Las principales:

- Código y nombres en inglés; comentarios, documentación, textos de interfaz y mensajes de commit en español.
- Una extensión solo referencia `DotFoundry.Sdk`: lo que necesite se declara ahí como atributo, clase base o interfaz.
- Nombres físicos en snake_case; sin ids numéricos; sin migraciones escritas a mano; sin una API de registros aparte de EF Core.
- `UnitOfWorkScope` alrededor de cada acción, nunca un `DbContext` por circuito.
- UI solo con componentes de Blazor Blueprint ([interfaz.md](interfaz.md#reglas-de-la-interfaz)).
- Cada paquete con su versión en `Directory.Packages.props`.
- Un código de error nuevo va en `MetadataErrorCodes`, en el analizador si aplica y en [errores.md](errores.md).

## Flujo de trabajo

- Sin CI en GitHub (Shiruka, 10/10/2026): las pruebas se ejecutan en el entorno de desarrollo antes de subir. El único workflow es el de publicación (`publish.yml`), que solo corre al etiquetar una versión (ver «Publicar los paquetes»).
- Los desarrollos grandes van en **un solo PR** contra `master`.
- El despliegue no es automático al fusionar: la instancia de Shiruka se redespliega en Coolify cuando lo pide
  ([despliegue.md](despliegue.md)); cada instancia propia se actualiza a mano ([autoalojamiento.md](autoalojamiento.md)).
- Contribuciones de fuera: [CONTRIBUTING.md](../CONTRIBUTING.md); fallos de seguridad, [SECURITY.md](../SECURITY.md).

## Publicar los paquetes

Licencia y metadatos (Shiruka, 03/12/2026: código abierto con MPL-2.0). El código del repositorio es MPL-2.0 (`LICENSE`);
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
etiquetas, símbolos `.snupkg`) los pone `Directory.Build.targets` a todo paquete cuyo id empieza por `DotFoundry.`, y el
README de cada uno es `packaging/readmes/<id>.md`: un paquete nuevo necesita el suyo o `dotnet pack` falla. Las muestras
llevan MIT-0 y el repositorio. El `.csproj` solo pone `PackageId`, `Description` e `IsPackable`.

### Tres repositorios (Shiruka, 04/12/2026)

| Repositorio | Contenido | Referencia a DotFoundry |
| --- | --- | --- |
| [DotFoundry](https://github.com/Noruka/DotFoundry) | El framework (`src/`), las herramientas, la plantilla de `dotnet new`, las pruebas y una copia de prueba de los ejemplos en `tests/Fixtures/` (ver [ejemplos](ejemplos.md)). Publica los paquetes. | Proyectos |
| [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) | Las extensiones de ejemplo (`Acme.Customers`, `Fabrikam.Vehicles`, `Northwind.*`), MIT-0. | Paquete `DotFoundry.Sdk` en la versión `DotFoundryVersion` de su `Directory.Build.props` |
| [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) | Repositorio plantilla de GitHub (*Use this template*): la salida de `dotnet new dotfoundry-extension -n MyCompany.MyExtension` más `rename.sh`, MIT-0. | Paquetes `DotFoundry.Sdk` y `DotFoundry.Testing` |

La plantilla vive aquí (`templates/`), porque sale en el paquete `DotFoundry.Templates` y dentro de `DotFoundry.Tool`;
el repositorio plantilla se regenera a partir de ella al publicar una versión que la cambie (ver más abajo). Los tres
repositorios empezaron sin historial: el de desarrollo anterior no se publica.

### Sacar una versión

La publica el workflow `.github/workflows/publish.yml` al subir una etiqueta `v<versión>`. No es CI: no corre en cada
push ni en los PR (sigue sin haber CI), solo al etiquetar. Comprueba que la etiqueta coincide con `DotFoundryVersion`,
ejecuta las pruebas contra un PostgreSQL 18 de servicio, empaqueta en modo publicación (`-p:DotFoundryRelease=true`, que
activa la compilación determinista de Source Link), sube los paquetes a nuget.org (la plataforma primero; `--skip-duplicate`
deja repetir el workflow) y crea la versión de GitHub con los `.nupkg` adjuntos y notas generadas (*prerelease* si la
versión lleva guion); si la versión ya se creó a mano desde GitHub, solo le adjunta los paquetes. Volver a ejecutar el
workflow usa el código de la etiqueta: si falla por algo que se corrige en `master`, hay que mover la etiqueta (borrarla
y volver a crearla sobre el `master` corregido) o publicar otra versión.

1. Sube `DotFoundryVersion` en `Directory.Build.props` y el `defaultValue` de `dotfoundryVersion` en
   `templates/DotFoundry.Extension/.template.config/template.json` (empaquetar la plantilla falla si no coinciden), en un PR.
2. Ya fusionado, etiqueta `master`: `git tag v0.2.0 && git push origin v0.2.0`.
3. Cuando los paquetes estén en nuget.org (unos minutos tras subirlos), en DotFoundry-samples sube `DotFoundryVersion`
   y copia los cambios de `tests/Fixtures/`; en DotFoundry-extension-template, si la plantilla cambió, regenérala con
   `dotnet new dotfoundry-extension -n MyCompany.MyExtension -p MyCompany` y conserva `README.md` (su cabecera), `rename.sh`
   y `LICENSE`.

Para comprobar los paquetes en local antes de etiquetar, empaqueta como el workflow:

```bash
for p in src/DotFoundry.Sdk src/DotFoundry.Metadata src/DotFoundry.Data src/DotFoundry.ControlPlane \
         src/DotFoundry.Runtime src/DotFoundry.Security src/DotFoundry.Testing \
         templates/DotFoundry.Templates.csproj tools/DotFoundry.Cli tools/DotFoundry.Translations; do
  dotnet pack "$p" -c Release -o artifacts -p:DotFoundryRelease=true
done
```

y compila DotFoundry-samples y una extensión nueva de la plantilla contra ellos con
`dotnet build -p:RestoreAdditionalProjectSources=<ruta>/artifacts` (con sus pruebas: el analizador marca una tabla sin
`[Table]` con `DF0001`). Ojo: un paquete restaurado así se queda en la caché de NuGet (`~/.nuget/packages/dotfoundry.*`)
con esa versión; bórralo antes de probar el publicado.

### Trusted Publishing en nuget.org

El workflow no usa ninguna API key guardada: pide un token OIDC a GitHub (`permissions: id-token: write`) y la acción
`NuGet/login@v1` lo cambia en nuget.org por una clave temporal (una hora) que solo vale para ese push. Lo que hay que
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

## Mantener la documentación

Regla (Shiruka, 12/10/2026): **todo PR que cambie el comportamiento, la arquitectura, el SDK, el esquema, la
configuración o la interfaz actualiza la documentación en el mismo PR.** Un PR sin cambios de documentación tiene que poder
justificar que no los necesita (una corrección interna que no cambia nada visible ni ninguna API).

Qué documento toca cada cambio:

| Cambio | Documento |
| --- | --- |
| Atributo, clase base, builder o contrato nuevo en `DotFoundry.Sdk` | [extensiones.md](extensiones.md) (guía con ejemplo) y, si es un control o layout, [componentes.md](componentes.md) |
| Proyecto nuevo, dependencia entre proyectos o paso de arranque | [arquitectura.md](arquitectura.md) |
| Compilador de metadatos, `TableService`, consultas, acciones, eventos, jobs, colas, instalación de extensiones, servicios sustituibles | [runtime.md](runtime.md) |
| Columnas de sistema, tablas de sistema, reglas del sincronizador, nombres físicos, claves | [datos.md](datos.md) |
| Pantallas, navegación, barra de acciones, paneles, tema, reglas de Blueprint | [interfaz.md](interfaz.md) |
| Entornos, empresas, plano de control | [entornos.md](entornos.md) |
| Centro de administración, organizaciones y sus miembros, roles por organización o entorno | [centro-administracion.md](centro-administracion.md) |
| Autenticación, permisos, clientes de la API | [seguridad.md](seguridad.md) |
| Licencias, organizaciones, asientos, Dynasoft Hub (`DotFoundry.Hub`) | [licencias.md](licencias.md) |
| Galerías NuGet de extensiones, compatibilidad con el SDK, actualizaciones | [galerias.md](galerias.md) |
| Variables de entorno, Dockerfile, compose, arranque en producción | [despliegue.md](despliegue.md) |
| Textos nuevos de la interfaz o mensajes al usuario (con su traducción en `Translations/*.es.json`), idiomas o regiones | [idiomas.md](idiomas.md) |
| Informes: SDK, motores PDF y Excel, petición, bandeja | [informes.md](informes.md) |
| Consultas declarativas: SDK, traducción a SQL, drill-down | [consultas.md](consultas.md) |
| Correo saliente: buzones, conectores, bandeja, `IEmail` | [correo.md](correo.md) |
| Cola de trabajos: entradas, programación, despachador, registro, `IJobQueue` | [cola-trabajos.md](cola-trabajos.md) |
| Preguntas al usuario, triggers de página, estado de página, AssistEdit | [dialogos-triggers.md](dialogos-triggers.md) |
| Código `DF` nuevo o tramo nuevo | [errores.md](errores.md) |
| Forma de compilar, probar o recorrer en el navegador | este documento y [`tests/e2e/README.md`](../tests/e2e/README.md) |
| Paquete NuGet nuevo, licencia, dependencia de terceros | «Publicar los paquetes» de este documento, `packaging/readmes/` y `THIRD-PARTY-NOTICES.md` |
| Cómo se monta o actualiza una instancia propia (compose, proxy, copias) | [autoalojamiento.md](autoalojamiento.md) |
| Kit de pruebas para extensiones (`DotFoundry.Testing`) | [pruebas-extensiones.md](pruebas-extensiones.md) |
| Decisión de Shiruka que cambia una regla | `CLAUDE.md`, con fecha, y el documento del área |
| Hito de la hoja de ruta | [`README.md`](../README.md) |
| Extensión de ejemplo nueva, o un hueco de la lista de ejemplos que el framework ya cubre | [ejemplos.md](ejemplos.md) |

Estilo: en español, frases completas, decisiones fechadas («Shiruka, 12/10/2026»), nombres de tipos y archivos entre
comillas invertidas tal como están en el código, y enlaces entre documentos en vez de repetir. Si un documento deja de ser
verdad, se corrige o se borra la parte vieja; no se añaden notas de «antes era así» salvo que expliquen una decisión.
Un documento nuevo se enlaza desde el índice [docs/README.md](README.md).
