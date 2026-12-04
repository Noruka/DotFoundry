using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace Northwind.Crm;

// ---- Servicios (inyectables) ----

public sealed record MonthForecast(DateOnly Month, decimal Weighted);

/// <summary>Previsión del embudo: el importe ponderado de las oportunidades abiertas por mes de cierre previsto.</summary>
public interface IPipelineForecast
{
    IReadOnlyList<MonthForecast> NextMonths(IQueryable<Opportunity> opportunities, int months);
}

public sealed class PipelineForecast(TimeProvider clock) : IPipelineForecast
{
    public IReadOnlyList<MonthForecast> NextMonths(IQueryable<Opportunity> opportunities, int months)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var first = new DateOnly(today.Year, today.Month, 1);
        var until = first.AddMonths(months);
        var open = opportunities.Where(o => !o.Closed && o.ExpectedClose != null && o.ExpectedClose < until)
            .Select(o => new { o.ExpectedClose, o.WeightedAmount }).ToList();
        return Enumerable.Range(0, months).Select(i =>
        {
            var month = first.AddMonths(i);
            // Lo atrasado (cierre previsto ya pasado) cuenta en el mes en curso.
            var weighted = open.Where(o => i == 0 ? o.ExpectedClose < month.AddMonths(1) : o.ExpectedClose >= month && o.ExpectedClose < month.AddMonths(1))
                .Sum(o => o.WeightedAmount);
            return new MonthForecast(month, weighted);
        }).ToList();
    }
}

public sealed class CrmStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IPipelineForecast, PipelineForecast>();
}

// ---- Instalación: datos de demostración por empresa ----

public sealed class CrmLifecycle(INumberSeries numbers) : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Account>().Any()) return;
        // Las series de cuentas y oportunidades y la configuración que las usa. Los datos de partida traen su número
        // escrito, así que las series admiten números manuales.
        await numbers.EnsureAsync("NW-ACC", "Northwind accounts", "NW-5000", manualNos: true);
        await numbers.EnsureAsync("NW-OPP", "Northwind opportunities", "OPP-00001", manualNos: true);
        var setup = await context.Data.SetupAsync<CrmSetup>();
        setup.AccountNos = "NW-ACC";
        setup.OpportunityNos = "NW-OPP";
        await context.Data.SaveChangesAsync(context.CancellationToken);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Account[] accounts =
        [
            new() { No = "NW-1000", Name = "Northwind Group", Type = AccountType.Customer, Industry = Industry.Retail, City = "Seattle", Country = "US", Owner = "Ana", Employees = 4200, AnnualRevenue = 120_000_000, Rating = 5 },
            new() { No = "NW-1010", Name = "Northwind Traders Europe", Type = AccountType.Customer, Industry = Industry.Retail, City = "Madrid", Country = "ES", ParentNo = "NW-1000", Owner = "Ana", Employees = 640, Rating = 4 },
            new() { No = "NW-1020", Name = "Northwind Logistics", Type = AccountType.Partner, Industry = Industry.Manufacturing, City = "Lyon", Country = "FR", ParentNo = "NW-1000", Owner = "Luis", Employees = 310, Rating = 3 },
            new() { No = "CT-2000", Name = "Contoso Health", Type = AccountType.Prospect, Industry = Industry.Healthcare, City = "Boston", Country = "US", Owner = "Luis", Employees = 1500, Rating = 3, Tags = "hospital,enterprise" },
            new() { No = "FB-3000", Name = "Fabrikam Schools", Type = AccountType.Prospect, Industry = Industry.Education, City = "Dublin", Country = "IE", Owner = "Ana", Employees = 90, Rating = 2 },
        ];
        foreach (var account in accounts) context.Data.Add(account);
        context.Data.Add(new Contact { Name = "Maria Garcia", AccountNo = "NW-1010", JobTitle = "CIO", Email = "maria@northwind.example", DecisionMaker = true });
        context.Data.Add(new Contact { Name = "Tom Baker", AccountNo = "CT-2000", JobTitle = "IT Manager", Email = "tom@contoso.example" });
        var deals = new[]
        {
            new Opportunity { No = "NW-1010-001", Title = "Store analytics rollout", AccountNo = "NW-1010", Amount = 48_000, ExpectedClose = today.AddDays(20), Owner = "Ana" },
            new Opportunity { No = "CT-2000-001", Title = "Patient portal", AccountNo = "CT-2000", Amount = 95_000, ExpectedClose = today.AddDays(45), Owner = "Luis" },
            new Opportunity { No = "FB-3000-001", Title = "Classroom licences", AccountNo = "FB-3000", Amount = 12_000, ExpectedClose = today.AddDays(-5), Owner = "Ana" },
        };
        deals[0].MoveTo(OpportunityStage.Negotiation, today);
        deals[1].MoveTo(OpportunityStage.Proposal, today);
        deals[2].MoveTo(OpportunityStage.Qualified, today);
        foreach (var deal in deals) context.Data.Add(deal);
        context.Data.Add(new Activity { AccountNo = "NW-1010", OpportunityNo = "NW-1010-001", Type = ActivityType.Meeting, Subject = "Kick-off with the CIO", Date = today.AddDays(-3), Done = true, Owner = "Ana" });
        context.Data.Add(new Activity { AccountNo = "CT-2000", Type = ActivityType.Call, Subject = "Follow up on the proposal", Date = today.AddDays(2), Owner = "Luis" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}

// ---- Permisos ----

[PermissionSet("NW-CRM", "Northwind CRM: full access")]
public sealed class CrmPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages().AllReports();
}

[PermissionSet("NW-CRM-READ", "Northwind CRM: read only")]
public sealed class CrmReadPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.Read).AllPages().AllReports();
}

// ---- Role Center del comercial ----

[Caption("Open opportunities")]
public class OpenOpportunitiesCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Closed, FilterOperator.IsFalse).Icon("funnel").Description("In the pipeline").OpensPage<OpportunityList>();
}

[Caption("Weighted pipeline")]
public class WeightedPipelineCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Closed, FilterOperator.IsFalse).Sum(o => o.WeightedAmount).Format("N0").Icon("scale").Description("Amount × probability").OpensPage<OpportunityList>();
}

[Caption("Won this month")]
public class WonThisMonthCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Stage, FilterOperator.Equals, OpportunityStage.Won)
        .Period(o => o.ClosedOn, DatePeriod.Month).Compare()
        .Sum(o => o.Amount).Format("N0").Icon("trophy").Description("Closed won").OpensPage<OpportunityList>();
}

[Caption("Overdue deals")]
public class OverdueOpportunitiesCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Closed, FilterOperator.IsFalse).Where(o => o.ExpectedClose, "<t").Icon("alarm-clock").Description("Past their close date").OpensPage<OpportunityList>();
}

[Caption("Pipeline by stage")]
public class PipelineByStageChart : ChartWidget<Opportunity>
{
    protected override void Build(ChartBuilder<Opportunity> chart) => chart
        .Where(o => o.Closed, FilterOperator.IsFalse).GroupBy(o => o.Stage).Sum(o => o.Amount).Format("N0").Kind(ChartKind.Bar).Icon("chart-column").OpensPage<OpportunityList>();
}

[Caption("Won by month")]
public class WonByMonthChart : ChartWidget<Opportunity>
{
    protected override void Build(ChartBuilder<Opportunity> chart) => chart
        .Where(o => o.Stage, FilterOperator.Equals, OpportunityStage.Won)
        .GroupBy(o => o.ClosedOn, DatePeriod.Month).Sum(o => o.Amount).Format("N0").Kind(ChartKind.Bar).Icon("chart-column").OpensPage<OpportunityList>();
}

[Caption("Accounts by industry")]
public class AccountsByIndustryChart : ChartWidget<Account>
{
    protected override void Build(ChartBuilder<Account> chart) => chart.GroupBy(a => a.Industry).Count().Kind(ChartKind.Donut).Icon("chart-pie").OpensPage<AccountList>();
}

[Caption("Closing soon")]
public class ClosingSoonList : ListWidget<Opportunity>
{
    protected override void Build(ListWidgetBuilder<Opportunity> list)
    {
        list.Where(o => o.Closed, FilterOperator.IsFalse);
        list.Column(o => o.Title);
        list.Column(o => o.Amount).Format("N0");
        list.Column(o => o.ExpectedClose);
        list.OrderBy(o => o.ExpectedClose).Take(6);
    }
}

[Caption("My activities this week")]
public class ActivitiesThisWeekList : ListWidget<Activity>
{
    protected override void Build(ListWidgetBuilder<Activity> list)
    {
        list.Where(a => a.Date, FilterOperator.DateIs, "ThisWeek").Where(a => a.Done, FilterOperator.IsFalse);
        list.Column(a => a.Date);
        list.Column(a => a.Subject);
        list.Column(a => a.AccountName);
        list.OrderBy(a => a.Date).Take(6);
    }
}

[Caption("CRM")]
public class CrmLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Page<AccountList>("Accounts", "building-2")
        .Page<ContactList>("Contacts", "contact")
        .Page<OpportunityList>("Opportunities", "funnel")
        .Page<ActivityList>("Activities", "list-checks")
        .Page<AccountHierarchy>("Account hierarchy", "network");
}

[Profile("NW SALES", Caption = "Sales representative"), Caption("Sales Representative")]
public class SalesRepRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<OpenOpportunitiesCue>();
        roleCenter.Widget<WeightedPipelineCue>();
        roleCenter.Widget<WonThisMonthCue>();
        roleCenter.Widget<OverdueOpportunitiesCue>();
        roleCenter.Widget<PipelineByStageChart>().Size(6, 7);
        roleCenter.Widget<ClosingSoonList>().Size(6, 7);
        roleCenter.Widget<ActivitiesThisWeekList>().Size(6, 6);
        roleCenter.Widget<AccountsByIndustryChart>().Size(3, 6);
        roleCenter.Widget<CrmLinks>().Size(3, 6);
        roleCenter.Widget<WonByMonthChart>().Size(12, 7);
    }
}
