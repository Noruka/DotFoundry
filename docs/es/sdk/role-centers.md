# Role Centers y widgets

[English](../../sdk/role-centers.md) · **Español**

La página de inicio es el **Role Center** del perfil del usuario. Una extensión declara
widgets y un Role Center que los coloca; cada usuario puede después cambiar su propia disposición (ver
`tests/Fixtures/Acme.Customers/RoleCenters/SalesManagerRoleCenter.RoleCenter.cs` con sus `Widgets/` y `src/DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`).

```csharp
[Caption("Blocked customers")]
public class BlockedCustomersCue : CueWidget<Customer>              // indicador: recuento o suma, abre la lista filtrada
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.Blocked, FilterOperator.IsTrue)               // filtros fijos; van también a la lista que abre
        .Icon(Icon.Ban).Description("Need attention")
        .OpensPage<CustomerList>();                                 // por defecto, la primera lista de la tabla
}

[Caption("Credit limit")]
public class CreditLimitCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue.Sum(c => c.CreditLimit).Format("N0").Icon(Icon.Wallet);
}

[Caption("Customers by kind")]
public class CustomersByKindChart : ChartWidget<Customer>          // gráfico: GroupBy + Count/Sum; Bar, StackedBar, Line, Area, Pie…
{
    protected override void Build(ChartBuilder<Customer> chart) => chart.GroupBy(c => c.Kind).Count().Kind(ChartKind.Donut);
}

[Caption("Latest customers")]
public class LatestCustomersList : ListWidget<Customer>            // lista resumida: columnas, orden y Take; una fila abre su ficha
{
    protected override void Build(ListWidgetBuilder<Customer> list)
    {
        list.Column(c => c.No); list.Column(c => c.Name);
        list.OrderBy(c => c.SystemCreatedAt, descending: true).Take(6);
    }
}

[Caption("Sales")]
public class SalesLinks : LinksWidget                               // enlaces rápidos a páginas (por tipo) o direcciones
{
    protected override void Build(LinksBuilder links) => links
        .Page<CustomerList>("Customers", "table")
        .Page<ExtensionPackageList>("Extensions", "package");
}

[Profile("SALES MANAGER", Caption = "Sales Manager", IsDefault = true), Caption("Sales Manager")]
public class SalesManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<CustomersCue>();                          // sin At, a continuación del anterior (12 columnas)
        roleCenter.Widget<BlockedCustomersCue>();
        roleCenter.Widget<LatestCustomersList>().Size(5, 7);        // ancho en columnas y alto en filas de 40 px
        roleCenter.Widget<CustomersByKindChart>().At(6, 4).Size(4, 7);
    }
}
```

- **Widgets**: cinco tipos, `CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget` y `ValueWidget<T>` (ver
  «Gráficos e indicadores por periodo y widgets de valor»). Se identifican por su
  nombre de tipo, llevan `[Caption]` y entran en el **catálogo** del tenant (`MetadataModel.Widgets`): cualquier usuario
  puede añadir a su inicio un widget de cualquier extensión instalada. Los filtros fijos (`Where`) usan los mismos
  operadores que las listas (`FilterOperator`) o un filtro (`.Where(t => t.DueDate, "<t")`, también con fechas
  relativas, que se recalculan en cada carga), también sobre campos calculados (FlowFields, como `%me` en un
  `Exist`), y los agregados (`Count`, `Sum`, `GroupBy`) se calculan en SQL.
- **Role Center**: `RoleCenter` con `Build`, que coloca widgets en una rejilla de 12 columnas (`At`, `Size`; sin `At`
  se colocan de izquierda a derecha; un widget que taparía a uno colocado antes baja hasta quedar libre). El `[Profile]` sobre la clase crea el perfil en `dotfoundry.profile` la primera vez
  que se ve la extensión (no se sobrescribe después); `IsDefault` lo hace el perfil de los usuarios sin perfil, si
  no había ya uno por defecto. Un entorno nuevo, sin extensiones, ya tiene uno: `ADMINISTRATOR` («Platform
  Administrator», `DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`), con información técnica del entorno (extensiones
  instaladas y pendientes, empresas, perfiles y enlaces a las páginas del sistema). Por eso
  instalar después una extensión con `IsDefault` no cambia el inicio de quien no ha elegido perfil.
- **Perfiles**: `dotfoundry.profile` (código, caption, Role Center, por defecto) se administra desde la página
  **Profiles** (`Ctrl+K`, grupo Administration). La ficha del perfil elige su Role Center en un desplegable con los Role
  Centers de las extensiones instaladas (tabla virtual `dotfoundry.role_center_page`, leída del modelo; el valor guardado
  es el nombre completo del tipo de la página, y el desplegable y la lista muestran solo su título). Un perfil cuyo Role
  Center ya no está instalado (se desinstaló su extensión) se borra, junto con la elección de los usuarios, la próxima vez
  que se resuelve una página de inicio; esos usuarios vuelven al perfil por defecto. Cada usuario elige su perfil en el desplegable de la derecha del inicio o
  en «My settings» (`dotfoundry.user_profile`); sin elección, el perfil por defecto. El administrador asigna el perfil de
  cada usuario en la ficha del usuario (página **Users**). Los tres sitios escriben la misma fila: lo que elige un
  usuario es un perfil, y el perfil lleva el Role Center.
- **Permisos**: un widget solo se pinta (y se ofrece en «Add widget») si quien actúa puede leer su tabla (o, uno de
  valor, las de `Reads<T>()`); pulsar un
  widget solo abre páginas que puede ejecutar y los enlaces a páginas sin permiso no aparecen (ver `docs/es/security.md`).
- **Disposición por usuario**: «Edit layout» en el inicio (Dashboard Grid de Blueprint) permite mover, redimensionar,
  quitar y añadir widgets; «Save» la guarda en `dotfoundry.role_center_layout` para ese usuario y ese Role Center y
  «Restore default» vuelve a la declarada. Un widget guardado cuya extensión se desinstale se omite al pintar.
- **Navegación**: un indicador navega a su lista con los filtros puestos en la dirección (el usuario los ve
  en las columnas y puede quitarlos); un tramo del gráfico añade el filtro de su grupo; una fila de la lista resumida
  abre su ficha; `OpensUrl` sirve para lo que no es una página declarativa (el panel `/jobs`, una web externa).
- **Errores de metadatos**: un widget sobre una tabla que no está instalada o que falla al construirse es `DF0015`;
  un Role Center que coloca un widget desconocido o repetido, `DF0016`.

## Gráficos e indicadores por periodo y widgets de valor

Un gráfico agrupa por periodos de una fecha, con series, y un indicador se acota al periodo actual y
se compara con otro. Los cortes se hacen en la **zona horaria del usuario** (ver «Zona horaria» abajo).

```csharp
[Caption("Decisions by month")]
public class DecisionsByMonth : ChartWidget<Decision>
{
    protected override void Build(ChartBuilder<Decision> chart) => chart
        .GroupBy(d => d.DecidedAt, DatePeriod.Month)    // Day, Week (empieza el lunes), Month, Quarter o Year
        .Periods(12)                                    // los últimos 12 hasta el actual (por defecto 12, máximo 60)
        .Series(d => d.Result)                          // una serie por valor; a partir de 8, el resto en «Other»
        .Kind(ChartKind.StackedBar);                    // Bar, HorizontalBar, StackedBar, Line, Area, Pie, Donut
}

[Caption("Approved this month")]
public class ApprovedThisMonth : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Where(d => d.Result, "Approved")
        .Period(d => d.DecidedAt, DatePeriod.Month)     // solo las filas de este mes
        .Compare(Comparison.PreviousPeriod, Better.Higher);  // variación frente al mes pasado, verde si sube
}

[Caption("Approval rate")]
public class ApprovalRate : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Rate(r => r.Where(d => d.Result, "Approved"))  // las que además cumplen esto entre todas, como porcentaje (P1)
        .Period(d => d.DecidedAt, DatePeriod.Month);
}

[Caption("Average approval time")]
public sealed class AverageApprovalTime : ValueWidget<TimeSpan>
{
    protected override Task<TimeSpan> ComputeAsync(IDataContext data, WidgetPeriod period, CancellationToken ct)
    {
        var steps = data.Query<ApprovalStep>().Where(s => s.DecidedAt >= period.Start && s.DecidedAt < period.End).ToList();
        return Task.FromResult(steps.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)steps.Average(s => (s.DecidedAt - s.CreatedAt).Ticks)));
    }

    protected override void Build(ValueWidgetBuilder value) => value
        .Period(DatePeriod.Month).Compare(Comparison.PreviousPeriod, Better.Lower)
        .Reads<ApprovalStep>();                         // solo lo ve quien puede leer esa tabla
}
```

- **Por periodo**: `GroupBy(campo, DatePeriod.X)` sobre un `DateOnly`, `DateTime` o `DateTimeOffset` (`DF0323` si no).
  El periodo de cada fila es un `CASE` sobre las fronteras ya calculadas (`DatePeriods`, en `DotFoundry.Data/Querying`), así
  que se agrupa en SQL y el corte es exacto en la zona del usuario; los periodos sin filas salen con 0 para que la línea
  no tenga huecos. Pulsar un periodo abre la lista con ese tramo (`?DecidedAt=2026-10-01..2026-10-31`) y, con series,
  también con la serie pulsada.
- **Series**: `Series(campo)` añade una segunda agrupación, en cualquier gráfico salvo tarta y anillo (`DF0324`). Las
  series se ordenan por su peso y se pintan con los colores del tema (`--chart-1`…`--chart-5`).
- **Indicador por periodo**: `Period(fecha, DatePeriod.X)` cuenta o suma solo el periodo actual (y abre la lista con él);
  `Compare(Comparison.PreviousPeriod | SamePeriodLastYear, Better.Higher | Lower)` pone la variación en una insignia
  verde o roja; sin `Period` es `DF0324`. `Rate(r => r.Where(…))` divide lo que cumple además esos filtros entre el total
  (sin filas, «—»).
- **Widget de valor** (`ValueWidget<T>`, `WidgetKind.Value`): la cifra la calcula la extensión en C#, con el tipo
  declarado y comprobado por el compilador de C#, como un `computed` de Vue: `int`, `long`, `decimal`, `double` o
  `TimeSpan` (`DF0325` con otro; un `TimeSpan` se pinta como duración, «3 h 20 min»). `ComputeAsync` recibe el
  `IDataContext` y el `WidgetPeriod` (`Start`/`End` como instantes UTC, `StartDate`/`EndDate` como fechas, fin excluido;
  sin `Period`, `IsAll` y todo el tiempo); con `Compare` se llama dos veces. Corre en un `ExtensionExecution` dentro de
  una transacción que nunca se confirma, con un límite de 5 s (`WidgetDataService.ValueTimeout`): un error o el tiempo
  agotado se ven en el widget y el resto del inicio sigue. El código de extensión no pasa por los permisos, así que
  `Reads<T>()` declara las tablas que lee y el widget solo se ofrece y se pinta a quien puede leerlas.

### Zona horaria

Los días, semanas y meses empiezan a medianoche en la zona del usuario (`UserTimeZone`): la que elige en
*My settings*; si no, la de su navegador (`Intl.DateTimeFormat().resolvedOptions().timeZone`, que `Routes.razor` lee al
abrir el circuito); si no, la del entorno (campo *Time zone* de la ficha del entorno, para lo que corre sin navegador:
jobs, API, correos); si no, `DotFoundry:TimeZone` de la plataforma; y si no, UTC. Las fechas con hora se siguen guardando en
UTC: la zona solo decide dónde corta cada periodo. Los nombres son IANA (`Europe/Madrid`); las zonas que se ofrecen
salen de la tabla virtual *Time Zones* (`dotfoundry.time_zone`).
