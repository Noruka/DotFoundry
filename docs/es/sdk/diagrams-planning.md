# Diagramas, calendario, kanban y Gantt

[English](../../sdk/diagrams-planning.md) · **Español**

Tipos de página que dibujan las filas de una tabla en lugar de mostrarlas en una rejilla: un diagrama de nodos y
flechas, un calendario de citas, un tablero kanban y un diagrama de Gantt. Se declaran como cualquier otra página, sin
Razor, y arrastrar en ellas guarda igual que la ficha.

## Diagramas (`DiagramPage<T>`)

Una página de diagrama pinta las filas de una tabla como nodos y las relaciones entre ellas como
flechas, con [Z.Blazor.Diagrams](https://github.com/Blazor-Diagrams/Blazor.Diagrams) (MIT) como motor del lienzo. Se
declara como cualquier otra página: la extensión solo referencia `DotFoundry.Sdk`, y el nodo se pinta con componentes
de Blueprint (`BbItem` con icono, título, subtítulo, insignias y los campos elegidos; la etiqueta de un enlace es un
`BbBadge`). Todo lo que se ve y lo que puede hacer el usuario se declara en el `Build`: qué muestra
cada nodo y con qué forma, cómo se pintan las flechas, cómo se colocan los nodos y con cuánto aire, el zoom y los permisos.

```csharp
[Page(UsageCategory.Lists), Caption("Customer Network")]
public class CustomerNetworkDiagram : DiagramPage<Customer>
{
    protected override void Build(DiagramBuilder<Customer> diagram)
    {
        // El nodo
        diagram.Title(c => c.Name);                                   // obligatorio: el texto del nodo
        diagram.Subtitle(c => c.No);                                  // en pequeño bajo el título
        diagram.Icon(Icon.Building2);
        diagram.Badge(c => c.Status);                                 // insignia en la cabecera, con el [Style] del valor
        diagram.Accent(c => c.Status);                                // franja e icono con el color del [Style] del valor
        diagram.Field(c => c.Kind);                                   // líneas del nodo, siempre de solo lectura
        diagram.Field(c => c.Balance).Format("N2");
        diagram.NodeSize(DiagramNodeSize.Medium);                     // Compact (12 rem) | Medium (16 rem) | Wide (20 rem)
        diagram.NodeShape(DiagramNodeShape.Card);                     // Card | Rounded | Plain

        // Las flechas
        diagram.Links<CustomerLink>(l => l.FromNo, l => l.ToNo)       // una flecha por fila de la tabla de enlaces
            .Label<CustomerLink, CustomerLinkKind>(l => l.Kind)       // etiqueta sobre la flecha
            .Style<CustomerLink, CustomerLinkKind>(l => l.Kind)       // color de la flecha por el [Style] del valor
            .Line(DiagramLine.Orthogonal)                             // Orthogonal | Straight | Curved
            .Arrows(DiagramArrows.Forward)                            // None | Forward | Both  (Directed(false) = None)
            .Width(2)                                                 // grosor del trazo, de 1 a 6
            .Labels(true)                                             // false: sin etiqueta aunque haya Label
            .CardPage<CustomerLinkCard>();                            // doble clic en la flecha abre su ficha
        diagram.CardPage<CustomerCard>();                             // doble clic en el nodo navega a su ficha
        diagram.OrderBy(c => c.No);

        // La colocación y el lienzo
        diagram.Arrangement(DiagramArrangement.Layered);              // Layered (por los enlaces) | Grid
        diagram.Direction(DiagramDirection.LeftToRight);              // LeftToRight | TopToBottom (un organigrama)
        diagram.Spacing(betweenNodes: 56, betweenLayers: 160);        // píxeles sin zoom (los valores por defecto)
        diagram.Margin(64);                                           // alrededor del conjunto al encuadrar
        diagram.Zoom(DiagramZoom.Fit, min: 0.2, max: 2);              // Fit (encuadrar, sin ampliar) | Natural (100 %)
        diagram.MaxNodes(100);                                        // 200 por defecto, 1000 como máximo

        // Lo que puede hacer el usuario
        diagram.Movable();                                            // arrastrar nodos (se guarda); false: fijos y sin «Arrange»
        diagram.Zoomable();                                           // false: zoom fijo
        diagram.MultiSelect();                                        // false: un nodo cada vez, sin caja de selección
        diagram.Editable(create: true, delete: true);                 // crear enlaces arrastrando y borrar el seleccionado
        diagram.FactBox<CustomerDetailsFactBox>();
    }
}
```

- **Nodos**: las filas de la tabla, con `Where(...)` como filtros fijos y `OrderBy(...)`. Se cargan como máximo `MaxNodes`
  (la cabecera avisa de cuántas quedan fuera). `Key(...)` es el campo con el que los enlaces apuntan al nodo; si la tabla
  tiene una sola clave de negocio no hace falta declararlo. `Title` es obligatorio; `Subtitle`, `Badge` (tantos como se
  quiera) y `Field` son opcionales. `Accent` colorea la franja izquierda y el icono según el `FieldStyle` del valor: el
  `[Style]` del miembro del enumerado, o favorable/subordinado en un booleano; los colores son las variables del tema
  (principal, éxito, aviso, peligro, información), así siguen al modo oscuro.
- **Enlaces**: `Links<TLink>(from, to)` sobre una tabla de enlaces cuyos dos campos tienen el tipo de la clave del nodo
  (lo normal es que lleven `[TableRelation]`), o `Parent(c => c.ParentNo)` para un árbol sobre la propia tabla. `Line`,
  `Arrows`, `Width`, `Labels` y `Style` (color por el `FieldStyle` del valor de un campo de la fila de enlace) deciden el
  aspecto de la flecha; sin declarar nada, en ángulo recto, con punta en el destino, grosor 2, etiqueta y el color
  atenuado del tema.
- **Posiciones**: al cargar, los nodos se colocan por capas siguiendo las flechas (`Layered`, orden topológico; los ciclos
  se cortan; las capas se centran entre sí) o en rejilla (`Grid`), en el sentido de `Direction` y con la separación de
  `Spacing` (el tamaño con el que se cuenta cada nodo sale de `NodeSize` y de cuántas líneas muestra). Arrastrar un nodo
  guarda su posición por empresa en la tabla de sistema `dotfoundry.diagram_layout` (diagrama, nodo, x, y) y se respeta en
  las cargas siguientes; **Arrange** olvida las posiciones guardadas y vuelve a colocar. **Fit** encuadra todos los
  nodos con el `Margin` declarado, sin ampliar por encima del tamaño natural (`Zoom(Natural)` abre al 100 %, centrado).
- **Selección y acciones**: un clic selecciona (Shift para varios; la caja de selección arrastrando sobre el fondo,
  salvo con `MultiSelect(false)`) y los FactBoxes siguen al nodo en curso; las `[PageAction]` de la página corren sobre
  los nodos seleccionados, como en una lista. **Open** y el doble clic navegan a la ficha (atrás vuelve al diagrama).
- **Editable**: con una tabla de enlaces, `Editable(create: true)` y permiso de inserción sobre ella, el nodo
  seleccionado muestra un asa a su derecha; arrastrarla hasta otro nodo inserta una fila (`OnInsert` de la tabla de
  enlaces puede rechazarla, por ejemplo un enlace a sí mismo). Con `Editable(delete: true)` y permiso de borrado,
  **Delete link** o Suprimir borra la fila del enlace seleccionado. `Editable()` es las dos cosas. Los nodos nunca se
  borran desde el diagrama: eso se hace desde su ficha o su lista. `Movable(false)` deja los nodos fijos.
- **Filtros en la dirección**: como una lista, `/customer-network?No=C0001|C0002` pinta solo esos nodos (y las
  flechas entre ellos), sumados a los `Where` del diagrama. Así se enseña el diagrama de un solo registro: una acción lo
  abre con `context.OpenFiltered<TDiagrama>(…)` (por ejemplo, el flujo de un solo documento).
- **Permisos**: los nodos exigen leer la tabla; sin lectura sobre la tabla de enlaces el diagrama sale sin flechas; sin
  inserción, sin asa; sin borrado, sin **Delete link**.
- **Validación** (`MetadataCompiler`): `DF0060` el título, el subtítulo, una insignia, un campo, el campo de color o un
  filtro no es un campo de la tabla, o no hay clave con la que enlazar; `DF0061` la tabla de enlaces no está instalada,
  sus campos origen/destino (o el campo padre) no tienen el tipo de la clave, o la etiqueta o el campo de color no son
  campos suyos.

Es la única hoja de estilos ajena a Blueprint que carga la aplicación: `_content/Z.Blazor.Diagrams/style.min.css` es la
estructural del lienzo (posicionamiento de capas, nodos y enlaces, sin colores ni tipografía) y hace falta para que el
diagrama funcione; su tema por defecto (`default.styles.css`) no se carga. Junto a su `script.min.js` se carga
`_content/DotFoundry.UI/js/diagrams.js`, un remiendo de pocas líneas sobre sus observadores de tamaño (recoge el error de la
llamada a .NET cuando el nodo ya se ha quitado, que la librería deja escapar a la consola). Colores de las flechas, de las
franjas y de la selección salen de las variables del tema (`--primary`, `--alert-success`, `--alert-warning`,
`--destructive`, `--alert-info`, `--muted-foreground`), así el modo oscuro funciona sin más.

## Calendario, kanban y Gantt

Tres tipos de página más que pintan las filas de una tabla sin escribir Razor, con
componentes de Blueprint: `CalendarPage<T>` (el Scheduler), `KanbanPage<T>` (listas Sortable conectadas) y
`GanttPage<T>` (el Gantt). Se declaran como el diagrama y comparten lo básico del `PlanningBuilder`:

| Método | Qué hace |
| --- | --- |
| `Title(x => x.Campo)` | Obligatorio: el texto de cada cita, tarjeta o tarea |
| `Field(...)` | Campos que se enseñan con el título (de solo lectura, con su control; devuelve el `FieldBuilder`) |
| `Color(x => x.Estado)` | Color por el `FieldStyle` del valor (el `[Style]` del miembro del enumerado; en un booleano, favorable si es cierto) |
| `Where(campo, "filtro")` / `Where(campo, operador, valor)` | Filtros fijos (los de la dirección se suman) |
| `OrderBy(...)`, `MaxRows(n)` | Orden y máximo de filas (200 por defecto, 1000 como mucho); no se paginan |
| `Editable(false)` | Solo lectura: no se arrastra nada; la ficha sigue abriéndose |
| `CardPage<TFicha>()`, `FactBox<TParte>()` | La ficha de «Open» y del doble clic (por defecto, la primera de la tabla) y FactBoxes que siguen a la selección |

Arrastrar **guarda como la ficha**: `PlanningService.ChangeAsync` lee la fila con su versión, valida cada campo que cambia
(`OnValidate`, `OnValidateAsync` con `IDataContext` y los suscriptores `OnAfterValidate`) y la guarda con
`OnModify`/`OnBeforeModify`. Si algo lo rechaza, la fila no cambia, la vista vuelve a como estaba y el error se enseña
arriba. Hace falta permiso de modificar la tabla (sin él, todo es de solo lectura) y de ejecutar la página.

### Calendario

```csharp
[Page(UsageCategory.Tasks), Caption("Booking Calendar")]
public class BookingCalendar : CalendarPage<Booking>
{
    protected override void Build(CalendarBuilder<Booking> calendar)
    {
        calendar.Start(b => b.Date, b => b.StartTime).End(b => b.EndTime);  // día y hora aparte; o Start(b => b.StartsAt)
        calendar.Title(b => b.CustomerName).Color(b => b.Status).Resource(b => b.ResourceCode);
        calendar.Field(b => b.ServiceName);
        calendar.Where(b => b.Status, Booking.ActiveFilter);
        calendar.View(CalendarView.Week).Hours(7, 21).Slots(15);           // Day | Week | WorkWeek | Month
        calendar.CardPage<BookingCard>();
    }
}
```

- **Inicio**: un `DateTime`, `DateTimeOffset` o `DateOnly` (una cita de día entero), o un `DateOnly` y un `TimeOnly` con
  `Start(día, hora)`. **Fin**: `End(...)` del mismo tipo (un `TimeOnly` si la hora va aparte; un `DateOnly` cuenta el día
  entero) o `Duration(x => x.Minutos)` en un `int`; sin ninguno, un hueco. Las horas son UTC, como las guarda la
  plataforma.
- **Recurso** (opcional): un carril por recurso con su filtro. Salen de la tabla relacionada (con su `DisplayField`) si
  el campo tiene `[TableRelation]`, de los miembros si es un enumerado, o de los valores de las citas.
- **Arrastrar** una cita la mueve de hora, de día o de recurso; **estirarla** cambia el fin (o la duración). El doble
  clic abre el editor del Scheduler con la cita, «Open card» y, si se puede editar, título, horas y recurso; **Delete**
  la borra (con permiso de borrar). En un hueco vacío, el editor ofrece «Open new card»: la ficha nueva con el día, la
  hora y el recurso puestos (`?Date=…&StartTime=…`); «New» de la barra abre la ficha vacía.
- Se leen las citas de lo que se ve (el día, la semana de lunes a domingo o las seis semanas del mes).
- `DF0089`: el título, un campo, el color, un filtro o el recurso no son campos de la tabla, el inicio no es una fecha,
  el fin no tiene el tipo del inicio o la duración no es `int`.

### Kanban

```csharp
[Page(UsageCategory.Tasks), Caption("Task Board")]
public class TaskBoard : KanbanPage<ProjectTask>
{
    protected override void Build(KanbanBuilder<ProjectTask> board)
    {
        board.Column(t => t.State).Order(t => t.BoardOrder).Limit(TaskState.Review, 5);
        board.Title(t => t.Title).Subtitle(t => t.ProjectName);
        board.Field(t => t.Assignee);
        board.Badge(t => t.Priority);                                   // insignia a la derecha de la tarjeta
        board.Color(t => t.Priority);
        board.CardPage<TaskCard>();
    }
}
```

- **Columnas**: los miembros del enumerado (con su `[Caption]` y el color de su `[Style]`) o las filas de la tabla
  relacionada si el campo tiene `[TableRelation]`; `Columns(TaskState.ToDo, TaskState.Done)` elige cuáles y en qué
  orden. Cada columna lee como mucho `MaxRows` tarjetas y enseña el total.
- **Soltar** una tarjeta en otra columna valida y guarda ese campo; `Limit(columna, n)` rechaza la que llenaría la
  columna (la cabecera enseña `total / límite` y se pone en rojo al llegar).
- **Orden** (opcional): un campo `int`; con él, arrastrar dentro de la columna reordena y la columna de destino se
  renumera 10, 20, 30… Sin él, las tarjetas van por el `OrderBy` de la página y no se reordenan a mano.
- Clic selecciona (FactBoxes, acciones de página), doble clic abre la ficha.
- `DF0090`: la columna no es un enumerado ni tiene `[TableRelation]`, o es calculada; una columna o un límite no son
  valores del enumerado; el orden no es `int`.

### Gantt

```csharp
[Page(UsageCategory.ReportsAndAnalysis), Caption("Project Plan")]
public class ProjectGantt : GanttPage<ProjectTask>
{
    protected override void Build(GanttBuilder<ProjectTask> gantt)
    {
        gantt.Start(t => t.StartDate).End(t => t.DueDate).Progress(t => t.PercentComplete);
        gantt.Title(t => t.Title).Color(t => t.State);
        gantt.Field(t => t.Assignee);                                   // una columna más en la lista de tareas
        gantt.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo);
        gantt.Scale(GanttScale.Week).Editable(dates: true, links: true);
        gantt.CardPage<TaskCard>();
    }
}
```

- **Barras**: de `Start` a `End` (fechas del mismo tipo; un `DateOnly` de fin cuenta el día entero). Con una sola de las
  dos, un hito; sin ninguna, la fila no sale. `Progress` es un porcentaje (0–100) en un campo numérico.
- **Árbol**: `Parent(x => x.Padre)` sobre la clave de la tarea. **Dependencias**: `Links<TLink>(origen, destino)` sobre
  una tabla de enlaces cuyos campos tienen el tipo de la clave (`Key(...)` o la clave de negocio de un solo campo).
- **Arrastrar** una barra la mueve; sus bordes cambian inicio o fin; el rombo, el avance. `Editable(dates, links)`:
  con `links`, arrastrar de una barra a otra inserta la dependencia (su `OnInsert` y los suscriptores pueden
  rechazarla) y una flecha seleccionada se borra con **Delete dependency** (con permisos de insertar y borrar en la
  tabla de enlaces).
- La barra de herramientas del Gantt cambia la escala (hora a año; `Scale` es la inicial: Day, Week, Month o Quarter) y
  pliega el árbol; la línea de hoy y los fines de semana sombreados vienen activados.
- `DF0091`: inicio y fin no son fechas del mismo tipo, el avance no es numérico, hay padre o dependencias sin una clave
  con la que enlazar, o el padre o los campos de la tabla de dependencias no tienen el tipo de la clave.

Las tres tienen dirección de lista (`/booking-calendar`, `/task-board`) con los filtros en la query, salen en Ctrl+K con
su categoría de uso y aceptan `[PageAction]` (sobre la fila seleccionada), también desde un `[ExtendsPage]`. No hay calles
(swimlanes) en el kanban ni citas periódicas en el calendario. Muestras en Bookings, CRM y Projects; recorrido
`tests/e2e/planning.mjs`.
