# Diagrams, calendar, kanban and Gantt

**English** · [Español](../es/sdk/diagrams-planning.md)

Page types that draw the rows of a table visually instead of in a grid: a diagram of nodes and arrows, a calendar of
appointments, a kanban board and a Gantt chart. They are declared like any other page, without Razor, and dragging in
them saves like the card.

## Diagrams (`DiagramPage<T>`)

A diagram page draws the rows of a table as nodes and the relations between them as
arrows, with [Z.Blazor.Diagrams](https://github.com/Blazor-Diagrams/Blazor.Diagrams) (MIT) as the canvas engine. It is
declared like any other page: the extension only references `DotFoundry.Sdk`, and the node is rendered with Blueprint
components (`BbItem` with icon, title, subtitle, badges and the chosen fields; a link's label is a
`BbBadge`). Everything that is shown and everything the user can do is declared in `Build`: what each node
shows and with which shape, how arrows are drawn, how nodes are placed and with how much space, zoom and permissions.

```csharp
[Page(UsageCategory.Lists), Caption("Customer Network")]
public class CustomerNetworkDiagram : DiagramPage<Customer>
{
    protected override void Build(DiagramBuilder<Customer> diagram)
    {
        // The node
        diagram.Title(c => c.Name);                                   // required: the node's text
        diagram.Subtitle(c => c.No);                                  // small, below the title
        diagram.Icon(Icon.Building2);
        diagram.Badge(c => c.Status);                                 // badge in the header, with the value's [Style]
        diagram.Accent(c => c.Status);                                // stripe and icon in the color of the value's [Style]
        diagram.Field(c => c.Kind);                                   // node lines, always read-only
        diagram.Field(c => c.Balance).Format("N2");
        diagram.NodeSize(DiagramNodeSize.Medium);                     // Compact (12 rem) | Medium (16 rem) | Wide (20 rem)
        diagram.NodeShape(DiagramNodeShape.Card);                     // Card | Rounded | Plain

        // The arrows
        diagram.Links<CustomerLink>(l => l.FromNo, l => l.ToNo)       // one arrow per row of the link table
            .Label<CustomerLink, CustomerLinkKind>(l => l.Kind)       // label on the arrow
            .Style<CustomerLink, CustomerLinkKind>(l => l.Kind)       // arrow color from the value's [Style]
            .Line(DiagramLine.Orthogonal)                             // Orthogonal | Straight | Curved
            .Arrows(DiagramArrows.Forward)                            // None | Forward | Both  (Directed(false) = None)
            .Width(2)                                                 // stroke width, from 1 to 6
            .Labels(true)                                             // false: no label even if there is a Label
            .CardPage<CustomerLinkCard>();                            // double-clicking the arrow opens its card
        diagram.CardPage<CustomerCard>();                             // double-clicking the node navigates to its card
        diagram.OrderBy(c => c.No);

        // Placement and the canvas
        diagram.Arrangement(DiagramArrangement.Layered);              // Layered (by links) | Grid
        diagram.Direction(DiagramDirection.LeftToRight);              // LeftToRight | TopToBottom (an org chart)
        diagram.Spacing(betweenNodes: 56, betweenLayers: 160);        // pixels without zoom (the default values)
        diagram.Margin(64);                                           // around the whole set when fitting
        diagram.Zoom(DiagramZoom.Fit, min: 0.2, max: 2);              // Fit (fit to view, without enlarging) | Natural (100 %)
        diagram.MaxNodes(100);                                        // 200 by default, 1000 at most

        // What the user can do
        diagram.Movable();                                            // drag nodes (saved); false: fixed and no "Arrange"
        diagram.Zoomable();                                           // false: fixed zoom
        diagram.MultiSelect();                                        // false: one node at a time, no selection box
        diagram.Editable(create: true, delete: true);                 // create links by dragging and delete the selected one
        diagram.FactBox<CustomerDetailsFactBox>();
    }
}
```

- **Nodes**: the table's rows, with `Where(...)` as fixed filters and `OrderBy(...)`. At most `MaxNodes` are loaded
  (the header says how many are left out). `Key(...)` is the field links use to point to the node; if the table
  has a single business key it does not need to be declared. `Title` is required; `Subtitle`, `Badge` (as many as you
  want) and `Field` are optional. `Accent` colors the left stripe and the icon according to the value's `FieldStyle`: the
  enum member's `[Style]`, or favorable/subordinate for a boolean; the colors are the theme variables
  (primary, success, warning, danger, info), so they follow dark mode.
- **Links**: `Links<TLink>(from, to)` over a link table whose two fields have the type of the node key
  (normally they carry `[TableRelation]`), or `Parent(c => c.ParentNo)` for a tree over the table itself. `Line`,
  `Arrows`, `Width`, `Labels` and `Style` (color from the `FieldStyle` of the value of a field of the link row) decide the
  arrow's look; with nothing declared, right-angled, with a head at the target, width 2, label and the theme's muted
  color.
- **Positions**: on load, nodes are placed in layers following the arrows (`Layered`, topological order; cycles
  are cut; layers are centered on each other) or in a grid (`Grid`), in the `Direction` direction and with the `Spacing`
  separation (the size assumed for each node comes from `NodeSize` and how many lines it shows). Dragging a node
  saves its position per company in the system table `dotfoundry.diagram_layout` (diagram, node, x, y) and it is
  respected on later loads; **Arrange** forgets the saved positions and places the nodes again. **Fit** frames all
  nodes with the declared `Margin`, without enlarging beyond the natural size (`Zoom(Natural)` opens at 100 %, centered).
- **Selection and actions**: a click selects (Shift for several; the selection box by dragging over the background,
  except with `MultiSelect(false)`) and FactBoxes follow the current node; the page's `[PageAction]`s run on
  the selected nodes, as in a list. **Open** and double-click navigate to the card (back returns to the diagram).
- **Editable**: with a link table, `Editable(create: true)` and insert permission on it, the selected node shows a
  handle on its right; dragging it to another node inserts a row (the link table's `OnInsert` can reject it, for example
  a link to itself). With `Editable(delete: true)` and delete permission, **Delete link** or the Delete key deletes the
  row of the selected link. `Editable()` is both. Nodes are never deleted from the diagram: that is done from their
  card or list. `Movable(false)` keeps the nodes fixed.
- **Filters in the address**: like a list, `/customer-network?No=C0001|C0002` draws only those nodes (and
  the arrows between them), added to the diagram's `Where`s. That is how the diagram of a single record is shown: an
  action opens it with `context.OpenFiltered<TDiagram>(...)` (for example, the flow of a single document).
- **Permissions**: nodes require reading the table; without read access to the link table the diagram has no arrows;
  without insert, no handle; without delete, no **Delete link**.
- **Validation** (`MetadataCompiler`): `DF0060` the title, subtitle, a badge, a field, the color field or a
  filter is not a field of the table, or there is no key to link with; `DF0061` the link table is not installed,
  its source/target fields (or the parent field) do not have the key's type, or the label or color field are not
  its fields.

It is the only non-Blueprint stylesheet the application loads: `_content/Z.Blazor.Diagrams/style.min.css` is the
canvas's structural one (positioning of layers, nodes and links, without colors or typography) and is needed for the
diagram to work; its default theme (`default.styles.css`) is not loaded. Next to its `script.min.js`,
`_content/DotFoundry.UI/js/diagrams.js` is loaded, a patch of a few lines over its size observers (it catches the error
of the .NET call when the node has already been removed, which the library lets escape to the console). Colors of
arrows, stripes and selection come from the theme variables (`--primary`, `--alert-success`, `--alert-warning`,
`--destructive`, `--alert-info`, `--muted-foreground`), so dark mode just works.

## Calendar, kanban and Gantt

Three more page types that draw a table's rows without writing Razor, with
Blueprint components: `CalendarPage<T>` (the Scheduler), `KanbanPage<T>` (connected Sortable lists) and
`GanttPage<T>` (the Gantt). They are declared like the diagram and share the basics of `PlanningBuilder`:

| Method | What it does |
| --- | --- |
| `Title(x => x.Field)` | Required: the text of each appointment, card or task |
| `Field(...)` | Fields shown with the title (read-only, with their control; returns the `FieldBuilder`) |
| `Color(x => x.State)` | Color from the value's `FieldStyle` (the enum member's `[Style]`; for a boolean, favorable if true) |
| `Where(field, "filter")` / `Where(field, operator, value)` | Fixed filters (those in the address are added) |
| `OrderBy(...)`, `MaxRows(n)` | Order and maximum rows (200 by default, 1000 at most); they are not paged |
| `Editable(false)` | Read-only: nothing is dragged; the card still opens |
| `CardPage<TCard>()`, `FactBox<TPart>()` | The card for "Open" and double-click (by default, the table's first) and FactBoxes that follow the selection |

Dragging **saves like the card**: `PlanningService.ChangeAsync` reads the row with its version, validates each field
that changes (`OnValidate`, `OnValidateAsync` with `IDataContext` and the `OnAfterValidate` subscribers) and saves it with
`OnModify`/`OnBeforeModify`. If something rejects it, the row does not change, the view goes back to how it was and the
error is shown at the top. Permission to modify the table (without it, everything is read-only) and to run the page are
required.

### Calendar

```csharp
[Page(UsageCategory.Tasks), Caption("Booking Calendar")]
public class BookingCalendar : CalendarPage<Booking>
{
    protected override void Build(CalendarBuilder<Booking> calendar)
    {
        calendar.Start(b => b.Date, b => b.StartTime).End(b => b.EndTime);  // day and time separate; or Start(b => b.StartsAt)
        calendar.Title(b => b.CustomerName).Color(b => b.Status).Resource(b => b.ResourceCode);
        calendar.Field(b => b.ServiceName);
        calendar.Where(b => b.Status, Booking.ActiveFilter);
        calendar.View(CalendarView.Week).Hours(7, 21).Slots(15);           // Day | Week | WorkWeek | Month
        calendar.CardPage<BookingCard>();
    }
}
```

- **Start**: a `DateTime`, `DateTimeOffset` or `DateOnly` (an all-day appointment), or a `DateOnly` and a `TimeOnly` with
  `Start(day, time)`. **End**: `End(...)` of the same type (a `TimeOnly` if the time is separate; a `DateOnly` counts the
  whole day) or `Duration(x => x.Minutes)` on an `int`; with neither, a slot. Times are UTC, as the platform stores
  them.
- **Resource** (optional): one lane per resource with its filter. They come from the related table (with its
  `DisplayField`) if the field has `[TableRelation]`, from the members if it is an enum, or from the appointments' values.
- **Dragging** an appointment moves it to another time, day or resource; **stretching it** changes the end (or the
  duration). Double-click opens the Scheduler's editor with the appointment, "Open card" and, if it can be edited, title,
  times and resource; **Delete** deletes it (with delete permission). On an empty slot, the editor offers "Open new
  card": the new card with the day, time and resource set (`?Date=…&StartTime=…`); "New" in the bar opens the empty card.
- The appointments of what is visible are read (the day, the week from Monday to Sunday or the six weeks of the month).
- `DF0089`: the title, a field, the color, a filter or the resource are not fields of the table, the start is not a
  date, the end does not have the start's type or the duration is not `int`.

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
        board.Badge(t => t.Priority);                                   // badge on the right of the card
        board.Color(t => t.Priority);
        board.CardPage<TaskCard>();
    }
}
```

- **Columns**: the enum members (with their `[Caption]` and the color of their `[Style]`) or the rows of the related
  table if the field has `[TableRelation]`; `Columns(TaskState.ToDo, TaskState.Done)` chooses which ones and in what
  order. Each column reads at most `MaxRows` cards and shows the total.
- **Dropping** a card in another column validates and saves that field; `Limit(column, n)` rejects the one that would
  fill the column (the header shows `total / limit` and turns red when reached).
- **Order** (optional): an `int` field; with it, dragging within the column reorders and the target column is
  renumbered 10, 20, 30... Without it, cards follow the page's `OrderBy` and are not reordered by hand.
- Click selects (FactBoxes, page actions), double-click opens the card.
- `DF0090`: the column is not an enum and has no `[TableRelation]`, or it is calculated; a column or a limit are not
  values of the enum; the order is not `int`.

### Gantt

```csharp
[Page(UsageCategory.ReportsAndAnalysis), Caption("Project Plan")]
public class ProjectGantt : GanttPage<ProjectTask>
{
    protected override void Build(GanttBuilder<ProjectTask> gantt)
    {
        gantt.Start(t => t.StartDate).End(t => t.DueDate).Progress(t => t.PercentComplete);
        gantt.Title(t => t.Title).Color(t => t.State);
        gantt.Field(t => t.Assignee);                                   // one more column in the task list
        gantt.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo);
        gantt.Scale(GanttScale.Week).Editable(dates: true, links: true);
        gantt.CardPage<TaskCard>();
    }
}
```

- **Bars**: from `Start` to `End` (dates of the same type; a `DateOnly` end counts the whole day). With only one of the
  two, a milestone; with neither, the row is not shown. `Progress` is a percentage (0–100) in a numeric field.
- **Tree**: `Parent(x => x.Parent)` on the task key. **Dependencies**: `Links<TLink>(source, target)` over
  a link table whose fields have the key's type (`Key(...)` or the single-field business key).
- **Dragging** a bar moves it; its edges change start or end; the diamond, the progress. `Editable(dates, links)`:
  with `links`, dragging from one bar to another inserts the dependency (its `OnInsert` and subscribers can
  reject it) and a selected arrow is deleted with **Delete dependency** (with insert and delete permissions on the
  link table).
- The Gantt toolbar changes the scale (hour to year; `Scale` is the initial one: Day, Week, Month or Quarter) and
  collapses the tree; the today line and shaded weekends are enabled.
- `DF0091`: start and end are not dates of the same type, progress is not numeric, there is a parent or dependencies
  without a key to link with, or the parent or the dependency table's fields do not have the key's type.

All three have a list address (`/booking-calendar`, `/task-board`) with the filters in the query string, appear in
Ctrl+K with their usage category and accept `[PageAction]` (on the selected row), also from an `[ExtendsPage]`. There are
no swimlanes in the kanban and no recurring appointments in the calendar. Samples in Bookings, CRM and Projects;
walkthrough `tests/e2e/planning.mjs`.
