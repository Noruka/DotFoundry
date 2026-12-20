# Documentación técnica de DotFoundry

[English](../README.md) · **Español**

Punto de entrada a la documentación técnica del repositorio. DotFoundry es un framework para construir aplicaciones de
negocio deprisa en C# y .NET 10 (es una plataforma, no un ERP): un desarrollador declara tablas y páginas con atributos de C# en una extensión, y la
plataforma pone el resto (esquema en PostgreSQL 18 con EF Core, interfaz con Blazor Blueprint, instalación de extensiones
en caliente, jobs con Hangfire, entornos y empresas, seguridad).

Esta es la traducción al español de la documentación, que se escribe en inglés en [`docs/`](../README.md) y se mantiene
al día en los dos idiomas en el mismo PR. El código y los nombres están en inglés. Las decisiones van fechadas.
Las mismas páginas, más una referencia de la API generada del código, se publican como sitio web en
<https://noruka.github.io/DotFoundry/> (ver [Sitio de documentación](development.md#sitio-de-documentación)).

## Por dónde empezar

| Si quieres… | Lee |
| --- | --- |
| Construir tu primera extensión paso a paso | [Primeros pasos](getting-started.md) |
| Ver en una página todo lo que ofrece el SDK | [Visión general del SDK](sdk-overview.md) y la [referencia de la API](https://noruka.github.io/DotFoundry/api/index.html) |
| Entender cómo encajan las piezas | [Arquitectura](architecture.md) |
| Escribir una extensión (tablas, páginas, acciones, eventos…) | Las páginas del SDK en [`sdk/`](sdk-overview.md), una por funcionalidad, y [Controles y layouts](components.md) |
| Saber qué pasa dentro del servidor en cada operación | [Runtime](runtime.md) |
| Saber cómo se guarda todo en PostgreSQL | [Datos y esquema](data.md) |
| Tocar la interfaz | [Interfaz](ui.md) |
| Trabajar con entornos y empresas | [Entornos y empresas](environments.md) |
| Administrar entornos, organizaciones, miembros y clientes de la API | [Centro de administración](admin-center.md) |
| Usuarios, permisos, clientes de la API | [Seguridad](security.md) |
| Montar tu propia instancia (Docker con Caddy, otro proxy, sin Docker), copias y actualizaciones | [Montar tu propia instancia](self-hosting.md) |
| Desplegar en Coolify y ver todas las variables de entorno | [Despliegue](deployment.md) |
| Ejecutar entornos en su propio contenedor (Docker) y limitar las organizaciones con planes | [Contenedor por entorno](hosting.md) y [Cuotas por organización](quotas.md) |
| Instalar extensiones desde nuget.org o un feed privado (Azure DevOps) | [Galerías de extensiones](galleries.md) |
| Publicar una extensión en un sandbox en un paso desde la línea de comandos o con F5 en VS Code | [Publicar en un sandbox desde el editor](developer-publish.md) |
| Restaurar lo que ejecuta un entorno y depurar una extensión (símbolos, feed de símbolos, sesiones de depuración, reproducción en VS Code) | [Depurar extensiones](debugging.md) |
| Enviar telemetría desde una extensión, ver las señales de la plataforma y permitir que un publicador las reciba | [Telemetría](telemetry.md) |
| Entender un error `DFxxxx` | [Códigos de error](errors.md) |
| Compilar, probar, contribuir y publicar los paquetes NuGet | [Desarrollo y pruebas](development.md) y [CONTRIBUTING.md](../../CONTRIBUTING.md) |
| Escribir un informe (dataset, PDF, Excel, bandeja) | [Informes](reports.md) |
| Llamar a una página API desde una integración (token, leer, escribir, acciones, `$batch`, webhooks, errores) | [Llamar a las páginas API](api.md) |
| Conectar un agente a los datos de un entorno (herramientas MCP generadas desde las páginas API) | [Servidor MCP](mcp.md) |
| Declarar una consulta (uniones, totales, agrupación) y usarla en listas, widgets, API y código | [Consultas](queries.md) |
| Enviar correo desde una extensión y configurar los buzones (SMTP, Microsoft Graph) | [Correo saliente](email.md) |
| Elegir dónde se guardan los ficheros, añadir un almacén desde una extensión y mover ficheros entre almacenes | [Almacenamiento de ficheros](file-storage.md) |
| Programar jobs, reintentos y categorías, y ver su registro | [Cola de trabajos](job-queue.md) |
| Preguntar al usuario a mitad del código, reaccionar al abrir, crear o cerrar una página, el botón «…» de un campo | [Diálogos y triggers de página](dialogs-triggers.md) |
| Probar una extensión (fichas, listas, acciones, permisos, jobs) sin navegador | [Pruebas de extensiones](extension-testing.md) |
| Traducir la interfaz y las extensiones | [Idiomas y formatos regionales](languages.md) |
| Ver apps SaaS completas hechas con el SDK y qué le falta | [Extensiones de ejemplo](samples.md) |

## Mapa de documentos

- **[getting-started.md](getting-started.md)**: tutorial que construye una extensión pequeña (tablas, lista y ficha,
  relación, FlowFields, validación, acciones, permisos, traducciones, pruebas) y la instala en una instancia.
- **[sdk-overview.md](sdk-overview.md)**: mapa del SDK por piezas, con un ejemplo mínimo de cada una y enlaces a las
  páginas del SDK.
- **[architecture.md](architecture.md)**: visión general, proyectos de la solución y sus dependencias, arranque del host,
  recorrido de una petición y principios de diseño.
- **[runtime.md](runtime.md)**: compilador de metadatos y `MetadataModel`, `UnitOfWorkScope`, `TableService` y consultas,
  acciones, eventos, ciclo de vida de extensiones, catálogo e instalación en caliente, jobs y colas de Hangfire.
- **[data.md](data.md)**: `PlatformDbContext`, nombres físicos, columnas de sistema, `SchemaSynchronizer` (qué aplica y
  qué rechaza), relaciones y claves foráneas, empresas, autoincrementales, tablas de sistema y bases de datos.
- **[ui.md](ui.md)**: shell, direcciones y navegación, `PageHost`, lista, ficha, barra de acciones, paneles,
  Role Center, diagramas, tema y compilación de Tailwind, reglas de uso de Blueprint.
- **[sdk/](sdk-overview.md)**: una página por funcionalidad del SDK para quien escribe extensiones: crear e instalar una
  extensión y sus cambios incompatibles entre versiones; tablas, campos, enumerados, relaciones, FlowFields, campos computed, acceso a datos, adjuntos, registro de
  cambios, tablas virtuales y de metadatos; páginas, listas, subpáginas, páginas dinámicas, acciones, Role Centers,
  asistentes y diarios, diagramas y vistas de planificación, páginas públicas e incrustadas, iconos y personalización;
  eventos, errores y trabajo protegido, notificaciones, extender otras extensiones, páginas API, servicios y jobs, llamadas externas, conjuntos de permisos, Excel y
  copiar empresa. La [Visión general del SDK](sdk-overview.md) las enumera todas.
- **[api.md](api.md)**: guía para consumir páginas API: clientes de la API y tokens, direcciones, `$metadata`, lectura con
  `$filter`/`$select`/`$expand`/paginación, escritura con ETag, inserción profunda, acciones enlazadas, `$batch`, webhooks y errores.
- **[mcp.md](mcp.md)**: el servidor MCP de cada entorno: conectar un agente con un cliente de la API, las herramientas
  generadas desde las páginas API, qué ve cada llamante, resultados y errores, y cómo pasan las llamadas por la API.
- **[queries.md](queries.md)**: consultas declarativas (`QueryDefinition<TRow>`): uniones, columnas agrupadas y totales,
  campos de filtro, orden y `Top` en una sola sentencia SQL; lista de solo lectura con drill-down, widgets, API y código.
- **[email.md](email.md)**: correo saliente: buzones SMTP y Microsoft Graph, bandeja de salida con reintentos, `IEmail`
  y `[EmailAccountCode]` para las extensiones, eventos, permisos y opciones del host.
- **[file-storage.md](file-storage.md)**: almacenes de ficheros (base de datos, carpeta, S3 y los que añaden las
  extensiones con `FileStoreHandler`), cómo se eligen en el centro de administración, la migración que mueve los ficheros
  entre almacenes y las variables `Storage__*` obsoletas.
- **[job-queue.md](job-queue.md)**: la cola de trabajos del entorno: entradas con programación (días, ventana,
  cron, zona horaria), parámetros, intentos, categorías, registro, `IJobQueue`, eventos y el despachador.
- **[dialogs-triggers.md](dialogs-triggers.md)**: preguntas al usuario a mitad del código (`IUserDialogs`, `Dialog`), los
  triggers de página (`IOnOpenPage`, `IOnNewRecord`, `IOnQueryClosePage`, `AssistEdit`), el estado de página
  (`[PageState]`) y las condiciones `Visible`/`Editable` por método.
- **[reports.md](reports.md)**: informes: dataset, opciones, diseños PDF (MigraDoc) y Excel (ClosedXML)
  en C#, petición con vista previa, segundo plano con bandeja, `[PageReport]`, `IReportRunner` y permisos.
- **[components.md](components.md)**: controles de campo y layouts de ficha de Blazor Blueprint y el inventario de la librería.
- **[environments.md](environments.md)**: plano de control, una base de datos por entorno, sesión, `DataPerCompany`, páginas de empresas y entornos.
- **[admin-center.md](admin-center.md)**: el centro de administración en `/admin` (superadministrador,
  técnico, propietario), sus páginas, roles por organización y por entorno, el SUPER por defecto de los propietarios y
  los miembros locales y externos.
- **[galleries.md](galleries.md)**: galerías NuGet de extensiones (nuget.org y privadas con credenciales cifradas), galería del
  entorno con versiones y compatibilidad con el SDK, instalación y actualizaciones.
- **[debugging.md](debugging.md)**: símbolos (PDB) en los paquetes de extensión, el feed de símbolos de cada entorno,
  `dotnet dotfoundry symbols`, las sesiones de depuración con sus instantáneas y la reproducción en VS Code
  (`dotnet dotfoundry debug`), y la depuración en vivo en sandboxes.
- **[developer-publish.md](developer-publish.md)**: `dotnet dotfoundry publish` (comprobar, empaquetar, subir e instalar
  en un sandbox), el inicio de sesión en el navegador y los tokens de desarrollo, `dotfoundry.json` y F5 en VS Code.
- **[telemetry.md](telemetry.md)**: telemetría por extensión: `ITelemetry<T>`, las señales `DFT` de la plataforma, la
  canalización OpenTelemetry de la instancia y el destino del publicador que el personal permite en el Admin center.
- **[hosting.md](hosting.md)**: contenedor por entorno opcional: instancia principal y contenedores de entorno, enrutado
  con YARP, el proveedor Docker, niveles, dormir y despertar, y mover entornos.
- **[quotas.md](quotas.md)**: cuotas por organización opcionales: planes, número de entornos, almacenamiento con periodo de
  gracia y solo lectura, niveles y peticiones por minuto.
- **[security.md](security.md)**: Identity, OpenIddict (solo M2M), RBAC al estilo *permission sets*, dónde se aplica.
- **[self-hosting.md](self-hosting.md)**: montar una instancia propia con Docker Compose y Caddy (o con otro proxy, o
  sin Docker), qué guardar, cómo actualizar y qué pide la licencia MPL-2.0.
- **[deployment.md](deployment.md)**: Docker Compose en Coolify y la tabla de variables de entorno.
- **[errors.md](errors.md)**: catálogo de códigos `DF` del compilador de metadatos y del analizador.
- **[samples.md](samples.md)**: las cinco extensiones de ejemplo Northwind (CRM, soporte, proyectos, reservas,
  suscripciones), publicadas en DotFoundry-samples y copiadas en `tests/Fixtures/` para las pruebas, qué parte del SDK ejercita cada una y la lista de huecos del framework para decidir los siguientes pasos.
- **[languages.md](languages.md)**: idioma y región por usuario, catálogos de traducciones, qué se traduce solo, `T("…")`,
  el aviso `DF0092` y la herramienta `dotfoundry-translations`.
- **[extension-testing.md](extension-testing.md)**: el kit `DotFoundry.Testing` para quien escribe extensiones: entorno
  con PostgreSQL, sesiones con usuario y permisos, fichas y listas sin interfaz, acciones, jobs, eventos y los códigos
  `DF0300`–`DF0309`.
- **[development.md](development.md)**: entorno local, pruebas xunit y recorridos de Playwright, convenciones, los tres repositorios, cómo
  publicar los paquetes NuGet (workflow por etiqueta con Trusted Publishing) y cómo mantener esta documentación.
- **[agents/](agents/domain.md)**: configuración de las skills de agentes (issues en `.scratch/`, etiquetas de triaje, glosario y ADR).

Otros documentos fuera de `docs/`: [`README.md`](../../README.md) (presentación y hoja de ruta),
[`LICENSE`](../../LICENSE) (MPL-2.0), [`THIRD-PARTY-NOTICES.md`](../../THIRD-PARTY-NOTICES.md),
[`CONTRIBUTING.md`](../../CONTRIBUTING.md), [`SECURITY.md`](../../SECURITY.md),
[`CLAUDE.md`](../../CLAUDE.md) (reglas para quien trabaja en el código, incluidas las sesiones de Claude),
[`tests/e2e/README.md`](../../tests/e2e/README.md) (recorridos en el navegador) y
[`templates/DotFoundry.Extension/README.md`](../../templates/DotFoundry.Extension/README.md) (plantilla de extensión).

## Mantenimiento

La documentación se actualiza **en el mismo PR** que el cambio que describe (12/10/2026). La regla y la lista de
qué documento toca cada tipo de cambio están en [development.md](development.md#mantener-la-documentación) y en `CLAUDE.md`.
