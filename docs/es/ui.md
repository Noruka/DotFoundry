# Interfaz

[English](../ui.md) · **Español**

La UI es Blazor Interactive Server (sin prerender: `InteractiveServerRenderMode(prerender: false)`, así ninguna lista se
carga dos veces) con componentes de **Blazor Blueprint 4.1**. Vive en la biblioteca Razor `src/DotFoundry.UI`; el host
`DotFoundry.Host.Web` solo aporta `App.razor` y `Program.cs`. Nada se escribe por entidad: las páginas nacen de los metadatos.

## Reglas de la interfaz

Decisiones (10/10/2026), también en `CLAUDE.md`:

- **Solo componentes de Blazor Blueprint (`Bb*`)**, usados como dice su documentación (el MCP de Blueprint es la fuente de
  verdad). Nada de HTML ni CSS propio: texto con `BbTypography*`, listas con `BbItem*`, barras con `BbButtonGroup`,
  iconos en `BbAvatar`/`BbItemMedia`. Los únicos elementos sueltos admitidos son contenedores de reparto
  (`<div class="flex …">`, `<main>`, `<footer>`) con utilidades de Tailwind.
- **Hojas de estilo permitidas**: `wwwroot/css/theme.css` (variables del tema, claro en `:root` y oscuro en `.dark`,
  OKLCH, compatible con tweakcn; se carga antes de `blazorblueprint.css`) y `wwwroot/css/app.css` (utilidades de
  Tailwind compiladas; se carga después para que la capa `utilities` gane a `bb-utilities`). Única excepción aceptada: la
  hoja estructural de Z.Blazor.Diagrams (ver [Diagramas](#diagramas)). La vista previa del PDF de un informe va en un
  `iframe` (19/10/2026; ver [Informes](#informes)). Un icono de extensión (un SVG de su carpeta `Icons/`, saneado al
  compilar el modelo) lo escribe `Shared/AppIcon` como SVG en línea, porque Blueprint no tiene un componente para un
  icono cualquiera (16/12/2026; ver [Iconos](sdk/icons-personalization.md#iconos)).
- Las clases `bb:` son internas de la librería y no se usan en el marcado de la app. Para cambiar el aspecto se cambian
  las variables del tema, no los componentes.
- **Toda la anchura de la pantalla**: ni el shell ni las páginas llevan `max-w-*`.
- Sin menú lateral: el **Command** (`Ctrl+K`) busca páginas.
- **Pantallas pequeñas y accesibilidad** (21/12/2026, revisión de diseño con un suelo de comprobaciones objetivas):
  - Por debajo del punto `lg` (1024 px) los paneles laterales (filtros, panel izquierdo, FactBoxes, inspección de la
    página) se apilan debajo o encima del contenido a todo el ancho en lugar de aplastarlo (`flex-col lg:flex-row`); por
    debajo de `sm` (640 px) la barra de acciones se desplaza en horizontal en lugar de partirse, la cabecera muestra el
    icono de la marca y un botón de búsqueda cuadrado, y el tamaño de texto pequeño es de 16 px (un bloque de variables
    con media query al final de `theme.css`; los campos de Blueprint ya lo hacen).
  - Las zonas táctiles miden al menos 44×44 px por debajo de `sm` (`max-sm:size-11` / `max-sm:h-11` en los botones de
    la cabecera, las migas, la estrella de favoritos, los botones de plegar y la barra lateral del Admin center); el
    escritorio conserva su densidad.
  - Contraste: texto al menos 4,5:1; bordes de campos (`--input`), colores de gráficos e iconos al menos 3:1, en los
    dos modos.
  - Los iconos de `LucideIcon` son decorativos y llevan siempre `aria-hidden="true"` (los nombra el texto o el
    `AriaLabel` del botón); los de extensiones también. Los títulos de tarjeta dicen su nivel con `As`: `h1` para el
    único título de una página de cuenta o pública, `h2` para grupos, FactBoxes y paneles bajo el `h1` de la página.
    `BbItemGroup` lleva `role="group"`, porque el rol `list` de Blueprint exigiría elementos de lista que `BbItem` no
    pinta.
  - Los espacios siguen la escala 4/8/12/16/24/32/48 (`gap-6` entre el contenido y sus paneles).

### Compilación de Tailwind

`tools/tailwind` (`npm install` una vez; `npm run build`) escanea los `.razor` y `.cs` de `DotFoundry.UI` y genera
`src/DotFoundry.UI/wwwroot/css/app.css`. `dotnet build` lo regenera solo si los paquetes de npm están instalados. El
`app.css` generado **va en el repositorio** porque la imagen Docker no tiene Node: tras añadir utilidades nuevas, compílalo
y súbelo. Las utilidades se escriben sin prefijo (`class="flex gap-4"`).

### Tema y marca

El tema por defecto es **Ember** (brasa) (25/11/2026): brasa (`--primary`, naranja hierro al rojo, `oklch(0.53 0.15 50)` en
claro y `oklch(0.72 0.16 50)` en oscuro) sobre piedra cálida en claro y yunque en oscuro, gráficos en brasa, acero,
ocre, pátina y ciruela, radio de 0,375 rem y sombras teñidas. Todo son variables de `theme.css`, compatibles con tweakcn:
quien quiera otro aspecto cambia las variables. La fuente es **Inter** (licencia OFL), servida desde
`wwwroot/fonts/` con `@font-face` en el propio `theme.css` y la primera de `--font-sans`; la misma que incrustan los
informes.

La cabecera, la pantalla de inicio de sesión, las páginas públicas y el título de la pestaña enseñan la marca de la app
(`DotFoundry.Runtime.Branding.BrandingOptions`, sección `DotFoundry:Branding`). El personal de la plataforma puede
cambiar cada valor, y los colores del tema, desde el Admin center (ver [Marca desde el Admin center](#marca-desde-el-admin-center)):

| Clave | Por defecto | Qué hace |
| --- | --- | --- |
| `AppName` | `DotFoundry` | Nombre en la cabecera y en el título del navegador (en las páginas públicas, si no hay empresa) |
| `Subtitle` | «Platform», traducido | Línea pequeña bajo el nombre; vacía, no se pinta |
| `Icon` | `anvil` | Icono de Lucide (nombre de `LucideIcon`) sobre el color primario |
| `Favicon` | vacío | Icono propio de la pestaña: dirección de un `.svg`, `.png` o `.ico` (en el `wwwroot` del host, con barra delante, o una URL completa). Vacío, se dibuja con `Icon` |
| `AppleTouchIcon` | vacío | Icono de 180×180 para la pantalla de inicio de iOS; vacío, el de `Favicon` o el de DotFoundry |
| `IconBackground` | `#ad4a00` | Fondo del icono dibujado y `theme-color` (barra del navegador en el móvil): el primario de Ember |
| `IconForeground` | `#fcfaf7` | Trazo del icono dibujado |

**Icono de la pestaña** (25/11/2026; `Branding/Favicon` y `Branding/FaviconLinks` en DotFoundry.UI). Sin `Favicon`,
`/favicon.svg` dibuja el icono de `Icon` en `IconForeground` sobre un cuadrado redondeado de `IconBackground`, el mismo
dibujo que la cabecera, así que cambiar el icono o los colores de la marca cambia también la pestaña. Para los navegadores
que no leen SVG vienen hechos `wwwroot/favicon/favicon.ico` (16, 32 y 48 px) y `apple-touch-icon.png` (180 px, sin
redondear: iOS recorta), solo con el icono por defecto (`EffectiveBranding.UsesDefaultIcon`): con otro icono o colores no se
anuncian, `/favicon.ico` pasa al SVG y `/apple-touch-icon.png` no existe salvo que se configure `AppleTouchIcon`. Con
`Favicon` se usa solo ese archivo y las tres direcciones llevan a él. `FaviconLinks` pinta los `<link>` en el `<head>` de
`App.razor` con barra delante (la `<base>` es el prefijo del entorno), y las tres direcciones son anónimas. Si cambia el
dibujo por defecto, se regeneran los archivos de `wwwroot/favicon` (la prueba `FaviconTests` comprueba que el SVG copiado
coincide con el dibujado).

#### Marca desde el Admin center

*Branding* (`/admin/branding`, `PlatformBrandingCard` sobre la tabla virtual `PlatformBranding`; 04/12/2026) permite al
personal de la plataforma (superadministradores y técnicos; los propietarios no la ven) cambiar el aspecto de toda la
instancia sin volver a desplegar. Se guarda en el plano de control (`dotfoundry_control.instance_branding`, una tabla de
configuración) y cada campo vacío mantiene la configuración del host, que la ficha enseña al lado:

| Campo | Qué hace |
| --- | --- |
| App name, Subtitle, Hide subtitle | Sustituyen `AppName` y `Subtitle`; *Hide subtitle* enseña solo el nombre |
| Icon | Nombre de un icono de Lucide; tiene que existir (`DF0400`) |
| Icon background, Icon color | Los colores del icono dibujado de la pestaña (`#rrggbb`). Vacíos: el color principal y blanco o casi negro, el que más contraste |
| Tab icon file | Como `Favicon`: un archivo del host (`/brand/icon.svg`) o una dirección `https` |
| Primary color, Primary color (dark mode) | `#rrggbb`. Ponen `--primary`, `--ring`, `--sidebar-primary`, `--sidebar-ring` y `--chart-1`, con `--primary-foreground` blanco o casi negro según el contraste. Sin el oscuro, el claro vale para los dos modos. Como el primario es también color de enlaces y del anillo de foco, uno que no llega a 4,5:1 contra la página se oscurece (modo claro) o aclara (modo oscuro) en pasos del 5 % hasta llegar (`ThemeVariables.Readable`); el icono dibujado conserva el color elegido |
| Theme variables | Cualquier otra variable del tema, pegada en el formato de los generadores de temas de shadcn/ui (tweakcn): bloques `:root { --nombre: valor; }` y `.dark { … }`. Van después del color principal. `--radius` no tiene efecto: el servicio de temas de Blazor Blueprint lo escribe en `<html>` |

`InstanceBrandingService` (singleton) compone la marca vigente (`EffectiveBranding`): configuración y, encima, lo del
Admin center. La guarda en memoria y la vuelve a leer cada minuto, así que las demás réplicas del host también recogen
un cambio. Los layouts, el icono de la pestaña y el emisor del autenticador la leen de ahí. El tema viaja en
`/branding/theme.css` (anónima), enlazada por `Branding/ThemeLink` justo después de `theme.css` solo cuando hay
variables; sus reglas no están en una capa CSS, así que ganan al tema de serie. Su dirección y la del icono dibujado
llevan la versión de la marca (`?v=`), así que los navegadores las vuelven a pedir tras un cambio. *Apply* recarga la
página; los demás usuarios ven el cambio al abrir o recargar una página. *Reset to defaults* vacía todos los campos.

Solo se aceptan propiedades personalizadas con valores simples (`ThemeVariables.Parse`): un nombre `--a-z0-9` y un valor
de letras, dígitos, espacios y `# % . , ( ) / + * - ' "`, sin `url(` (`DF0401`). Otros selectores, reglas o
declaraciones se rechazan y los bloques `@theme` se saltan, así que la hoja solo puede cambiar variables del tema.

El pie de las tres plantillas dice «Made with DotFoundry» («Hecho con DotFoundry»). En el shell de la aplicación
(`MainLayout`, usuarios con sesión) le sigue la versión de la plataforma (la de `DotFoundry.Sdk`, `DotFoundryVersion`, p. ej.
«Hecho con DotFoundry 0.6.0»); las plantillas de inicio de sesión y públicas no la muestran, para que un visitante anónimo
no conozca la versión exacta.

## Animaciones y actividad

Decisiones (24/12/2026): lo que se abre o se cierra encima o al lado de la página se anima en los dos sentidos, y lo que
tarda lo dice en el sitio donde se inició.

- **Los paneles laterales sobre la página** (Personalize, notificaciones, errores, visor de adjuntos) son
  `Shared/SidePanel`: un `BbDialog` colocado en el borde derecho que entra y sale deslizándose en 300 ms. No se usa
  `BbSheet`, porque desaparece de la página en cuanto se cierra. Quien lo usa lo mantiene pintado y cambia `Open`, para que
  se vea la salida.
- **Paneles y grupos**: `Shared/SidePane` anima su anchura y `Shared/FoldContent` la altura de los grupos de la ficha y los
  FactBoxes. Los dos desmontan su contenido al terminar la animación.
- **Los diálogos** abiertos con `DialogService.OpenAsync` añaden `.WithExit()` (`Shared/Motion`) a sus opciones. Los diálogos de confirmación
  y la paleta de `Ctrl+K` se cierran de golpe: Blueprint no ofrece animación de salida para ellos.
- **Los botones** que esperan pintan su icono con `Shared/BusyIcon`, que lo cambia por un spinner mientras `Busy`
  (`data-busy`); `Shared/RefreshButton` gira su propio icono (`data-refresh="running"`).
- **Carga**: `Shared/PageLoading` (`data-page-loading`) aparece solo pasados 200 ms, para que una página rápida no parpadee;
  los adjuntos y el registro de cambios pintan esqueletos.
- **Guardado**: `Shared/SaveStateBadge` en las fichas y las listas editables.
- Las animaciones son transiciones de Tailwind con `motion-reduce:transition-none`, o las propias de Blueprint. Un manejador
  que debe enseñar su estado antes de una espera larga llama antes a `StateHasChanged` cuando no es el manejador directo
  del clic.

## Shell

| Componente | Qué hace |
| --- | --- |
| `Shell/MainLayout` | Shell de los entornos: App Bar, selector de empresa (`data-session-switcher`, solo empresas, con «Manage companies» si se puede abrir, que se refresca con `EnvironmentRuntime.CompaniesChanged`), menú de usuario en el avatar (roles de la plataforma y del entorno, los entornos a los que se pertenece en `data-environment-switcher` con «Manage environments» si se entra en el centro de administración, «My settings», «Admin center», «Switch account», cerrar sesión), tema claro/oscuro |
| `Shell/AdminCenterLayout` | Shell del [centro de administración](admin-center.md) (`/admin`, 26/11/2026): `BbSidebar` con las secciones que se pueden abrir (`data-admin-section`), «Open environment» con los entornos de quien entra y su menú de usuario con el nivel; arriba, `BbSidebarTrigger`, el buscador y el modo oscuro |
| `Shell/CommandPalette` | `Ctrl+K`: las páginas con categoría de uso (`[Page(UsageCategory.Lists)]`…, o una propia de la extensión, `[Page<FleetCategory>]`) agrupadas por categoría (primero los grupos incorporados y después los de las extensiones, por caption), que solo se muestran cuando el usuario escribe (con la búsqueda vacía: Inicio, «Favorites», «Recent» y una pista), solo las que el usuario puede abrir (`TableService.CanOpen`: ejecutar la página y, si su tabla tiene origen, que el origen le dé acceso); las páginas sin categoría (las fichas) no aparecen. Arriba, los grupos «Favorites» y «Recent» del usuario (`PageBookmarkService`, leídos al abrirlo; la estrella `Shared/PageBookmark` de `PageHeader` marca una favorita y apunta la reciente) No hay grupo aparte para el sistema: extensiones, empresas, entornos, usuarios… salen en «Administration» como cualquier página |
| `Shell/PageInspector` | Inspección de página (`Ctrl+Alt+F1` o «Inspect page» del menú de usuario, solo con permiso de leer *Page Information*): un panel a la derecha de la página, en el mismo plano (un `Shared/SidePane` que se mantiene a la vista al desplazar la página, no un diálogo encima), con la página, su tabla y extensión, quién la extiende, los filtros y los campos del registro en curso. Lee el estado de `Services/PageInspection` (scoped) en cada render: `PageHost` fija la página, `CardView` y la `ListView` de la ruta dan su registro y sus filtros como funciones y lo sueltan al desmontarse; el inicio lo vacía. `PageInspection.Updated` hace que el panel abierto siga a la página: al seleccionar otra fila de una lista muestra los campos de esa fila. Ver [Tablas virtuales y de metadatos](sdk/virtual-tables.md#metadatos-e-inspección-de-página) |
| `Shell/NotificationBell` | La bandeja del usuario ([Notificaciones](sdk/notifications.md#notificaciones-de-usuario-inotifications)), antes del cambio de tema: un botón de icono `Ghost` (`data-notifications`, `bell` o `bell-dot`) con un `BbBadge` con las no leídas (`data-unread-count`), y un `Shared/SidePanel` a la derecha (`data-notification-inbox`) con las 50 últimas como `BbItem` (`data-notification`, `data-read`), «Open» (`data-notification-open`), «Mark as read» (`data-notification-read`) y «Mark all as read» (`data-mark-all-read`). `NotificationSignals` refresca el número en todas las pestañas del usuario cuando un mensaje se confirma o se lee en este proceso; la pestaña también vuelve a mirar al navegar y una vez por minuto. Un mensaje de otra empresa se abre pasando por el cambio de empresa (`SessionEndpoints.SelectUrl`). No se muestra sin código de usuario ni en el centro de administración |
| `Shared/NotificationBar` | Avisos de página ([Notificaciones](sdk/notifications.md#avisos-de-página-notify)), encima de la página en `MainLayout`: un `BbAlert` que se puede cerrar por aviso (`data-page-notification`) con su mensaje, su detalle y sus botones en un `BbButtonGroup` (`data-notification-action`, y «Don't show again», `data-notification-hide`, para un aviso con id). La barra se queda bajo la barra superior al desplazar la página. Escucha `DialogPresenter.Notified`/`Recalled`, se salta los ids que el usuario ocultó y se vacía al cambiar la dirección. Un botón que ejecuta un manejador primero hace que la ficha escriba sus cambios pendientes (`Services/PageRefresh.SaveAsync`) y usa `NotificationActionRunner`; si funciona, el aviso desaparece y `Services/PageRefresh` recarga la ficha o la lista |
| Aviso de modelo nuevo | Al instalar o quitar una extensión en el entorno (`EnvironmentRuntime.ModelReplaced`), `MainLayout` pinta un `BbAlert` con «Reload» (`data-model-replaced`): la página abierta sigue con el modelo anterior hasta recargar (03/12/2026) |
| `Shell/AccountLayout` | Layout de las páginas de cuenta (`/account/login`), con `[AllowAnonymous]` |
| `Routes.razor` | Fija la sesión (entorno y empresa) desde la dirección o las cookies y usa `AuthorizeRouteView`: toda página exige sesión; en el plano de control el layout es `AdminCenterLayout` |
| `Pages/Home` | `/`: el Role Center del perfil del usuario; en el centro de administración, lleva a `environments` |

## Direcciones y navegación

Cada página tiene su dirección legible (10/10/2026; sustituye a la antigua pila de `BbSheet`):

- Todas van bajo el prefijo del entorno, `/{tenant}/{entorno}/` (punto 2, 15/10/2026; ver `docs/es/environments.md`), que es la
  `<base href>` de la página: por eso `PageRoutes` devuelve direcciones **relativas** (`customers/C0001`, sin barra
  delante) y el inicio del entorno es `PageRoutes.Home` (`./`). Un enlace con barra delante saldría del entorno.
- `PageRoutes` construye y resuelve las direcciones: la lista por su caption (`customers`), la ficha con la clave en la
  ruta (`customers/C0001`), una ficha nueva (`customers/new`), filtros en la query con la sintaxis de filtros
  (`?Blocked=Yes&CreditLimit=..5000`). La extensión va delante solo si dos captions coinciden. Las antiguas
  `/page/{tipo}` y las direcciones sin prefijo redirigen al entorno recordado. Una página de configuración (`SetupPage<T>`) no lleva clave ni «new»: `/crm-setup` es su
  única fila, que `PageHost` crea con los valores por defecto la primera vez que se abre (si hay permiso de insertar);
  su ficha no tiene «New» ni «Delete» y en Ctrl+K sale con el icono de ajustes.
- El centro de administración vive bajo `/admin/` (26/11/2026, [admin-center.md](admin-center.md)):
  `EnvironmentAddress` lo reconoce como el plano de control y su base es `/admin/`. Una página del centro pedida dentro
  de un entorno (`/default/production/environments`) lleva a la misma bajo `/admin/` con recarga.
- Las direcciones antiguas de las pantallas de sistema (`/system/extensions`, `/system/users`, `platform-customers`,
  `platform-background-jobs`, `/my-settings`…) llevan a la página que las sustituye (`PageRoutes.MovedTo`, con `replace`). Si una subpágina se llama como una lista
  (los «Roles» de la ficha del usuario), la dirección es de la lista.
- `Pages/PageHost` es la ruta comodín `/{*Path}`: resuelve la dirección y la clave (`TableService.ListAsync` por los
  campos de la clave), comprueba el permiso de ejecución y pinta `ListView` (también los diarios), `CardView`, `WizardView`,
  `DiagramView`, `CalendarView`, `KanbanView` o `GanttView`. Un calendario, un kanban, un Gantt, un diario o un asistente
  tiene dirección de lista (`/booking-calendar`, `/time-journal?BatchName=DEFAULT`, `/set-up-crm`) y los primeros, con
  clave detrás, abren su ficha.
- Cuando varias listas comparten una ficha, `PageNavigation` deja el registro bajo la lista de la dirección actual
  (`PageRoutes.ListAt`); si no hay ninguna, `PageRoutes.ListFor` prefiere una que no se abra filtrada.
- `Services/PageNavigation` navega al abrir una fila, una página relacionada, un widget o «New», así que **atrás del
  navegador funciona** y los enlaces se comparten. «Back» vuelve por el historial si se llegó desde la app y a la lista si
  se entró por enlace directo.
- `Services/ListStates` recuerda el estado del grid de cada lista por circuito.
- Páginas públicas (`[Page(Access = PageAccess.Public)]`): `Pages/Public/PublicPageHost` en `public/{caption}` con el
  layout `Shell/PublicLayout` (sin cabecera de la app, el nombre de la empresa y el entorno). Una ficha es un formulario
  de alta hecho con los mismos `FieldEditor` (sin campos calculados, de sistema, autoincrementales ni de solo lectura) y
  un botón «Send» que inserta la fila y enseña su clave como referencia; una lista, un `BbDataGrid` paginado de solo
  lectura con el `SourceTableView` de la página. Ver [Páginas públicas](sdk/public-embedded-pages.md#páginas-públicas).

## Lista (`ListView`)

- `BbDataGrid` con `ItemsProvider`: `GridRequests` traduce la petición del grid a `ListQuery` para `TableService`.
- **Siempre paginada** (10/10/2026), por páginas de 10, 20, 50 o 100 o con desplazamiento infinito virtualizado en
  lotes de 50, según `ListBuilder.Paging`. Nunca se carga una tabla completa. Con desplazamiento infinito los filtros
  viven en un estado aparte (`_filterState`) y se ponen desde el panel, no desde la cabecera: Blueprint 4.1.0 virtualizado
  pinta «No results» sin pedir datos si su estado lleva algún filtro.
- Filtros, orden y selección en todo grid; «seleccionar todo» abarca todas las filas que cumplen los filtros.
- **Clic en una fila** (20/12/2026): un clic sin tecla selecciona solo esa fila (pasa a ser la fila en curso que siguen
  los paneles, los FactBoxes y la inspección de página) y no abre nada; Mayús+clic selecciona el rango desde la fila
  ancla y Ctrl+clic (Cmd en macOS) añade o quita una fila (`SelectionBehavior="Replace"` de Blueprint). La columna de
  casillas solo aparece mientras hay dos o más filas seleccionadas: el grid no quita una columna que sale de su
  marcado, así que `BbDataGridSelectColumn` se queda, plegada a ancho cero y con su contenido oculto. Mientras se edita
  la lista, el clic en una celda editable abre la celda y selecciona su fila (`SelectOnly`).
- **Abrir una fila** (20/12/2026): solo desde el enlace (`data-row-link`) de la columna clave (la primera columna clave
  visible, o el campo clave de `OpensCard`) o, si esa columna no está visible, de la primera columna visible
  (`ListView.LinkField`). El enlace solo ocupa lo que su texto: el resto de la celda selecciona la fila como cualquier otra; un drill-down usa siempre la primera columna visible. «Detail» en la barra abre la única fila
  seleccionada.
- **Solo lectura por defecto**; «Edit list» (icono lápiz de la barra, con permiso Modify) edita celda a celda
  (11/10/2026). El grid se dibuja como una hoja: celdas delimitadas de alto fijo (`SheetCell`, `SheetHeader`), las que no
  se pueden editar sombreadas, y un contorno en la celda editable (`data-edit-cell` con el título de la columna) bajo el
  puntero y en la abierta, cuyo editor no lleva recuadro propio, así que la fila no cambia de alto. Los botones de aceptar
  y cancelar de la celda abierta se ven en pantallas táctiles y, con ratón, solo al recibir el foco del teclado; el botón de edición que el grid pone en cada celda se oculta con una clase de celda (`[&>button]:hidden`, por
  eso el contenido de la celda va siempre envuelto), así que no hay lápiz por celda (20/12/2026): `EditMode=Cell`, borrador con `TableEntity.Clone()`, Enter u otra celda aceptan el valor y
  `CommitCellAsync` lo copia a la fila, que queda en `_modified`; la fila se escribe al salir de ella (17/10/2026:
  `LeaveLinesAsync` desde `EditCellAsync` hacia otra fila, dejar de editar, recargar, `BeforeRun` de las acciones, New y
  `RegisterLocationChangingHandler`) comprobando `SystemModifiedAt` (`ModifyRowAsync`): la fila se vuelve a leer con su
  versión, debe seguir teniendo el `SystemModifiedAt` que cargó la lista y se guarda con esa versión, así que un cambio de
  otra persona se rechaza con el error estándar (`DF0382`); Escape descarta. Borrar la selección también borra las filas
  solo si siguen teniendo el `SystemModifiedAt` que cargó la lista, y la ficha borra su fila solo con la versión que leyó. `ProvideAsync`
  conserva la instancia en memoria de una fila sin escribir al cambiar de página u ordenar, y `NavigationLock` pide
  confirmación al recargar o cerrar con filas sin escribir. El mismo `Shared/SaveStateBadge` de la ficha dice junto al
  título, o en la barra de acciones de una subpágina, si las filas están pendientes, escribiéndose, escritas o rechazadas
  (`data-rows-save-state`). En una subpágina, `RecordHost` (en cascada desde la ficha)
  escribe la cabecera antes de New, de abrir una celda o una línea y de una acción. Clave, calculados, variables, sistema y `ReadOnly` no se editan, ni las celdas
  que bloquean `list.Editable`/`Editable` de la columna (`RowEditable`).
- Variables de página: columnas sin orden ni filtro; `ProvideAsync` las calcula con `PageRecordsRunner` para el tramo
  pedido y `CommitCellAsync` las recalcula para la fila cambiada. Una columna con `Visible` deja la celda vacía en las
  filas que no lo cumplen.
- **Inserción en línea** con `[Page(DelayedInsert = true)]`: «New» añade una línea arriba del grid que se inserta al
  salir de ella. Ver [Páginas: direcciones, navegación y guardado](sdk/pages.md#inserción-en-línea-delayedinsert).
- **Drill-down** (03/12/2026): con `list.DrillDown<TLista, T>().Link(…)`, la primera columna es el enlace y pulsarlo
  navega a esa lista con los filtros de la fila en la dirección (`PageNavigation.OpenList`); un valor vacío filtra por `''`.
  Es lo que usan las listas sobre una [consulta](queries.md), que no tienen ficha ni «New», «Edit list» o «Delete»
  (`TableService.Can` solo da lectura).
- **Búsqueda** (03/12/2026, punto 4.1 del repaso): la lupa de la barra (en la sección de los filtros, delante de «Filters» y sin
  separador, para que la barra quepa en una fila a 1280 px; no la hay en las subpáginas, y con filas marcadas solo se ve si ya está abierta) abre un `BbInputGroup` con `BbInputGroupInput` (`UpdateTiming.Debounced`, 300 ms); Escape o la «x» la vacían y la
  cierran. El texto busca a la vez en los campos de `SearchIn` o, sin él, en las columnas visibles que se pueden buscar
  (`FieldMetadata.IsSearchable`): contiene en los textos, el valor de enumerado cuyo nombre visible lo contiene, y
  igualdad en números, fechas y sí/no cuando el texto se lee como ese tipo. Viaja como un filtro más
  (`ListFilter.Search`), así que el recuento, «Filtered», «seleccionar todo», borrar, las acciones, Excel y los totales
  lo respetan. No va en la dirección (respuesta aceptada del plan): `ListStates.KeepSearch` lo recuerda al volver
  de una ficha en el mismo circuito. `list.Searchable(false)` quita la lupa.
- **Enlaces de drill-down** (punto 4.2): el valor de un FlowField es un botón `Link`
  (`Pages/DrillDownValue`, `data-drill-down`) en las celdas, la cabecera de los FastTabs, los FactBoxes y la ficha de
  solo lectura; pulsarlo abre la lista de la tabla origen filtrada por las partes de su condición para esa fila
  (`FlowFields.DrillDownFilters`, `Services/DrillDowns`, `PageNavigation.OpenList`), con los filtros en la dirección. La
  lista es `[Table(DrillDownPage = …)]` o la primera lista de la tabla; sin permiso para abrirla o leer la tabla, el valor
  se pinta sin enlace.
- **Lista completa del lookup** (punto 4.3): junto al desplegable de una relación, un botón (icono lista,
  `data-full-list`, «Select from full list») abre `Pages/LookupDialog`: la lista de `[Table(LookupPage = …)]` (o la del
  drill-down) en modo selección (`ListView.Picking`: sin cabecera, acciones, FactBoxes ni edición; una fila marcada,
  doble clic o «OK» la eligen) con los filtros de la relación activa como fijos. Lo elegido entra como si se hubiera
  escogido en el desplegable. «New» solo aparece si esa lista inserta en línea (`DelayedInsert`). En una celda de la
  lista en edición (`FieldEditor Compact`) el botón no sale: el desplegable necesita el ancho de la columna.
- **Diario** (`WorksheetPage<T>`, 03/12/2026): `ListView` con `Page.Kind == Worksheet`. Siempre en edición (sin el
  icono «Edit list»); el lote es el filtro de su campo en la dirección, que `ListView` aparta de los filtros del panel
  (`_gridFilters`) y suma a los fijos con el del usuario (`WorksheetService.Filters`); sin lote, `OpenBatchAsync` va al
  último del usuario o al primero con `PageNavigation.Replace`. El selector de lotes es un `BbSelect` dentro de la sección
  «filters» (`data-batch`); elegir otro escribe las líneas en curso y navega a su dirección. «New» añade la línea al final
  (`_lines.Add`, después de las de la base en `ProvideAsync`, pasando a la última página) con `WorksheetService.Prepare`;
  al insertarse deja de ser de memoria. Las acciones llevan el lote en `ActionTarget.Batch`/`BatchKey`.
- **Ancho de las columnas** (04/12/2026): Blueprint dibuja la tabla con `table-fixed` y `w-full`, así que una columna sin
  ancho solo recibía una parte del espacio sobrante y su contenido se cortaba sin scroll horizontal. Ahora toda columna
  tiene ancho: el del usuario (personalización), si no el de la página (`list.Column(…).Width(px)`), si no uno calculado por
  `Services/ColumnWidths` a partir del título y del tipo de valor (texto por su `MaxLength`, fechas, números, enumerados por su
  texto más largo; entre 80 y 360 px). Si los anchos caben, la tabla los estira hasta llenar la tarjeta; si no caben, la
  tabla es más ancha que la tarjeta y su contenedor tiene scroll horizontal. Las celdas son `truncate` (puntos suspensivos si
  el valor es más largo que la columna). Toda lista se redimensiona arrastrando el borde de una cabecera (`Resizable`,
  `MinColumnWidth` 80); el ancho se guarda para el usuario salvo si la página no es personalizable o la lista está eligiendo
  un valor. En una celda editable, toda la celda abre la edición. Recorrido: `tests/e2e/columns.mjs`.
- **Barra de totales** (`Shared/ListTotals`, 13/11/2026): bajo el grid, dentro de la misma tarjeta, un `BbItem` por columna
  con `Total()` (y el recuento con `ShowCount()`), alineados a la derecha. `BbDataGrid` no tiene pie de tabla (su
  `Aggregate` solo funciona al agrupar en memoria), así que los totales no van bajo cada columna. `ListView` los pide a
  `TableService.TotalsAsync` en segundo plano cuando se recuenta (filtros nuevos, recarga, fila escrita) y, con filas
  marcadas, también los de la selección. Ver [Listas: filtros, vistas, totales y búsqueda](sdk/lists.md#totales-de-una-lista).

## Ficha (`CardView`)

- Grupos de campos colocados como tarjetas plegables, FastTabs o pestañas (`CardBuilder.Layout`); dos columnas, tres desde `2xl`.
  Tanto las tarjetas como las subpáginas se pliegan y despliegan (`Shared/FoldableCard`); el estado se recuerda por página
  durante el circuito (`CardFolds`).
- `FieldEditor` pinta el control de Blueprint que toca a cada campo (`FieldControl` por tipo o el pedido con
  `.Control(...)`) y valida en cada cambio; un valor rechazado se queda en el control junto a su error mientras la fila conserva el
  anterior, y el error desaparece en cuanto se escribe un valor aceptado, también el anterior; `FieldValue` pinta de solo lectura (celdas, FactBoxes, cabeceras de FastTab).
  Un campo con ayuda emergente (el `.ToolTip(…)` de la página o el `[ToolTip]` de la tabla) tiene el caption subrayado
  con puntos y envuelto en `BbTooltip` (`data-tooltip` con la clave del campo); en una lista hace lo mismo la cabecera de
  la columna, y una columna sin ayuda emergente enseña ahí su `.Help(…)`. `[Page(AboutText = …)]` añade un botón de icono
  *info* junto al título (`PageHeader`, `data-action="about-page"`) cuya ayuda emergente es el texto.
  Catálogo en [components.md](components.md). Las [propiedades de campo](data.md#propiedades-de-campo) de la tabla
  (`[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`) se comprueban al validar y su error sale bajo
  el campo con `BbFieldError`, como los de las [reglas de validación](sdk/validations.md); el valor no se acepta y la ficha queda «Not saved».
- **Guardado automático** (10/10/2026 y 17/10/2026): sin botón Save. La lógica de la ficha (fila, versión, cambios
  pendientes, errores por campo, inserción al completar la clave, guardado y reglas `Visible`/`Editable`) vive en
  `DotFoundry.Runtime/Pages/CardSession`, sin interfaz, y es la misma que usa el [kit de pruebas](extension-testing.md)
  (13/11/2026); `CardView` pone encima la navegación, los avisos y el bloqueo de la salida. Un campo aceptado queda en el
  registro (`CardView.Validated` → `CardSession.ValidatedAsync` lo marca pendiente y recalcula las variables); el registro se escribe con `FlushAsync` al salir
  (`RegisterLocationChangingHandler`, sin cambiar la dirección dentro del manejador; bloquea la salida si falla o si una
  fila nueva tiene la clave a medias, y la segunda vez deja salir), antes de una acción (`SaveBeforeActionAsync`), al
  recargar (`ReloadAsync`) y cuando una subpágina lo pide (`RecordHost.EnsureSavedAsync`, en cascada a sus `ListView`).
  Una fila nueva se inserta al completar su clave (`AutosaveAsync`, un guardado a la vez) salvo con `DelayedInsert`, y la
  dirección pasa a la suya con `PageNavigation.Replace` (no cuenta como paso en el historial, así «Back» sabe si hay a
  dónde volver) sin desmontar la ficha; las subpáginas se montan con la dirección con la que se abrió la ficha
  (`PageElementsView.RecordKey`), así no se rehacen al insertar aunque el origen de una tabla virtual dé a la fila otra
  `SystemId`. Con `DelayedInsert` y la clave completa, las acciones de la fila se habilitan y `SaveBeforeActionAsync`
  inserta la fila antes de ejecutar una. Indicador `Shared/SaveStateBadge` (`data-save-state`: `pending`, `saving`, `saved`, `error`), que se pinta como guardando antes de empezar a escribir, también al salir de la página. `NavigationLock`
  (`ConfirmExternalNavigation`) avisa antes de recargar o cerrar con cambios sin escribir.
- Relaciones con `FieldControl.Lookup` (`BbCombobox` con búsqueda y carga por lotes de 50); un campo `[UserCode]` usa el
  mismo lookup sobre los usuarios (`IUserDirectory`, «CÓDIGO · Nombre») y, sin directorio registrado, un texto; campos
  calculados siempre de solo lectura. El desplegable usa la relación que vale para la fila (`RelationChecks.RelationFor`:
  con relaciones condicionales cambia de tabla, y sin ninguna activa el campo es un texto) y filtra con su `Where`; se
  recarga si cambian la relación o los valores de la fila que lee su `Where`.
- Renombrar (03/12/2026): en una tabla con `AllowRename`, la clave de una fila guardada se edita como un campo más
  (`CardSession.CanRename`); al aceptarla, `CardView` confirma con `DialogService.ConfirmAsync` («Do you want to rename the
  record?»), `CardSession.RenameAsync` escribe antes lo demás pendiente con la clave guardada y llama a
  `TableService.RenameAsync`, y la dirección pasa a la clave nueva con `PageNavigation.Replace`. Al cancelar, la clave
  vuelve a la guardada (`CancelRename`). Un `FlushAsync` con la clave cambiada también renombra (el kit de pruebas).
- Páginas dinámicas: `VisibleGroups`/`Shown` aplican el `Visible` de grupos y campos a la fila en pantalla; `Editable`
  mira `_stored` (la fila guardada, renovada al leer y al guardar) y con la página bloqueada se pinta un `BbAlert` *Info*
  (`data-read-only`) con el mensaje de `card.Editable`. Las variables se calculan al leer y tras cada guardado
  (`ApplyRecordAsync`). `PageActions` recibe la fila (`Record`) y apaga u oculta las acciones con `Enabled`/`Visible`.
  `FactBoxView` calcula las variables del FactBox sobre una copia de la fila.

### Preguntas y triggers en la interfaz

- `MainLayout` engancha `BlazorDialogSurface` al `DialogPresenter` del circuito: las preguntas del código
  (`Dialog.ConfirmAsync`, `StrMenuAsync`) salen con `Shared/QuestionDialog.razor` por `DialogService` (botones *Yes*/*No*
  con `data-autofocus` en la respuesta por defecto, o `BbRadioGroup` con *OK*/*Cancel*). Al cerrarse el circuito se
  cancelan las pendientes.
- `ListView` y `CardView` llaman a `IOnOpenPage` en `OnInitializedAsync`, antes de leer filas (si se niega, `BbEmpty` con el
  motivo y *Back*); `ListView` suma sus filtros ocultos a los fijos y pone los de por defecto en las columnas. La ficha
  nueva (`CardSession.NewAsync`) y la línea nueva en línea llaman a `IOnNewRecord`. En el manejador de `LocationChanging`,
  después de escribir lo pendiente y salvo que `PageNavigation.OpeningChild` diga que se abre una página hija, se llama a
  `IOnQueryClosePage`.
- `FieldEditor` recibe `Assist` en los campos con `AssistEdit`: un botón *Outline* de icono (`ellipsis`) a la derecha del
  control, en un `div` flex que, sin él, es `contents`. Lo que el método deja en la fila pasa por el cambio normal del campo.
  Detalle en [dialogs-triggers.md](dialogs-triggers.md).
- Las búsquedas desde código (`LookupAsync`, `LookupManyAsync`) abren `Pages/LookupDialog.razor`, el mismo diálogo que
  «Elegir de la lista completa», con los filtros del código fijos; con varias filas la lista conserva sus casillas de
  selección (`ListView.PickMany`) y *OK* devuelve las filas marcadas. Una ficha modal (`RunModalAsync`) abre
  `Pages/ModalCardDialog.razor`: los grupos visibles de la ficha como rejillas de `FieldEditor` sobre un `CardSession`, la
  clave de solo lectura y los cambios pendientes hasta que *OK* los escribe (`data-modal-ok`, `data-modal-cancel`). El
  mismo diálogo crea registros: en una ficha con [`NewDialog`](sdk/pages.md#crear-en-un-diálogo-newdialog),
  `PageNavigation.OpenNew` lo abre con los campos de `CardSession.NewDialogGroups` y `DeferInsert`, *Create* llama a
  `CardSession.CreateAsync` y después se abre la ficha nueva.
- Una búsqueda sobre una tabla temporal abre el mismo `LookupDialog` con `TemporaryRows`: `ListView` lista, filtra, ordena y
  totaliza esas filas en memoria (`TableService.ListInMemoryAsync`, `TotalsInMemoryAsync`) y no ofrece New, Editar lista ni
  Delete ([Tablas temporales](sdk/temporary-tables.md)).
- Una ventana de progreso desde código (`OpenProgress`) es `Shared/ProgressWindow.razor`, que `BlazorDialogSurface` abre con
  `DialogService` solo si el trabajo sigue en marcha a los 300 ms, sin botón de cerrar y cerrada solo por el código:
  `BbProgress` con «{0} de {1}» (un `BbSpinner` si no hay total), el texto del paso y *Cancel*, que pide al código que pare
  y pasa a «Cancelando…». Se repinta como mucho cada 150 ms (`data-progress-window`, `data-progress-count`,
  `data-progress-text`, `data-progress-cancel`; [Ventanas de progreso](sdk/progress-windows.md)).

## Barra de acciones

`Shared/PageHeader` (migas, título, badges) y, debajo, `Shared/ActionBar` (10/10/2026): un
`BbButtonGroup` en una sola fila, con botones planos (`Ghost`, `Small`) centrados. Por debajo de `sm` la fila no se
parte: se desplaza en horizontal, así las etiquetas quedan en una línea y la página nunca desborda.

- Cada sección es un `Shared/ActionGroup` con `Position` (decenas: filtros 10, New 20, selección 30, acciones de página
  40/41, Back 50) y se oculta con `Visible="false"`, nunca con `@if`, para que `ActionBarSections` pinte el separador
  solo entre secciones visibles.
- A la derecha (`Trailing`), solo iconos con tooltip: detalle, editar lista, Excel, personalizar, recargar y los paneles
  (izquierdo y FactBoxes). Lo que es de la lista y no de los registros va aquí para que la barra quepa en una fila a
  1280 px también con filas seleccionadas (03/12/2026; el recorrido `actionbar.mjs` lo comprueba a esa anchura).
- Recargar y el panel de FactBoxes son `Shared/RefreshButton` y `Shared/FactBoxToggle` en todas las páginas que los tienen.
- `Shared/PageActions` pinta las acciones de página: las promocionadas como `BbButton`, el resto en un
  `BbDropdownMenu` por área con submenús por grupo; gestiona confirmación, notificaciones y errores. La ficha guarda antes
  de ejecutar y se vuelve a leer después; la lista se recarga. Tras una acción, igual que con el botón de recargar, se
  recargan también las subpáginas, las del contenido y las del panel de FactBoxes (`Services/PageRefresh.RequestAsync`);
  una acción de una subpágina solo recarga esa subpágina.
- Cuando una acción falla con varios errores, o con uno que ofrece acciones, `PageActions` abre además `Shared/ErrorsSheet`:
  un `Shared/SidePanel` con un `BbItem` por error (la tabla y la clave del registro y el título del campo, la
  explicación y los botones en un `BbButtonGroup`). "Show record" abre la ficha del registro, una acción "abrir página"
  navega a la lista o la ficha con sus filtros, y un arreglo se ejecuta con `ErrorFixRunner`; un arreglo que funcionó
  muestra una marca y recarga la página, y uno que falló muestra su error bajo el elemento ([Errores y trabajo protegido](sdk/protected-work-errors.md)).
- Sin permiso no hay botón: sin insertar no hay New, sin borrar no hay Delete, y las áreas sin acciones permitidas no se pintan.
- Atajos de teclado (`[PageAction(ShortcutKey = "Ctrl+Shift+P")]`): `PageActions` con `Shortcuts` (todas las vistas de página
  salvo una lista incrustada) apila una capa en el servicio por circuito `Services/ActionShortcuts`, que registra cada tecla
  una vez en el `IKeyboardShortcutService` de Blueprint (también dentro de los campos); solo la capa de arriba atiende una
  tecla, así que una búsqueda o una ficha modal sobre una página se queda sus teclas y las devuelve al cerrarse. Una tecla
  solo ejecuta una acción visible y habilitada, como lo haría un clic, y antes sale del campo en el que se está escribiendo
  (`wwwroot/js/shortcuts.js`), para que su valor se guarde antes de ejecutar la acción. La tecla se muestra con `BbKbd` en el tooltip del
  botón, con `BbDropdownMenuShortcut` en el menú y en `aria-keyshortcuts` ([Acciones](sdk/actions.md#atajos-de-teclado)).

## Paneles, subpáginas y FactBoxes

- `FilterPane`: panel de filtros plegable a la izquierda, con la sintaxis de filtros (`Services/ListFilterSyntax`
  delega en `FilterExpression`), que escribe en el `DataGridState.Filtering` del grid. Muestra solo los campos con filtro
  y los añadidos con «Añadir filtro» (`_added`; «Quitar» los saca). Un enumerado usa `BbMultiSelect` (`A|B`) y un campo
  con `[TableRelation]` usa `Pages/FilterLookup` (`BbMultiSelect` con búsqueda en el servidor, lotes de 50); la caja de
  texto queda para el resto y para las expresiones que no son listas. Sin textos de ejemplo en las cajas. Una expresión compuesta va en el
  grid como `FilterText` (condición `Equals` con el texto del filtro; el editor de la cabecera la tolera) y `GridRequests` la
  pasa a `ListOperator.Matches`; `PageRoutes.FilterQuery` la escribe tal cual en la dirección. Arriba, las vistas de la
  página (`PageLayout.Views`: botón *All* y uno por vista, el activo resaltado, navegan a su dirección) y, si la tabla
  tiene campos `[FlowFilterField]`, la sección *Filter totals by*. `PageHost` vuelve a resolver los filtros cuando solo
  cambia la query (`LocationChanged`), porque Blazor no repite los parámetros de ruta iguales.
- Menú de filtro de columna (20/12/2026): en una lista con panel de filtros, cada cabecera de columna filtrable tiene un
  icono de filtro (resaltado mientras la columna tiene filtro) con un menú en lugar del popover de filtro propio del
  grid: *Filter…* abre el panel con la caja de esa columna visible y con el foco (`FilterPane.Reveal`), *Filter by this
  value* pone como filtro de la columna el valor de la fila seleccionada (`''` si está vacío) y lo muestra en el panel.
  Una subpágina no tiene panel y conserva los filtros de columna propios del grid.
- `FactBoxArea`/`FactBoxView`: panel lateral derecho, plegable con el botón FactBoxes, que sigue a la fila seleccionada.
  Antes de seleccionar una fila cada FactBox muestra una sola línea atenuada («Seleccione una fila para ver …») en lugar
  de un bloque de estado vacío.
  Con `Attachments()` en la página añade la tarjeta *Attachments* (`Pages/AttachmentsBox`): `BbItem` por archivo con
  descarga y borrado (confirmado con `DialogService`) y un `BbFileUpload` múltiple para adjuntar; los botones de descarga
  son enlaces con `download` para que el router de Blazor no los intercepte. La descarga es el endpoint `/files/{id}`
  (`DotFoundry.UI/FileEndpoints`, exige sesión y toma entorno y empresa de las cookies, como `Routes.razor`).
- Con `ChangeLog()` en la página, la tarjeta *Change Log* (`Pages/ChangeLogBox`, 20/11/2026): los diez últimos cambios de
  la fila como `BbItem` (icono por tipo, caption del campo, «anterior → nuevo», quién y cuándo) y «Show all changes», que
  navega a *Change Log Entries* filtrada por la tabla y la `SystemId`. Antes de leer vacía la cola del registro, así lo
  recién guardado ya sale; se vuelve a leer al cambiar de fila y tras cada guardado (`SystemModifiedAt`). Solo se pinta si
  quien actúa puede leer `change_log_entry` (`ChangeLogFactBox.Allowed`); su clave de personalización es
  `FactBoxKeys.ChangeLog`.
- Campos `[Media]`: `FieldEditor` sube el archivo con `FileStorage.SaveAsync` y pone su id como valor (con *Remove* para
  vaciarlo); `FieldValue` pinta `BbImage` con `/files/{id}` (control `Image`) o un enlace de descarga con el nombre (`File`).
- Subpáginas `ListPartPage<T>` colocadas con `Part<T>()` y enlazadas con `.Link<TPart>(...)`: el enlace es un filtro fijo
  (`ListView.FixedFilters`) que hereda la ficha nueva (`DotFoundry.Runtime/Pages/PartLinks`).
- Páginas compuestas (25/11/2026): `Pages/PageElementsView` pinta el contenido de una ficha o una lista como el árbol de
  elementos de la página (grupos, subpáginas, la tabla, filas de 12 columnas con `Services/ElementSpans` y pestañas con
  `BbTabs` dentro de un `BbCard`), en orden; quien lo usa le da cómo se pintan sus grupos (`GroupRun`: la ficha los edita,
  la lista enseña de solo lectura la fila seleccionada con `BbItem`) y su tabla (`Repeater`). Una subpágina del contenido va
  en `Shared/FoldableCard`: un `ListPart` como `ListView` embebido y un `FactBox` con `Pages/PartFactBox`. El panel
  izquierdo (`PaneSide.Start`, botón de panel a la izquierda de los iconos de la barra) es `FactBoxArea` con
  `Area = Start`, sin los FactBoxes del sistema. Las filas elegidas en los `ListPart` de la página se guardan en
  `Services/PartSelections` (por página), que avisa a las subpáginas con `FromPart` para que sigan a esa fila.
- `Shared/SidePane` anima la anchura de los paneles laterales con transiciones de Tailwind y desmonta el contenido al
  cerrarse; `Services/PagePanes` (scoped) recuerda si cada panel está abierto. Su `Width` (`w-72`, `w-80` o `w-96`) se
  aplica desde `lg`; por debajo, un panel abierto ocupa todo el ancho en la página apilada y uno cerrado no se muestra.

## Role Center

`Pages/RoleCenters/RoleCenterView`: Dashboard Grid de Blueprint de 12 columnas y filas de 40 px con modo edición (mover,
redimensionar, quitar y añadir widgets). Widgets: `CueWidgetView`, `ListWidgetView`, `ChartWidgetView`,
`LinksWidgetView`, dentro de `WidgetHost`. Los datos los calcula `WidgetDataService` en SQL; `Services/WidgetNavigation`
abre la lista filtrada al pulsar un indicador. Ver [Role Centers y widgets](sdk/role-centers.md).
Desde el 13/11/2026 `ChartWidgetView` pinta también líneas (`BbLineChart`), áreas (`BbAreaChart`) y barras apiladas, con
una serie por valor y leyenda; cada punto es un `ChartPoint` con propiedades fijas `S0`…`S7`, porque Blueprint lee los
datos por reflexión. `CueWidgetView` pinta también los widgets de valor y, si el indicador se compara con otro periodo,
la variación en un `BbBadge` (`SoftSuccess` o `SoftDestructive` según `Better`). La zona horaria del navegador la lee
`Routes.razor` al abrir el circuito (`wwwroot/js/timezone.js`) y la guarda en `UserTimeZone`. La parte del navegador de
las llaves de acceso es `wwwroot/js/passkeys.js` ([Llaves de acceso](security.md#llaves-de-acceso-passkeys)).

## Asistentes

`Pages/WizardView` (03/12/2026) pinta un `WizardPage<T>`: `PageHeader`, y en un `BbCard` un `BbStepper` (horizontal, o
vertical con `WizardLayout.Vertical`) con los pasos que se muestran con el estado actual (`WizardRunner.Steps`), cada uno
con sus párrafos (`BbTypographyP`) y sus campos (`FieldEditor`, como la ficha). `BbStepper` no es un formulario: los
botones Cancel, Back, Skip (paso `Optional`), Next y Finish (o `FinishCaption`) son propios y llaman a `WizardRunner`; el
error de un paso sale en un `BbAlert`. Next y Back se mueven desde el paso actual por la lista recalculada (un cambio puede
mostrar u ocultar pasos con `When`). Con algo escrito, salir dentro de la app pregunta (`RegisterLocationChangingHandler` +
`DialogService.ConfirmAsync`) y recargar o cerrar avisa (`NavigationLock`). Lo que pide `FinishAsync` lo entrega
`Services/ActionOutcomes`, el mismo servicio que usa `Shared/PageActions` (mensajes, diálogos, páginas, descarga y
dirección); sin páginas que abrir, vuelve atrás.

## Diagramas

`Pages/DiagramView` pinta un `DiagramPage<T>` con **Z.Blazor.Diagrams** (MIT). El lienzo es `DiagramCanvas` y los nodos y
etiquetas son componentes de Blueprint (`Pages/Diagrams/EntityNodeWidget` con `BbItem`, `LinkLabelWidget` con `BbBadge`);
`DiagramStyles` traduce cada `FieldStyle` a variables del tema y utilidades de Tailwind. Es la excepción aceptada a «solo
Blueprint»: `App.razor` carga `_content/Z.Blazor.Diagrams/style.min.css` (la estructural; no `default.styles.css`),
`script.min.js` y el remiendo `wwwroot/js/diagrams.js`. Ver [Diagramas, calendario, kanban y Gantt](sdk/diagrams-planning.md#diagramas-diagrampaget).

## Calendario, kanban y Gantt

Tres vistas de Blueprint sin librerías ajenas (15/10/2026), con la misma cabecera, barra de acciones (New, Open, acciones
de página, recargar, FactBoxes) y alerta de error que el diagrama, sobre `DotFoundry.Runtime/Planning/PlanningService`.
Lo que comparten las tres (fila actual, ficha, FactBoxes, leer y guardar con el error en la página) está en su clase base,
`Pages/Planning/PlanningViewBase`:

- `Pages/CalendarView`: `BbScheduler` (día, semana, semana laboral, mes; recursos como carriles con su filtro). Cada cita
  es un `Pages/Planning/PlanningEvent` (el `SchedulerEvent` con su fila y su estilo). `OnEventChange` guarda mover,
  estirar, el editor (título, horas, recurso) y borrar; si falla, `Cancel` y el Scheduler deja su editor abierto con el
  cambio rechazado. Crear en un hueco navega a la ficha nueva con el inicio y el recurso como valores por defecto
  (`PlanningService.NewDefaults`). El `EditorContent` enseña la cita y «Open card». Horas en UTC (`TimeZoneId="UTC"`).
- `Pages/KanbanView`: una `BbCard` por columna con un `BbSortable<TableEntity>` conectado por `Group`; `OnRemove` guarda
  la tarjeta que sale y `OnAdd` la coloca y llama a `MoveCardAsync`; `OnUpdate` reordena (solo con campo de orden). Con
  error se vuelve a leer el tablero. Clic selecciona, doble clic abre la ficha.
- `Pages/GanttView`: `BbGantt<GanttTask>` con columnas (título en árbol y los campos), dependencias, zoom, hoy y días no
  laborables. `OnTaskChange` (mover, estirar, avance) y `OnDependencyCreate` guardan o cancelan; `OnDependencyClick`
  selecciona la flecha para **Delete dependency**.

Las tarjetas y las citas son `Pages/Planning/PlanningItem` (`BbItem`, o la versión mínima dentro de una cita) con la
franja de color de `PlanningStyles` sobre las variables del tema. Ver
[Diagramas, calendario, kanban y Gantt](sdk/diagrams-planning.md#calendario-kanban-y-gantt).

## Excel en las listas

`ListView` pone a la derecha de la barra (`Trailing`, 03/12/2026; antes era la sección `excel` en el centro y partía la
barra en dos filas a 1280 px) un `BbDropdownMenu` cuyo disparador es un icono de hoja de cálculo con `BbTooltip` (el
tooltip dentro del disparador del menú, como la guía de Blueprint lo anida en un diálogo): *Export
to Excel* exporta la vista (`_view`, la última consulta del grid sin tramo) o la selección y descarga con `ActionDownloads`;
si pasa del límite, confirma y la encola a la bandeja. *Import from Excel* reutiliza `ActionFileDialog` (el `.xlsx`) y
`ActionOptionsDialog` (tabla virtual `excel_import_options`: modo y *Validate only*); con errores, un diálogo de
confirmación ofrece el libro con la columna *Error*, y al terminar se recarga la lista. Cada entrada solo aparece si la
página lo permite, hay motor y el usuario tiene permiso. Ver [Excel y copiar empresa](sdk/excel-copy-company.md#excel-desde-las-listas).

## Informes

`Pages/ReportRequestPage` (`reports/{nombre}`, `PageRoutes.ForReport`) es la petición de un informe: opciones con
`FieldEditor`, filtros por nivel con la sintaxis de filtros, interruptor de segundo plano y botones *Preview*, *PDF* y *Excel*; la
vista previa es un `iframe` con el PDF servido `inline`. Ctrl+K mezcla los informes con las páginas en el grupo de su
categoría (icono de impresora) y `Shared/PageActions` pone los `[PageReport]` en el área *Reports* de la barra (o como
botón, si van promocionados): desde una ficha pasan la fila (`?record=`) y desde una lista la selección por un token del
circuito (`Services/ReportLaunches`, `?records=`, hasta 1.000 filas). La bandeja es la página normal *Report Inbox*. Ver
[informes](reports.md).

## Pantallas de sistema

Desde el 15/10/2026 (decisión: «normaliza las cosas de sistema… como pantallas en el buscador, no como algo especial»)
no hay pantallas hechas a mano: extensiones, empresas, entornos, usuarios, roles, permisos, clientes de la API, trabajos
en segundo plano y «My settings» son páginas declaradas como las de una extensión, con su lista, su ficha, sus acciones y
`UsageCategory.Administration`. Sus tablas son virtuales o tienen origen ([Tablas virtuales y de metadatos](sdk/virtual-tables.md#tablas-virtuales-y-orígenes)):

| Página | Dirección | Tabla y origen | Quién la abre |
| --- | --- | --- | --- |
| `ExtensionPackageList` (Runtime) | `extensions` | `extension_package` con `ExtensionPackageSource` | personal de la plataforma y propietarios de la organización del entorno |
| `CompanyList` (Runtime) | `companies` | `company` con `CompanySource` | quien tenga permiso de leer `company` |
| `PlatformEnvironmentList` / `PlatformCustomerList` (Runtime) | `/admin/environments`, `/admin/organizations` | virtuales sobre el plano de control | `IAdminCenterAccess` (personal de la plataforma y propietarios) |
| `JobQueueEntryList` / `JobQueueLogEntryList` / `JobQueueCategoryList` (Runtime) | `job-queue-entries` (y `background-jobs`, que lleva allí), `job-queue-log-entries`, `job-queue-categories` | `job_queue_entry`, `job_queue_log_entry`, `job_queue_category`: la [cola de trabajos](job-queue.md) del entorno | quien tenga permiso de leer esas tablas (conjunto `JOBQUEUE`) |
| `PlatformBackgroundJobList` (Runtime) | `/admin/operations` | `platform_job_queue_entry`, virtual: entornos, validaciones y demás trabajos de la plataforma | `IAdminCenterAccess` |
| `ApiSubscriptionList` (Runtime) | `api-subscriptions` | `api_subscription` con `ApiSubscriptionSource` (solo leer y borrar: las crea el cliente por la API) | quien tenga permiso de leer `api_subscription` |
| `PlatformUserList`, `PlatformRoleList`, `PlatformPermissionSetList` (Security) | `users`, `roles`, `permission-sets` | virtuales sobre Identity y OpenIddict | personal de la plataforma y propietarios de la organización del entorno |
| `PlatformApiClientList`, `OrganizationMemberList`, `CenterUserList` (Security) | `/admin/api-clients`, `/admin/members`, `/admin/platform-users` | virtuales sobre OpenIddict, `customer_member` e Identity | `IAdminCenterAccess` (*Platform users*, solo el personal) |
| `UserSettingsCard` (Security) | `my-settings` | virtual, la fila del usuario | cualquiera con sesión (conjunto LOGIN) |
| `TableInformationList`, `FieldInformationList`, `PageInformationList` (Runtime) | `table-information`, `fields`, `page-information` | virtuales sobre el modelo del entorno ([metadatos](sdk/virtual-tables.md#metadatos-e-inspección-de-página)) | conjunto `PAGE INSPECTION` o `SUPER` |
| Panel de Hangfire | `/jobs` | — | `Administrator` y `Technician` |
| `Pages/Account/LoginPage` | `/account/login` | — | Anónimo |

Las páginas de seguridad son de la extensión de sistema `dotfoundry.security`, que se carga en todos los entornos
(`PlatformOptions.SystemExtensions`). Las de cuenta son las únicas Razor propias y las únicas sin prefijo de entorno
(`[PlatformPage]`).

## Comprobar un cambio de interfaz

Tras tocar pantallas, pasa el recorrido de Playwright que corresponda contra el host de desarrollo
([development.md](development.md#recorridos-en-el-navegador)) y revisa las capturas en claro y oscuro.

## Idiomas

Todo texto de la interfaz va con `@T("…")` y su traducción en `DotFoundry.UI/Translations/ui-core.es.json` o
`ui-shell.es.json`; los captions de los metadatos ya llegan traducidos, la disposición de una página se pinta con
`page.Text(…)` y los textos internos de Blueprint salen de `DotFoundryBbLocalizer` (`blueprint.es.json`). El usuario elige
idioma y región en «My settings» (`my-settings`, menú del avatar). Detalle en [Idiomas y formatos regionales](languages.md).

## Visor de archivos

`Shared/FilePreview` (13/11/2026) muestra un archivo del almacenamiento: un PDF en un `iframe` hacia
`files/{id}?inline=1` (la excepción aprobada), una imagen con `BbImage` y, para lo demás, un `BbEmpty` con *Download*;
arriba, el nombre con *Open in a new tab* y *Download*. Lo usan el control `Preview` de un campo `[Media]` (`FieldEditor`
y `FieldValue`), el FactBox *Preview* de una lista (`FactBoxArea`, que sigue a la fila) y el visor de adjuntos
(`AttachmentsBox`, un `Shared/SidePanel` con anterior y siguiente).

## Personalización

`Shared/PersonalizeSheet` es el panel de «Personalize» (13/11/2026): un `Shared/SidePanel` a la derecha con una sección por lista
(columnas, grupos, campos de cada grupo, subpáginas, FactBoxes), cada una un `BbSortable` con asa para arrastrar y un
`BbSwitch` para mostrar (deshabilitado en lo bloqueado). Con permiso de modificar `dotfoundry.page_personalization` aparece
un `BbSelect` «Personalize for» (yo o un perfil). `ListView`, `CardView` y `FactBoxArea` pintan a partir de
`PersonalizedLayout` (DotFoundry.Runtime) sobre la personalización que da `PersonalizationService.LoadAsync` (perfil con
usuario encima): las columnas del `BbDataGrid` llevan `Visible`, `Order` y `Width`, con `Reorderable` y `Resizable`
(`OnColumnReorder`/`OnColumnResize` guardan para el usuario); la ficha usa `VisibleGroups` (orden, plegado y campos
visibles) y `Parts`. La visibilidad de columnas va en este panel y no en `BbDataGridColumnVisibility`, para que las
fichas, las subpáginas y los FactBoxes se personalicen igual. Guía en [Iconos, categorías de uso y personalización](sdk/icons-personalization.md#personalizar-una-página).

## Páginas incrustadas

`Pages/Embed/EmbeddedPageHost` (`/{tenant}/{entorno}/embed/{página}`, `[AllowAnonymous]`) con `Shell/EmbeddedLayout` (sin App
Bar, buscador ni menús) canjea el enlace firmado y pinta la ficha de solo lectura (grupos con `FieldValue` y subpáginas con
`ListView ReadOnly`, sin barra de acciones ni abrir filas) o el diagrama con `DiagramView ReadOnly` (sin cabecera ni barra, los
nodos no se mueven y el doble clic no navega). Detalle en [seguridad](security.md#páginas-incrustadas).

