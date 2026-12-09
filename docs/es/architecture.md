# Arquitectura

[English](../architecture.md) · **Español**

DotFoundry es un framework de .NET 10 para construir aplicaciones de negocio deprisa: las extensiones se escriben en C#,
las ejecuta un runtime en ASP.NET Core, la interfaz es Blazor Interactive Server con Blazor Blueprint y los clientes,
entornos y empresas los gestiona un plano de control propio. Es un framework para construir aplicaciones, no un ERP: el contenido (clientes,
ventas, tickets…) lo aportan las extensiones.

## Nombre y marca

Decisiones (25/11/2026), al pasar de WebKit/NetPlatform a DotFoundry. Ese mismo día el nombre fue antes
NetForja y luego NetForge; NetForge se descartó porque ya hay en NuGet otro producto de .NET con ese nombre (paquetes
`NetForge.*` y la orden `dotnet netforge`). Los paquetes `DotFoundry.*` estaban libres:

- **DotFoundry** es el nombre del producto y el prefijo del código: proyectos y espacios de nombres `DotFoundry.*`. El SDK de
  extensiones es `DotFoundry.Sdk` (antes `WebKit.Abstractions`), con `DotFoundry.Sdk.Analyzers` y `DotFoundry.Sdk.CodeFixes`;
  las páginas y tablas de sistema viven en la extensión `dotfoundry.platform` (antes `webkit.system`).
- Los códigos de error pasan de `WK` (y `NF`, el prefijo de NetForge) a `DF` (*DotFoundry*) con el mismo número ([errores](errors.md)).
- Configuración `DotFoundry:*` (`DotFoundry__*` en variables) y `DOTFOUNDRY_*`; bases y esquemas `dotfoundry`,
  `dotfoundry_control`, `dotfoundry_security` y `dotfoundry_env_*`. Sin compatibilidad con los nombres antiguos: producción
  empieza de cero ([despliegue](deployment.md)).
- Quien construye su app con DotFoundry pone su nombre e icono en la cabecera y en la pestaña con `DotFoundry:Branding`
  ([interfaz](ui.md#tema-y-marca)), y el personal de la plataforma puede cambiarlos, junto con los colores del tema, en el
  Admin center ([Branding](ui.md#marca-desde-el-admin-center)); «Hecho con DotFoundry» queda en el pie.
- El asistente de extensiones es la herramienta `DotFoundry.Tool`, con la orden `dotnet dotfoundry new`, y la plantilla
  es `dotfoundry-extension`. Se descartó `dotnet foundry` porque «Foundry» ya lo usan otros productos y paquetes.
- El tema por defecto es *Ember* (brasa; en inglés, como el resto de nombres) con la fuente Inter.
- Se conservan el tipo de evento del Hub `netplatform.environment` y la plantilla «Entorno de NetPlatform», que viven
  en el Hub.

## Ideas que guían el diseño

Decisiones (10/10/2026) que explican la forma de todo lo demás:

- **Sin lenguaje propio.** Las extensiones se escriben en C# y consultan con EF Core y LINQ. No hay una API de
  registros aparte (nada de `SetRange`, `FindSet` ni `Init`); solo `Validate`, `TestField`, los ganchos `OnInsert`, `OnModify`,
  `OnDelete`, `OnValidate` de `TableEntity` (también en versión asíncrona con acceso a datos) y `Get` como
  `IDataContext.GetAsync` (15/10/2026).
- **Metadatos por atributos.** Tablas, campos y páginas se declaran con atributos y clases base; el
  [compilador de metadatos](runtime.md#metadatos) los convierte en un modelo inmutable.
- **Identidad por nombre físico.** Una tabla o un campo se identifican por su nombre en PostgreSQL (`[Table("customer")]`,
  `[Field("credit_limit")]`), no por ids numéricos. Una extensión se identifica por su id (`acme.customers`) y su esquema.
- **Sin migraciones escritas a mano.** El [sincronizador de esquema](data.md#sincronización-del-esquema) aplica los
  añadidos y rechaza lo destructivo; lo destructivo pasa por `[Obsoleted]` y un paso de actualización.
- **Una transacción por acción**: cada manejador de evento de la UI, cada acción y cada job abre su
  [`UnitOfWorkScope`](runtime.md#unidad-de-trabajo).
- **UI generada desde los metadatos**, nunca un Razor por entidad, y **solo componentes de Blazor Blueprint**
  ([interfaz](ui.md#reglas-de-la-interfaz)).
- **Extensiones instalables en caliente** como `.nupkg`, cada una en su `AssemblyLoadContext` recolectable.
- **Multiempresa**: organizaciones con entornos (una base de datos cada uno) y empresas dentro, administradas en el centro de administración (`/admin`).

## Proyectos de la solución

```mermaid
graph TD
    Abstractions[DotFoundry.Sdk]
    Metadata[DotFoundry.Metadata] --> Abstractions
    ControlPlane[DotFoundry.ControlPlane] --> Abstractions
    Data[DotFoundry.Data] --> Metadata
    Runtime[DotFoundry.Runtime] --> Data
    Runtime --> ControlPlane
    Security[DotFoundry.Security] --> Runtime
    Testing[DotFoundry.Testing] --> Security
    UI[DotFoundry.UI] --> Runtime
    UI --> Security
    HostWeb[DotFoundry.Host.Web] --> UI
    Reporting[DotFoundry.Reporting] --> Runtime
    HostWeb --> Reporting
    HostWeb --> ServiceDefaults[DotFoundry.ServiceDefaults]
    Tests[tests/DotFoundry.Tests] --> Acme[tests/Fixtures/Acme.Customers]
    AppHost[DotFoundry.Host.AppHost] --> HostWeb
    Acme --> Abstractions
    Fabrikam[tests/Fixtures/Fabrikam.Vehicles] --> Abstractions
    Fabrikam --> Acme
    Analyzers[DotFoundry.Sdk.Analyzers + CodeFixes] -. analizador .-> Acme
    Analyzers -. analizador .-> Fabrikam
    Tests --> Northwind[tests/Fixtures/Northwind.*]
    Northwind --> Abstractions
```

| Proyecto | Responsabilidad | Paquetes clave |
| --- | --- | --- |
| `DotFoundry.Sdk` | El SDK: lo único que referencia una extensión. Atributos (`[Table]`, `[Field]`, `[Page]`, `[PageAction]`, `[TableRelation]`, `[FlowField]`…), `TableEntity`, `TableExtension<T>`, páginas (`ListPage<T>`, `CardPage<T>`, `DiagramPage<T>`…), widgets y Role Centers, eventos, jobs, ciclo de vida, contratos (`IDataContext`, `ICurrentUser`, `IPermissions`), traducciones (`Globalization/Translations`, `build/DotFoundry.Sdk.targets`). Sin EF Core, Blueprint ni runtime. | `Microsoft.Extensions.DependencyInjection.Abstractions` |
| `DotFoundry.Metadata` | `MetadataCompiler` (de ensamblados a `MetadataModel`), validación con los códigos [`DF`](errors.md), `FieldControls`, `Identifiers`. | — |
| `DotFoundry.Data` | `PlatformDbContext` con modelo dinámico, `SchemaSynchronizer`, `EntityHooksInterceptor`, consultas genéricas (`Querying/`: `TableQuery`, `ListQuery`, `FlowFields`, `TableAggregates`). | EF Core, Npgsql |
| `DotFoundry.ControlPlane` | Modelo del plano de control (`customer`, `environment`, esquema `dotfoundry_control`), declarado como una extensión más. | — |
| `DotFoundry.Runtime` | Registro de la plataforma (`AddDotFoundryPlatform`), `UnitOfWorkScope`, `TableService`, acciones, eventos, extensiones (catálogo, paquetes, validación, carga), entornos y empresas, Role Centers, diagramas, archivos (`Storage`), API OData (`Api`), informes (`Reports`: lectura del dataset, bandeja, job), Hangfire. | Hangfire (PostgreSQL), AWSSDK.S3, Microsoft.OData.Core y .Edm |
| `DotFoundry.Security` | Identity, OpenIddict, conjuntos de permisos y roles, `IPermissions` e `ICurrentUser` reales. Es además la extensión de sistema `dotfoundry.security` (sus pantallas son páginas declaradas sobre tablas virtuales, cargadas en todos los entornos por `PlatformOptions.SystemExtensions`). Ver [seguridad](security.md). | Identity EF Core, OpenIddict |
| `DotFoundry.Hub` | Integración opcional con Dynasoft Hub (24/11/2026): licenciador, inicio de sesión con usuarios sombra, tokens del Hub en la API, avisos y eventos de uso. Es el único proyecto que referencia el SDK `Dynasoft.Hub.Sdk.*`; el host lo compila salvo con `-p:DotFoundryHub=false` y solo actúa con `DotFoundry__Identity__Mode=Hub`. Ver [licencias](licensing.md). | SDK de Dynasoft Hub (`packages/hub`) |
| `DotFoundry.Reporting` | Motores de informes (`IReportRenderer`): PDF con MigraDoc y la fuente Inter incrustada, Excel con ClosedXML; `AddDotFoundryReporting()`. Aparte para que el runtime no dependa de ellos. Ver [informes](reports.md). | PDFsharp-MigraDoc 6.2.4 (la 6.5 pasó a AGPL), ClosedXML |
| `DotFoundry.Testing` | Kit de pruebas para extensiones (paquete NuGet `DotFoundry.Testing`): entorno con PostgreSQL, sesiones con usuario y permisos, páginas sin interfaz sobre `CardSession`, acciones, jobs y eventos, `DotFoundryAssert` para modelo y paquete, códigos `DF0300`–`DF0309`. Ver [pruebas de extensiones](extension-testing.md). | xunit.v3.extensibility.core, xunit.v3.assert |
| `DotFoundry.UI` | Biblioteca Razor: shell, rutas, `PageHost`, lista, ficha, diagramas, Role Center, pantallas de sistema. Ver [interfaz](ui.md). | Blazor Blueprint 4.1, Z.Blazor.Diagrams |
| `DotFoundry.Host.Web` | El host: `Program.cs` compone plataforma, seguridad y UI. Solo trae lo del sistema: las muestras se instalan como paquetes. | — |
| `DotFoundry.Host.AppHost`, `DotFoundry.ServiceDefaults` | Orquestación con .NET Aspire (PostgreSQL 18 + host) y valores por defecto (OpenTelemetry, `/alive`, `/health`). | Aspire, OpenTelemetry |
| `DotFoundry.Sdk.Analyzers`, `DotFoundry.Sdk.CodeFixes` | Analizador de Roslyn para quien escribe extensiones (nombres físicos, autoincrementales, `DelayedInsert`, mensajes sin traducir `DF0092`) con correcciones automáticas. | Roslyn |
| `tests/Fixtures/Acme.Customers` | Copia de prueba del ejemplo de [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples): extensión instalable (`dotnet pack` y página *Extensions*): clientes, facturas, contactos, comentarios, acciones, widgets, Role Center, diagrama. | — |
| `tests/Fixtures/Fabrikam.Vehicles` | Extensión instalable de prueba que extiende Acme (fase 3). | — |
| `tests/Fixtures/Northwind.*` | Copia de prueba de las cinco extensiones de ejemplo de apps SaaS (CRM, soporte, proyectos, reservas, suscripciones) que validan el alcance del framework; se instalan como paquetes, como Acme. Ver [ejemplos](samples.md). | — |
| `tools/DotFoundry.Translations` | Herramienta del SDK `dotfoundry-translations` (`dotnet tool`): genera y comprueba los ficheros de traducción de una extensión. Ver [idiomas](languages.md). | — |
| `tools/DotFoundry.Cli` | Asistente del SDK `dotnet dotfoundry new` (`dotnet tool`, paquete `DotFoundry.Tool`): pregunta los datos de una extensión nueva y la crea con la plantilla, que lleva dentro. Ver [Crear una extensión](extensions.md#crear-una-extensión). También `check` (compila el modelo de una extensión) `symbols` (conecta un proyecto al feed de símbolos de un entorno) y `debug` (imprime o reproduce una instantánea de depuración), ver [debugging.md](debugging.md). | — |
| `tools/vscode-dotfoundry` | Extensión de VS Code que reproduce instantáneas de depuración y se adjunta a sesiones en vivo de un sandbox con `dotnet dotfoundry debug --dap`. Ver [debugging.md](debugging.md). | API de depuración de VS Code |
| `templates/` | Plantilla `dotnet new dotfoundry-extension` (paquete `DotFoundry.Templates`). | — |
| `tests/DotFoundry.Tests`, `tests/e2e` | Pruebas xunit y recorridos de Playwright. Ver [desarrollo](development.md). | xunit v3, Playwright |

Las versiones se fijan en `Directory.Packages.props` (gestión central de paquetes). `DotFoundry.Sdk`, `DotFoundry.Metadata`,
`DotFoundry.Data`, `DotFoundry.ControlPlane`, `DotFoundry.Runtime`, `DotFoundry.Security` y `DotFoundry.Testing` se empaquetan como NuGet con
la misma versión, `DotFoundryVersion` de `Directory.Build.props` (13/11/2026): una extensión referencia solo el SDK
y su proyecto de pruebas, el kit, que trae el resto.

## Arranque del host

`src/DotFoundry.Host.Web/Program.cs`, en este orden:

1. `AddServiceDefaults()`: OpenTelemetry, comprobaciones de salud y descubrimiento de servicios.
2. `AddDotFoundryPlatform(...)`: registra el runtime (`DotFoundry.Runtime/PlatformServiceCollectionExtensions.cs`) con las
   extensiones compiladas con el host (`platform.Extensions.Add(...)`; el host de DotFoundry no compila ninguna: desde el
   25/11/2026 las de ejemplo se instalan como paquetes), Hangfire con sus colas y el servicio de arranque
   `EnvironmentsOnStartup`.
3. `AddDotFoundrySecurity()`: sustituye los servicios por defecto que el runtime registra con `TryAdd` (`ICurrentUser`,
   `IPermissions`, `IPageActionAuthorizer`, `IAdminCenterAccess`, `IPermissionSetSync`) por los de la seguridad.
4. `AddDotFoundryUi()`: servicios de la UI y Blazor Blueprint.
5. Middleware y endpoints: seguridad, antiforgery, estáticos, `/session/select`, panel de Hangfire `/jobs` (solo
   `Administrator`) y los componentes Razor en modo interactivo de servidor.

Al arrancar, los servicios hospedados, en este orden:

- `SecurityBootstrap` aplica las migraciones de `dotfoundry_security`, garantiza `SUPER` y `Administrator` y crea el primer
  administrador si lo dan las variables de entorno. `AddDotFoundrySecurity` lo registra el primero de todos los servicios
  hospedados aunque se llame después de `AddDotFoundryPlatform`: el arranque de los entornos sincroniza los conjuntos de
  permisos de las extensiones (`[PermissionSet]`) y en una base nueva el esquema de seguridad tiene que existir ya.
- `EnvironmentsOnStartup` sincroniza el esquema del plano de control, asegura el rol de base de datos de cada entorno
  activo ([seguridad](security.md#aislamiento-de-los-entornos)), carga los entornos activos (cada
  `EnvironmentRuntime` compila su modelo, sincroniza su esquema, carga sus paquetes instalados y concilia el ciclo de vida
  de las extensiones) y, si no hay ninguno, crea `default`/`production`/`Main`. Un cambio de esquema destructivo detiene
  el arranque con el detalle.
- Con [contenedor por entorno](hosting.md) la misma imagen arranca con uno de dos papeles: la instancia principal (todo lo
  anterior, más `UseDotFoundryEnvironmentGateway` antes de la dirección del entorno, que reenvía los entornos en
  contenedor con YARP) o el contenedor de un entorno (`DotFoundry__Hosting__Environment`), que solo carga ese entorno,
  guarda sus trabajos de Hangfire en su base de datos y se salta lo que es de la instancia principal (entorno por defecto,
  migraciones de seguridad, trabajos de licencias y de cuotas).

## Recorrido de una petición

Abrir `/customers` en el navegador:

1. `App.razor` lee las cookies `dotfoundry-environment` y `dotfoundry-company`; `Routes.razor` fija con ellas la sesión del
   circuito (`EnvironmentAccessor`) antes de pintar nada. Toda página exige sesión (`AuthorizeRouteView`).
2. `Pages/PageHost` es la ruta comodín `/{*Path}`: `PageRoutes.Resolve` traduce la dirección a una página del
   `MetadataModel` del entorno (y, en una ficha, la clave a una fila). Comprueba con `IPermissions` que se puede ejecutar.
3. `ListView` pide filas al `TableService` según el estado del Data Grid (`GridRequests` → `ListQuery`).
4. `TableService` comprueba el permiso de lectura, crea un `PlatformDbContext` con la factoría del entorno
   (`EnvironmentDbContextFactory`: base de datos del entorno, filtro por empresa) y construye la consulta con `TableQuery`
   y `FlowFields` (filtros, orden, tramo y campos calculados en una sola consulta SQL).
5. Al editar en la ficha, `FieldEditor` valida (`EntityTools.Validate` → `OnValidate` y suscriptores) y `CardView`
   guarda al salir del campo: `TableService.SaveAsync` abre un `UnitOfWorkScope`, `EntityHooksInterceptor` ejecuta
   `OnInsert`/`OnModify`, rellena las columnas de sistema y publica los eventos de tabla dentro de la transacción, y la
   versión `xmin` detecta la concurrencia.

## Dónde vive el estado

| Estado | Dónde |
| --- | --- |
| Modelo de metadatos del entorno | `IMetadataModelProvider` del `EnvironmentRuntime` (se intercambia de forma atómica al instalar) |
| Extensiones cargadas | `ExtensionCatalog` por entorno, un `AssemblyLoadContext` por paquete |
| Sesión del usuario (entorno, empresa) | Cookies + `EnvironmentAccessor` (scoped, uno por circuito) |
| Datos de negocio | Base de datos del entorno (`dotfoundry_env_<cliente>_<entorno>`), un esquema por extensión |
| Clientes, entornos, usuarios, permisos, Hangfire | Base `dotfoundry` (plano de control) |
| Estado de la UI por circuito | `ListStates`, `PagePanes` (scoped) |

## Más detalle

- [Runtime](runtime.md), [Datos y esquema](data.md), [Interfaz](ui.md).
- [Entornos y empresas](environments.md), [Seguridad](security.md), [Despliegue](deployment.md).
- El documento de diseño original es *Arquitectura técnica* en el proyecto de Claude; lo que está en el código y aquí manda.
