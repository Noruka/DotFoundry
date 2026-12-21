# Extensiones de ejemplo: apps SaaS con DotFoundry

[English](../samples.md) · **Español**

Las extensiones de ejemplo se publican en su propio repositorio,
[DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) (04/12/2026: tres repositorios, el código
de DotFoundry, los ejemplos y la plantilla de extensión). Allí referencian el paquete `DotFoundry.Sdk` de NuGet, como
cualquier extensión. Este repositorio guarda una **copia de prueba** en `tests/Fixtures/` con referencias a los
proyectos de `src/`: las pruebas del núcleo y los recorridos de `tests/e2e` las usan para ejercitar el framework entero,
y no se publican.

Cinco extensiones, `Northwind.*`, construyen apps SaaS de dominios distintos con solo el SDK, para validar hasta dónde
llega el framework (15/10/2026: «la idea es poder crear casi cualquier tipo de app web SaaS con este
framework»). No son la muestra didáctica (esa sigue siendo `Acme.Customers`, con `Fabrikam.Vehicles` para la fase 3):
son apps completas que se apoyan unas en otras, con datos de partida, permisos, jobs y un Role Center por perfil. Lo que
no se pudo hacer con el SDK está en [Huecos del framework](#huecos-del-framework).

## Mantener las dos copias

Un cambio del framework que obliga a tocar una muestra (una API que cambia, un hueco que se cubre) se hace en
`tests/Fixtures/` en el mismo PR, y el mismo cambio va a DotFoundry-samples cuando se publique la versión de los paquetes
que lo trae: allí se sube `DotFoundryVersion` en `Directory.Build.props` y se copian los archivos de la muestra (los
`.csproj` no se copian, porque allí referencian el paquete). Una muestra nueva entra en los dos sitios. La copia de
prueba puede llevar más de lo que enseña la publicada si una prueba lo necesita, nunca menos.

## Estructura del proyecto

Todos los ejemplos siguen la [estructura del proyecto de extensión](sdk/create-extension.md#estructura-del-proyecto): un objeto
por archivo, una carpeta por tipo de objeto y el tipo en el nombre del archivo (`Tables/Account.Table.cs`,
`Pages/AccountCard.Page.cs`, `PageExtensions/AccountCardSupport.PageExt.cs`, `Widgets/OpenTicketsCue.Widget.cs`…), todos
en el espacio de nombres raíz del proyecto. Cada uno trae su traducción al español en `Translations/{ensamblado}.es.json`.

## Cómo se cargan

Ninguna muestra viene con el host (25/11/2026: «prefiero que sea una extensión de sample y ya la instalarán si
quieren»): un entorno nuevo solo tiene lo del sistema, y su inicio es el del administrador, con información técnica del
entorno. Las muestras, `Acme.Customers` incluida, se instalan como cualquier extensión:

- **Empaquetar**: en DotFoundry-samples, `dotnet build -c Release` genera el `.nupkg` de cada una en
  `<muestra>/bin/Release` (`GeneratePackageOnBuild`). Aquí, `dotnet build -c Release tests/Fixtures/Northwind.Crm` y
  después `dotnet pack -c Release --no-build tests/Fixtures/Northwind.Crm -o <carpeta>`; un `dotnet pack` sin compilar
  antes no encuentra el ensamblado.
- **Instalar**: «Upload» en la página *Extensions* del entorno, esperar a que el paquete quede *Valid* e «Install». El CRM
  va antes que el helpdesk y las suscripciones, que dependen de él; Fabrikam, después de Acme. Cada empresa recibe sus datos
  de partida al instalarse (cuentas `NW-1000`…, tickets, proyectos, reservas, planes y suscripciones). Lo prueba
  `tests/DotFoundry.Tests/SamplePackagesTests.cs` con las cinco.
- **Desarrollo y recorridos**: `tests/e2e/install-samples.mjs` (`npm run install-samples`, con el host de desarrollo
  arrancado) empaqueta las copias de prueba de Acme y las cinco Northwind y las instala en el entorno por defecto; se salta
  las que ya están instaladas.
- **Pruebas**: `tests/DotFoundry.Tests/SampleExtensionsTests.cs` (compilación del modelo y flujos de negocio contra PostgreSQL)
  y el recorrido `tests/e2e/samples.mjs` (listas, fichas, partes, diagramas, una acción de informe y los cinco Role
  Centers, ver [`tests/e2e/README.md`](../../tests/e2e/README.md)).

Cuando dos páginas de extensiones distintas tienen el mismo caption, la dirección lleva la extensión delante: la lista
de contactos del CRM está en `/northwind-crm/contacts` porque `Acme.Customers` también tiene «Contacts».

## Las cinco apps

| Extensión | App | Depende de | Perfil (Role Center) |
| --- | --- | --- | --- |
| `northwind.crm` | CRM: cuentas con jerarquía, contactos, oportunidades por etapas (y su embudo en kanban), actividades, previsión de ventas | — | `NW SALES` |
| `northwind.helpdesk` | Soporte: tickets con SLA por nivel y prioridad, agentes, mensajes, monitor de SLA | `northwind.crm` | `NW SUPPORT` |
| `northwind.projects` | Proyectos: tareas con dependencias, diagrama de dependencias, tablero de tareas, plan en Gantt, partes de horas, carga por persona | — | `NW PROJECTS` |
| `northwind.bookings` | Reservas: recursos con horario y días laborables, servicios con duración y margen, disponibilidad, check-in, calendario por recurso | — | `NW FRONT DESK` |
| `northwind.subscriptions` | Suscripciones: catálogo de planes compartido, seats, descuentos, consumo medido, facturación periódica, MRR, pruebas gratuitas | `northwind.crm` | `NW BILLING` |

Flujos entre extensiones que validan la fase 3:

- **Oportunidad ganada → cliente → prueba gratuita**: la acción *Mark won* del CRM pasa la cuenta a cliente y publica
  el evento de integración `OpportunityWon`; Subscriptions lo escucha y abre una prueba en el plan más barato.
- **Ticket resuelto → actividad en el CRM**: Helpdesk publica `TicketResolved` y su propio suscriptor escribe una
  `Activity` en la tabla del CRM.
- **La ficha de cuenta la amplían dos extensiones**: Helpdesk le añade la extensión de tabla `AccountSupport` (nivel de
  soporte), el grupo *Support* justo detrás de *General* (`AddAfter`) y la parte de tickets delante de la de contactos
  (`AddBefore`), y la acción *New ticket*; Subscriptions, la parte de suscripciones y la acción *Start trial*. Las dos impiden borrar una cuenta con tickets abiertos o suscripciones vivas
  (`OnBeforeDelete` sobre la tabla de otra extensión).
- **Páginas compuestas** (25/11/2026): la lista de oportunidades del CRM pone debajo de la tabla una fila con las
  actividades de la oportunidad seleccionada y un resumen (`Content`, `Row`, `Span`) y las estadísticas de su cuenta en
  el panel izquierdo (`Start`); la ficha de cuenta tiene en el panel derecho los datos del contacto elegido en su
  subpágina de contactos (`FromPart`).

## Qué ejercita cada parte del SDK

| Capacidad | Dónde |
| --- | --- |
| Claves compuestas, de enumerado y autoincrementales | `SlaPolicy` (nivel + prioridad), `ResourceService`, `TaskDependency`; `Ticket`, `Booking`, `Subscription`… con `[AutoIncrement]` |
| Relaciones (con `OnDelete` SetNull y Cascade, autorrelación, entre extensiones, hacia tabla compartida) | `Account.ParentNo`, `UsageRecord.SubscriptionNo`, `Ticket.AccountNo`, `Subscription.PlanCode` |
| Relaciones con filtro y condicionales, renombrar registros (03/12/2026) | `Opportunity.ContactNo` (solo contactos de la cuenta, `Where((x, c) => c.AccountNo == x.AccountNo)` en `ITableRelations<Opportunity>`), `Activity.RelatedNo` (cuenta u oportunidad abierta según *Related To*); la clave de una cuenta o una oportunidad se cambia en su ficha |
| Campos calculados Sum, Count, Exist, Average, Min, Max, Lookup con filtros de campo y constantes | `Account` (pipeline, ganado, media, última actividad), `Project` (progreso, horas), `Subscription` (facturado, pendiente, consumo sin facturar) |
| Tabla compartida entre empresas | `Plan` (`DataPerCompany = false`), sembrada por la instalación por entorno |
| `[Flags]`, insignias por `[Style]`, hora, estrellas, color, imagen, texto enriquecido, deslizador, contador, grupo de botones | `Resource.WorkingDays`, estados de todas las tablas, `Booking.StartTime`, `Account.Rating`, `Service` |
| Lista, ficha (Cards, FastTabs, Tabs), ListPart, FactBox, diagrama en capas y jerárquico | todas; `AccountHierarchy` (`Parent`), `TaskDependencyDiagram` (enlaces editables) |
| Calendario, kanban y Gantt | `BookingCalendar`, `OpportunityPipeline`, `TaskBoard` (con orden y límite), `ProjectGantt` (con dependencias) |
| Totales de lista, gráficos por periodo, indicadores comparados y páginas incrustadas (13/11/2026) | lista de oportunidades (`Total()` de importe y ponderado, media de probabilidad), oportunidades de una cuenta (`ShowCount()`), *Won by month* (`GroupBy(ClosedOn, DatePeriod.Month)`), *Won this month* con `Compare()`; `AccountCard` y `AccountHierarchy` incrustables con las acciones de API `embedLink` y `hierarchyLink` |
| Búsqueda, drill-down y lookup (03/12/2026) | En `Acme.Customers`: `Customer` con `LookupPage = typeof(CustomerList)` (la lista completa del lookup de la factura) y `SalesInvoice` con `DrillDownPage = typeof(SalesInvoiceList)` (lo que abren *Balance* e *Invoice Count*) |
| Consultas declarativas (03/12/2026) | En `Acme.Customers`: `CustomerSales` (clientes no bloqueados unidos a sus facturas, por año, con importe y número de facturas y un campo de filtro de fecha), su lista *Customer Sales* con drill-down a las facturas, el gráfico *Sales by year* del Role Center y la API `acme/sales/v1.0/customerSales` |
| Correo saliente (03/12/2026) | `CrmSetup.EmailAccount` (`[EmailAccountCode]`, grupo *Email* de *CRM Setup*) y la acción «Send welcome email» de `AccountCard`: encola un correo HTML con la cuenta como origen en el buzón elegido (o el por defecto) y apunta una actividad |
| Diálogos y triggers de página (03/12/2026) | *My Opportunities* (`IOnOpenPage`: filtro oculto por el comercial y *Closed = No* por defecto); `OpportunityCard`: `IOnNewRecord` (comercial y cierre a un mes), `IOnQueryClosePage` (pregunta si se sale sin importe), «…» del título (`AssistEdit` con `StrMenuAsync`), *Move to stage* (`StrMenuAsync<OpportunityStage>`), *Mark as won* que pregunta si no hay importe y *Compact view*/*Full view* con `[PageState]` y `Visible(nameof(IsFull))` ([diálogos y triggers](dialogs-triggers.md)) |
| Asistentes y diarios (03/12/2026) | CRM: el asistente *Set up CRM* (`CrmSetupWizard`, estado virtual `crm_setup_wizard`, pasos con `Validate`, uno opcional con `When`) desde la acción «Setup wizard» de *CRM Setup*; Projects 1.2: el diario *Time Journal* (`TimeJournal`, lotes `time_journal_batch` con «DEFAULT» creado al abrir, total de horas) cuya acción *Post* pasa las líneas a partes de horas y vacía el lote |
| Ayuda emergente de campos, texto de la página, búsquedas y fichas modales desde código (20/12/2026) | Projects: `[ToolTip]` en `Project.Manager`, `BudgetHours` y `HourlyRate`, `AboutText` en `ProjectCard`; *Copy tasks from…* en la ficha de proyecto (`LookupAsync<ProjectList, Project>` con un filtro fijo) y *Project details* en la ficha de tarea (`RunModalAsync<ProjectCard, Project>`) ([diálogos y triggers](dialogs-triggers.md#elegir-filas-y-abrir-una-ficha-desde-código)) |
| Notificaciones (20/12/2026) | Projects: estimar tareas por encima del presupuesto del proyecto muestra un aviso de página (un suscriptor `OnAfterValidate` de `EstimateHours`, `Dialog.Notify`/`Recall`) con *Open project* y *Raise the budget* (`RaiseBudgetToEstimates`, un `INotificationHandler`). Helpdesk: *Assign to…* en la ficha de ticket elige un agente y le envía un mensaje (`INotifications`), y el trabajo del monitor de SLA avisa al agente de cada ticket que incumple ([Notificaciones](sdk/notifications.md)) |
| Registro de cambios (20/11/2026) | `AccountCard` con `card.ChangeLog()`: el FactBox *Change Log* con los últimos cambios de la cuenta |
| Inserción en línea (`DelayedInsert`) | actividades, mensajes de ticket, servicios de un recurso, consumo, partes de horas, matriz de SLA; en ficha, la de cuenta del CRM (se numera e inserta al añadir el primer contacto o al salir) |
| Acciones de página en todas las áreas, con confirmación, destructivas, con servicios inyectados, asíncronas | p. ej. *Advance stage*, *Escalate*, *Free slots today* (`IAvailability`), *Run billing now* (`IJobScheduler`), *Mark paid* |
| Extensiones de tabla y de página | `AccountSupport`, `AccountCardSupport`, `AccountListSupport`, `AccountCardSubscriptions` |
| Suscriptores de tabla (antes/después de insertar, modificar, borrar, validar) y eventos de integración | `TicketEvents`, `TaskEvents`, `BookingEvents`, `SubscriptionEvents` |
| Instalación por entorno y por empresa, upgrade con etiquetas | los cinco `*Lifecycle` |
| Servicios propios (`IExtensionStartup`) y reloj del host (`TimeProvider`) | `IPipelineForecast`, `IWorkloadService`, `IAvailability`, `IBillingEngine` |
| Jobs recurrentes y bajo demanda | `sla-monitor`, `mark-no-shows`, `billing-run`; en Fabrikam, `add-daily-mileage` con reintentos (`MaxAttempts = 3`, 5 minutos) y el parámetro declarado `km` ([cola de trabajos](job-queue.md), 03/12/2026) |
| Filtros: vistas, condiciones de FlowField, `[FlowFilterField]`, fechas relativas en widgets | vistas *Open*/*Overdue* de tareas, oportunidades y tickets; `Agent.OpenTickets`; `Project.DateFilter`; indicadores «vencidas» con `<t` |
| Conjuntos de permisos en código | diez, dos por app (completo y de lectura o de mostrador) |
| Role Centers con indicadores, listas, gráficos y enlaces | uno por perfil |

## Lo que se arregló en el framework

Huecos pequeños que aparecieron al escribir las apps y se corrigieron en el mismo PR:

- `IDataContext.Add` asigna el `SystemId` al añadir: sembrar dos filas nuevas en la misma transacción chocaba en EF Core
  (la clave alternativa `SystemId` valía `Guid.Empty` en las dos hasta guardar).
- El código de extensión recibe el `TimeProvider` del host (antes, siempre `TimeProvider.System`; las pruebas con
  `FakeTimeProvider` no movían el reloj de los jobs ni de los suscriptores).
- Un campo o una columna añadidos con `PageExtension` admiten las mismas opciones que en la página propia (`Help`,
  `Placeholder`, `Range`, `Mask`, `Importance`, `FullWidth`, `Style`).
- `SecurityBootstrap` arranca antes que los entornos: en una base nueva, sincronizar los conjuntos de permisos de una
  extensión fallaba porque `dotfoundry_security` aún no existía, y el entorno `production` no se creaba.
- `System.Security.Cryptography.Xml` fijado a 10.0.13 en las pruebas (la 10.0.11 que llegaba de forma transitiva tiene
  un aviso de seguridad y la restauración fallaba).

## Huecos del framework

Lo que una app SaaS típica necesita y el SDK no da hoy, con el apaño que usan las muestras. Ordenado de más a menos
impacto según lo visto; elegir cuáles se abordan es decisión del mantenedor.

1. **Notificaciones** (~~correo saliente~~ cubierto el 03/12/2026: buzones del entorno y `IEmail`, ver
   [Correo saliente](email.md); el CRM manda el correo de bienvenida). Sigue sin haber avisos dentro de la app.
2. ~~**Páginas públicas o de cliente final.**~~ Cubierto (15/10/2026): `[Page(Access = PageAccess.Public)]` abre una
   ficha (formulario de alta) o una lista de solo lectura sin sesión en `/{tenant}/{entorno}/public/{página}`, con el rol
   Anonymous y límites por IP. Helpdesk tiene el formulario «Open a ticket» y Bookings el catálogo «Our services»
   (`SourceTableView` con `Online`), cada uno con su conjunto de permisos para el rol. Un portal con cuenta de cliente
   final (ver mis facturas) sigue pendiente: necesita usuarios externos.
3. ~~**Informes.**~~ Cubierto (13/11/2026, [informes](reports.md)): `[Report]` con dataset, opciones, petición con
   vista previa, PDF y Excel, segundo plano con bandeja y `[PageReport]`. El CRM tiene *Sales Pipeline* (opciones,
   agrupado, totales, abierto desde las cuentas) y *Account List* (diseños por defecto); Subscriptions imprime la factura
   desde su ficha y su lista. Quedan por hacer con informes el de SLA del helpdesk y el parte de horas de proyectos.
   Toda lista de las muestras exporta e importa Excel sin declarar nada (20/11/2026, [Excel y copiar empresa](sdk/excel-copy-company.md#excel-desde-las-listas)).
4. **Integraciones salientes y webhooks.** Las llamadas salientes están cubiertas (03/12/2026): `IOutboundHttp` (cualquier
   host público, sin declararlo) y la clave del servicio en un campo `[Secret]`. Faltan los webhooks de entrada (un aviso de
   Stripe o de un calendario externo). La entrada para terceros (BI, otro sistema) ya está: páginas API por
   OData v4 (15/10/2026), con muestra en `Northwind.Crm/Pages/AccountApi.Page.cs`.
5. ~~**Vistas de calendario, kanban y línea de tiempo.**~~ Cubierto (15/10/2026): `CalendarPage<T>`, `KanbanPage<T>` y
   `GanttPage<T>` sobre el Scheduler, el Sortable y el Gantt de Blueprint. Bookings tiene el calendario de reservas por
   recurso («Booking Calendar»), CRM el embudo por etapa («Sales Pipeline») y Projects el tablero de tareas («Task
   Board», con el nuevo `BoardOrder`) y el plan con dependencias («Project Plan», con el nuevo `StartDate`; la versión
   1.1 de la muestra los rellena al actualizar). Sin calles (swimlanes) en el kanban todavía.
6. ~~**Filtros de campo calculado más ricos.**~~ Cubierto (15/10/2026): condiciones de FlowField como `t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed`
   con toda la sintaxis de filtros, filtros por otro campo calculado y campos `[FlowFilterField]`. Las copias booleanas
   (`is_open`, `completed`, `upcoming`, `from_completed`, `overdue`) están marcadas `[Obsoleted(Removed)]` y se calculan en
   memoria.
7. ~~**Filtros relativos de fecha en widgets y vistas.**~~ Cubierto (15/10/2026): `Where(campo, "<t")` en widgets y
   diagramas y vistas de lista (`list.View`). Los jobs `flag-overdue-tasks` y `flag-overdue-opportunities` ya no existen.
8. ~~**Series numéricas.**~~ Cubierto (15/10/2026): `[NumberSeries]`, `INumberSeries` y las páginas de series. Las cuentas y
   oportunidades del CRM se numeran con las series `NW-ACC` y `NW-OPP` de su configuración.
9. ~~**Datos adjuntos y archivos.**~~ Cubierto (15/10/2026): `card.Attachments()` (FactBox de adjuntos por registro) y
   campos `[Media]` con los bytes en el almacenamiento del entorno (su base de datos por defecto). Los tickets del helpdesk llevan
   adjuntos (ficha y lista) y los agentes, foto (`Agent.Photo`).
10. ~~**Ganchos de tabla con acceso a datos.**~~ Cubierto (15/10/2026): `OnInsertAsync`, las reacciones `OnChange`… reciben un
    `IDataContext` y `GetAsync`/`FindAsync` leen por clave. `Booking` ya calcula hora de fin, precio y confirmación en sus
    ganchos; la disponibilidad sigue en un suscriptor porque usa un servicio inyectado.
11. ~~**Usuario actual ↔ registro.**~~ Cubierto (15/10/2026): código de usuario (`ICurrentUser.UserCode`), campos
    `[UserCode]` y el filtro `%me`. El agente del helpdesk lleva su usuario, «Assign to me» lo busca por él (y por el
    correo o el nombre si ningún agente lo tiene) y la lista de tickets tiene la vista *My tickets*.
12. ~~**Campos calculados en extensiones de tabla.**~~ Cubierto (15/10/2026): una `TableExtension` declara relaciones y
    campos calculados. El helpdesk añade a la cuenta del CRM su agente de soporte (relación), el e-mail del agente y los
    tickets abiertos (calculados), con la columna y la vista *With open tickets* en la lista de cuentas.
13. ~~**Visibilidad y edición dinámicas.**~~ Cubierto (15/10/2026): `Visible`/`Editable` por fila en campos, grupos,
    subpáginas y la página, y `Enabled`/`Visible` en las acciones. La ficha de oportunidad es de solo lectura cuando está
    cerrada, solo enseña *Closed On* si lo está y apaga *Mark as won*.
14. ~~**Ficha de configuración única (Setup).**~~ Cubierto (15/10/2026): `SetupTable` y `SetupPage<T>`; el CRM tiene
    `CrmSetup` (`/crm-setup`) con sus series y los meses hasta el cierre de una oportunidad nueva.
15. ~~**Valores calculados sin columna.**~~ Cubierto (15/10/2026): variables de página (`[PageVariable]` +
    `IAfterGetRecord<T>`). La lista de oportunidades enseña *Days to Close* y la ficha *Open Activities* sin guardarlos.
    `PeriodPrice`, `Mrr` y `EndTime` siguen guardados a propósito: se suman, se filtran o se comprueban en SQL.
16. ~~**Consultas y cambios pendientes.**~~ Cubierto (15/10/2026): las consultas de `IDataContext` guardan lo pendiente
    antes de ejecutarse; la facturación y *Mark paid* ya no llaman a `SaveChangesAsync`.
17. ~~**Idiomas.**~~ Cubierto (15/10/2026): idioma y región por usuario («My settings»), catálogos
    `Translations/{ensamblado}.{idioma}.json` con el inglés del código como clave, `T("…")` en los mensajes (aviso
    `DF0092`) y la herramienta `dotfoundry-translations`. Las cinco muestras traen su traducción al español; ver
    [Idiomas](languages.md).

Las cinco primeras son las que más cambian el tipo de app que se puede construir; las de la 6 a la 17 son mejoras del SDK
que quitan código repetido.
