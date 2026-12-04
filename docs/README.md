# Documentación técnica de DotFoundry

Punto de entrada a la documentación técnica del repositorio. DotFoundry es un framework para construir aplicaciones de
negocio deprisa en C# y .NET 10 (es una plataforma, no un ERP): un desarrollador declara tablas y páginas con atributos de C# en una extensión, y la
plataforma pone el resto (esquema en PostgreSQL 18 con EF Core, interfaz con Blazor Blueprint, instalación de extensiones
en caliente, jobs con Hangfire, entornos y empresas, seguridad).

Toda la documentación está en español; el código y los nombres, en inglés. Las decisiones de Shiruka van fechadas.

## Por dónde empezar

| Si quieres… | Lee |
| --- | --- |
| Entender cómo encajan las piezas | [Arquitectura](arquitectura.md) |
| Escribir una extensión (tablas, páginas, acciones, eventos…) | [SDK de extensiones](extensiones.md) y [Controles y layouts](componentes.md) |
| Saber qué pasa dentro del servidor en cada operación | [Runtime](runtime.md) |
| Saber cómo se guarda todo en PostgreSQL | [Datos y esquema](datos.md) |
| Tocar la interfaz | [Interfaz](interfaz.md) |
| Trabajar con entornos y empresas | [Entornos y empresas](entornos.md) |
| Administrar entornos, organizaciones, miembros y clientes de la API | [Centro de administración](centro-administracion.md) |
| Usuarios, permisos, clientes de la API | [Seguridad](seguridad.md) |
| Montar tu propia instancia (Docker con Caddy, otro proxy, sin Docker), copias y actualizaciones | [Montar tu propia instancia](autoalojamiento.md) |
| Desplegar en Coolify y ver todas las variables de entorno | [Despliegue](despliegue.md) |
| Instalar extensiones desde nuget.org o un feed privado (Azure DevOps) | [Galerías de extensiones](galerias.md) |
| Licencias de las extensiones, organizaciones y Dynasoft Hub | [Licencias y Dynasoft Hub](licencias.md) |
| Entender un error `DFxxxx` | [Códigos de error](errores.md) |
| Compilar, probar, contribuir y publicar los paquetes NuGet | [Desarrollo y pruebas](desarrollo.md) y [CONTRIBUTING.md](../CONTRIBUTING.md) |
| Escribir un informe (dataset, PDF, Excel, bandeja) | [Informes](informes.md) |
| Declarar una consulta (uniones, totales, agrupación) y usarla en listas, widgets, API y código | [Consultas](consultas.md) |
| Enviar correo desde una extensión y configurar los buzones (SMTP, Microsoft Graph) | [Correo saliente](correo.md) |
| Programar jobs, reintentos y categorías, y ver su registro | [Cola de trabajos](cola-trabajos.md) |
| Preguntar al usuario a mitad del código, reaccionar al abrir, crear o cerrar una página, el botón «…» de un campo | [Diálogos y triggers de página](dialogos-triggers.md) |
| Probar una extensión (fichas, listas, acciones, permisos, jobs) sin navegador | [Pruebas de extensiones](pruebas-extensiones.md) |
| Traducir la interfaz y las extensiones | [Idiomas y formatos regionales](idiomas.md) |
| Ver apps SaaS completas hechas con el SDK y qué le falta | [Extensiones de ejemplo](ejemplos.md) |

## Mapa de documentos

- **[arquitectura.md](arquitectura.md)**: visión general, proyectos de la solución y sus dependencias, arranque del host,
  recorrido de una petición y principios de diseño.
- **[runtime.md](runtime.md)**: compilador de metadatos y `MetadataModel`, `UnitOfWorkScope`, `TableService` y consultas,
  acciones, eventos, ciclo de vida de extensiones, catálogo e instalación en caliente, jobs y colas de Hangfire.
- **[datos.md](datos.md)**: `PlatformDbContext`, nombres físicos, columnas de sistema, `SchemaSynchronizer` (qué aplica y
  qué rechaza), relaciones y claves foráneas, empresas, autoincrementales, tablas de sistema y bases de datos.
- **[interfaz.md](interfaz.md)**: shell, direcciones y navegación, `PageHost`, lista, ficha, barra de acciones, paneles,
  Role Center, diagramas, tema y compilación de Tailwind, reglas de uso de Blueprint.
- **[extensiones.md](extensiones.md)**: guía del SDK para quien escribe extensiones (crear, instalar, acciones,
  subpáginas, Role Centers, relaciones, campos calculados, fase 3, diagramas, calendario, kanban y Gantt, inserción en línea).
- **[consultas.md](consultas.md)**: consultas declarativas (`QueryDefinition<TRow>`): uniones, columnas agrupadas y totales,
  campos de filtro, orden y `Top` en una sola sentencia SQL; lista de solo lectura con drill-down, widgets, API y código.
- **[correo.md](correo.md)**: correo saliente: buzones SMTP y Microsoft Graph, bandeja de salida con reintentos, `IEmail`
  y `[EmailAccountCode]` para las extensiones, eventos, permisos y opciones del host.
- **[cola-trabajos.md](cola-trabajos.md)**: la cola de trabajos del entorno: entradas con programación (días, ventana,
  cron, zona horaria), parámetros, intentos, categorías, registro, `IJobQueue`, eventos y el despachador.
- **[dialogos-triggers.md](dialogos-triggers.md)**: preguntas al usuario a mitad del código (`IUserDialogs`, `Dialog`), los
  triggers de página (`IOnOpenPage`, `IOnNewRecord`, `IOnQueryClosePage`, `AssistEdit`), el estado de página
  (`[PageState]`) y las condiciones `Visible`/`Editable` por método.
- **[informes.md](informes.md)**: informes: dataset, opciones, diseños PDF (MigraDoc) y Excel (ClosedXML)
  en C#, petición con vista previa, segundo plano con bandeja, `[PageReport]`, `IReportRunner` y permisos.
- **[componentes.md](componentes.md)**: controles de campo y layouts de ficha de Blazor Blueprint y el inventario de la librería.
- **[entornos.md](entornos.md)**: plano de control, una base de datos por entorno, sesión, `DataPerCompany`, páginas de empresas y entornos.
- **[centro-administracion.md](centro-administracion.md)**: el centro de administración en `/admin` (superadministrador,
  técnico, propietario), sus páginas, roles por organización y por entorno, el SUPER por defecto de los propietarios y
  los miembros en modo Local y Hub.
- **[galerias.md](galerias.md)**: galerías NuGet de extensiones (nuget.org y privadas con credenciales cifradas), galería del
  entorno con versiones y compatibilidad con el SDK, instalación y actualizaciones.
- **[licencias.md](licencias.md)**: licencias de las extensiones (`IEntitlements`, `LicenseProduct`), latido diario,
  periodo de gracia, organizaciones y asientos, modos de identidad `Local`/`Hub` y el proyecto opcional `DotFoundry.Hub`.
- **[seguridad.md](seguridad.md)**: Identity, OpenIddict (solo M2M), RBAC al estilo *permission sets*, dónde se aplica.
- **[autoalojamiento.md](autoalojamiento.md)**: montar una instancia propia con Docker Compose y Caddy (o con otro proxy, o
  sin Docker), qué guardar, cómo actualizar y qué pide la licencia MPL-2.0.
- **[despliegue.md](despliegue.md)**: Docker Compose en Coolify y la tabla de variables de entorno.
- **[errores.md](errores.md)**: catálogo de códigos `DF` del compilador de metadatos y del analizador.
- **[ejemplos.md](ejemplos.md)**: las cinco extensiones de ejemplo Northwind (CRM, soporte, proyectos, reservas,
  suscripciones), publicadas en DotFoundry-samples y copiadas en `tests/Fixtures/` para las pruebas, qué parte del SDK ejercita cada una y la lista de huecos del framework para decidir los siguientes pasos.
- **[idiomas.md](idiomas.md)**: idioma y región por usuario, catálogos de traducciones, qué se traduce solo, `T("…")`,
  el aviso `DF0092` y la herramienta `dotfoundry-translations`.
- **[pruebas-extensiones.md](pruebas-extensiones.md)**: el kit `DotFoundry.Testing` para quien escribe extensiones: entorno
  con PostgreSQL, sesiones con usuario y permisos, fichas y listas sin interfaz, acciones, jobs, eventos y los códigos
  `DF0300`–`DF0309`.
- **[desarrollo.md](desarrollo.md)**: entorno local, pruebas xunit y recorridos de Playwright, convenciones, los tres repositorios, cómo
  publicar los paquetes NuGet (workflow por etiqueta con Trusted Publishing) y cómo mantener esta documentación.
- **[agents/](agents/)**: configuración de las skills de agentes (issues en `.scratch/`, etiquetas de triaje, glosario y ADR).

Otros documentos fuera de `docs/`: [`README.md`](../README.md) (presentación y hoja de ruta),
[`LICENSE`](../LICENSE) (MPL-2.0), [`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md),
[`CONTRIBUTING.md`](../CONTRIBUTING.md), [`SECURITY.md`](../SECURITY.md),
[`CLAUDE.md`](../CLAUDE.md) (reglas para quien trabaja en el código, incluidas las sesiones de Claude),
[`tests/e2e/README.md`](../tests/e2e/README.md) (recorridos en el navegador) y
[`templates/DotFoundry.Extension/README.md`](../templates/DotFoundry.Extension/README.md) (plantilla de extensión).

## Mantenimiento

La documentación se actualiza **en el mismo PR** que el cambio que describe (Shiruka, 12/10/2026). La regla y la lista de
qué documento toca cada tipo de cambio están en [desarrollo.md](desarrollo.md#mantener-la-documentación) y en `CLAUDE.md`.
