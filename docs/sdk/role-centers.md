# Role Centers and widgets

**English** · [Español](../es/sdk/role-centers.md)

The home page is the **Role Center** of the user's profile. An extension declares
widgets and a Role Center that places them; each user can then change their own layout (see
`tests/Fixtures/Acme.Customers/RoleCenters/SalesManagerRoleCenter.RoleCenter.cs` with its `Widgets/` and `src/DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`).

```csharp
[Caption("Blocked customers")]
public class BlockedCustomersCue : CueWidget<Customer>              // cue: count or sum, opens the filtered list
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.Blocked, FilterOperator.IsTrue)               // fixed filters; also passed to the list it opens
        .Icon(Icon.Ban).Description("Need attention")
        .OpensPage<CustomerList>();                                 // by default, the table's first list
}

[Caption("Credit limit")]
public class CreditLimitCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue.Sum(c => c.CreditLimit).Format("N0").Icon(Icon.Wallet);
}

[Caption("Customers by kind")]
public class CustomersByKindChart : ChartWidget<Customer>          // chart: GroupBy + Count/Sum; Bar, StackedBar, Line, Area, Pie…
{
    protected override void Build(ChartBuilder<Customer> chart) => chart.GroupBy(c => c.Kind).Count().Kind(ChartKind.Donut);
}

[Caption("Latest customers")]
public class LatestCustomersList : ListWidget<Customer>            // summary list: columns, order and Take; a row opens its card
{
    protected override void Build(ListWidgetBuilder<Customer> list)
    {
        list.Column(c => c.No); list.Column(c => c.Name);
        list.OrderBy(c => c.SystemCreatedAt, descending: true).Take(6);
    }
}

[Caption("Sales")]
public class SalesLinks : LinksWidget                               // quick links to pages (by type) or addresses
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
        roleCenter.Widget<CustomersCue>();                          // without At, right after the previous one (12 columns)
        roleCenter.Widget<BlockedCustomersCue>();
        roleCenter.Widget<LatestCustomersList>().Size(5, 7);        // width in columns and height in 40 px rows
        roleCenter.Widget<CustomersByKindChart>().At(6, 4).Size(4, 7);
    }
}
```

- **Widgets**: five types, `CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget` and `ValueWidget<T>` (see
  "Charts and cues by period and value widgets"). They are identified by their
  type name, carry `[Caption]` and go into the tenant's **catalog** (`MetadataModel.Widgets`): any user
  can add a widget from any installed extension to their home page. Fixed filters (`Where`) use the same
  operators as lists (`FilterOperator`) or a filter (`.Where(t => t.DueDate, "<t")`, also with relative
  dates, which are recalculated on each load), also on calculated fields (FlowFields, like `%me` in an
  `Exist`), and aggregates (`Count`, `Sum`, `GroupBy`) are calculated in SQL.
- **Role Center**: `RoleCenter` with `Build`, which places widgets on a 12-column grid (`At`, `Size`; without `At`
  they are placed from left to right; a widget that would cover one placed before it moves down until it is clear). The `[Profile]` on the class creates the profile in `dotfoundry.profile` the first time
  the extension is seen (it is not overwritten afterwards); `IsDefault` makes it the profile for users without a profile, if
  there was no default one already. A new environment, with no extensions, already has one: `ADMINISTRATOR` ("Platform
  Administrator", `DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`), with technical information about the environment (installed
  and pending extensions, companies, profiles and links to the system pages). That is why
  installing an extension with `IsDefault` later does not change the home page of those who have not chosen a profile.
- **Profiles**: `dotfoundry.profile` (code, caption, Role Center, default) is managed from the
  **Profiles** page (`Ctrl+K`, Administration group). The profile card picks its Role Center from a dropdown of the Role
  Centers of the installed extensions (virtual table `dotfoundry.role_center_page`, read from the model; the stored value is
  the page's full type name, and the dropdown and the list show only its caption). A profile whose Role Center is no
  longer installed (its extension was uninstalled) is deleted, together with the users' choice of it, the next time a
  home page is resolved; those users go back to the default profile. Each user chooses their profile in the dropdown on the right of the home page or in "My
  settings" (`dotfoundry.user_profile`); without a choice, the default profile. The administrator assigns each user's
  profile on the user card (**Users** page). The three places write the same row: what a user picks is a profile, and the
  profile carries the Role Center.
- **Permissions**: a widget is only rendered (and offered in "Add widget") if the acting user can read its table (or, for a value
  widget, those of `Reads<T>()`); clicking a
  widget only opens pages they can run and links to pages without permission do not appear (see `docs/security.md`).
- **Per-user layout**: "Edit layout" on the home page (Blueprint Dashboard Grid) lets you move, resize,
  remove and add widgets; "Save" stores it in `dotfoundry.role_center_layout` for that user and that Role Center and
  "Restore default" goes back to the declared one. A saved widget whose extension is uninstalled is skipped when rendering.
- **Navigation**: a cue navigates to its list with the filters set in the address (the user sees them
  in the columns and can remove them); a chart segment adds the filter of its group; a row of the summary list
  opens its card; `OpensUrl` is for what is not a declarative page (the `/jobs` dashboard, an external website).
- **Metadata errors**: a widget on a table that is not installed or that fails to build is `DF0015`;
  a Role Center that places an unknown or repeated widget, `DF0016`.

## Charts and cues by period and value widgets

A chart groups by periods of a date, with series, and a cue is limited to the current period and
compared with another. The boundaries are computed in the **user's time zone** (see "Time zone" below).

```csharp
[Caption("Decisions by month")]
public class DecisionsByMonth : ChartWidget<Decision>
{
    protected override void Build(ChartBuilder<Decision> chart) => chart
        .GroupBy(d => d.DecidedAt, DatePeriod.Month)    // Day, Week (starts on Monday), Month, Quarter or Year
        .Periods(12)                                    // the last 12 up to the current one (12 by default, 60 at most)
        .Series(d => d.Result)                          // one series per value; from 8 on, the rest go into "Other"
        .Kind(ChartKind.StackedBar);                    // Bar, HorizontalBar, StackedBar, Line, Area, Pie, Donut
}

[Caption("Approved this month")]
public class ApprovedThisMonth : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Where(d => d.Result, "Approved")
        .Period(d => d.DecidedAt, DatePeriod.Month)     // only this month's rows
        .Compare(Comparison.PreviousPeriod, Better.Higher);  // change versus last month, green if it goes up
}

[Caption("Approval rate")]
public class ApprovalRate : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Rate(r => r.Where(d => d.Result, "Approved"))  // those that also meet this out of all, as a percentage (P1)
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
        .Reads<ApprovalStep>();                         // only visible to those who can read that table
}
```

- **By period**: `GroupBy(field, DatePeriod.X)` on a `DateOnly`, `DateTime` or `DateTimeOffset` (`DF0323` otherwise).
  Each row's period is a `CASE` over the precomputed boundaries (`DatePeriods`, in `DotFoundry.Data/Querying`), so
  grouping happens in SQL and the boundary is exact in the user's time zone; periods without rows come out as 0 so the line
  has no gaps. Clicking a period opens the list with that range (`?DecidedAt=2026-10-01..2026-10-31`) and, with series,
  also with the clicked series.
- **Series**: `Series(field)` adds a second grouping, on any chart except pie and donut (`DF0324`). The
  series are sorted by their weight and rendered with the theme colors (`--chart-1`...`--chart-5`).
- **Cue by period**: `Period(date, DatePeriod.X)` counts or sums only the current period (and opens the list with it);
  `Compare(Comparison.PreviousPeriod | SamePeriodLastYear, Better.Higher | Lower)` shows the change in a green or red
  badge; without `Period` it is `DF0324`. `Rate(r => r.Where(...))` divides what also meets those filters by the total
  (without rows, "—").
- **Value widget** (`ValueWidget<T>`, `WidgetKind.Value`): the figure is computed by the extension in C#, with the type
  declared and checked by the C# compiler, like a Vue `computed`: `int`, `long`, `decimal`, `double` or
  `TimeSpan` (`DF0325` with another; a `TimeSpan` is rendered as a duration, "3 h 20 min"). `ComputeAsync` receives the
  `IDataContext` and the `WidgetPeriod` (`Start`/`End` as UTC instants, `StartDate`/`EndDate` as dates, end excluded;
  without `Period`, `IsAll` and all time); with `Compare` it is called twice. It runs in an `ExtensionExecution` inside
  a transaction that is never committed, with a 5 s limit (`WidgetDataService.ValueTimeout`): an error or a
  timeout is shown in the widget and the rest of the home page carries on. Extension code does not go through permissions, so
  `Reads<T>()` declares the tables it reads and the widget is only offered and rendered to those who can read them.

### Time zone

Days, weeks and months start at midnight in the user's time zone (`UserTimeZone`): the one chosen in
*My settings*; otherwise, the browser's (`Intl.DateTimeFormat().resolvedOptions().timeZone`, which `Routes.razor` reads when
opening the circuit); otherwise, the environment's (*Time zone* field on the environment card, for what runs without a browser:
jobs, API, emails); otherwise, the platform's `DotFoundry:TimeZone`; and otherwise, UTC. Dates with time are still stored in
UTC: the time zone only decides where each period is cut. Names are IANA (`Europe/Madrid`); the offered time zones
come from the *Time Zones* virtual table (`dotfoundry.time_zone`).
