using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

// Widgets de la extensión de ejemplo y el Role Center «Sales Manager» que los coloca. Cada widget es una clase con
// atributos, como una página; cualquier usuario puede añadirlos a su inicio aunque su Role Center no los traiga.

[Caption("Customers")]
public class CustomersCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Icon("users")
        .Description("All customers")
        .OpensPage<CustomerList>();
}

[Caption("Blocked customers")]
public class BlockedCustomersCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.Blocked, FilterOperator.IsTrue)
        .Icon("ban")
        .Description("Need attention")
        .OpensPage<CustomerList>();
}

[Caption("Credit limit")]
public class CreditLimitCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Sum(c => c.CreditLimit)
        .Format("N0")
        .Icon("wallet")
        .Description("Total granted")
        .OpensPage<CustomerList>();
}

[Caption("New this month")]
public class NewCustomersCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.SystemCreatedAt, FilterOperator.DateIs, "ThisMonth")
        .Icon("user-plus")
        .Description("Created this month")
        .OpensPage<CustomerList>();
}

[Caption("Customers by kind")]
public class CustomersByKindChart : ChartWidget<Customer>
{
    protected override void Build(ChartBuilder<Customer> chart) => chart
        .GroupBy(c => c.Kind)
        .Count()
        .Kind(ChartKind.Donut)
        .Icon("chart-pie")
        .OpensPage<CustomerList>();
}

[Caption("Credit by kind")]
public class CreditByKindChart : ChartWidget<Customer>
{
    protected override void Build(ChartBuilder<Customer> chart) => chart
        .GroupBy(c => c.Kind)
        .Sum(c => c.CreditLimit)
        .Format("N0")
        .Kind(ChartKind.HorizontalBar)
        .Icon("chart-bar")
        .OpensPage<CustomerList>();
}

[Caption("Latest customers")]
public class LatestCustomersList : ListWidget<Customer>
{
    protected override void Build(ListWidgetBuilder<Customer> list)
    {
        list.Column(c => c.No);
        list.Column(c => c.Name);
        list.Column(c => c.CreditLimit).Format("N0");
        list.OrderBy(c => c.SystemCreatedAt, descending: true);
        list.Take(6);
        list.Icon("user-round").OpensPage<CustomerList>();
    }
}

[Caption("Sales")]
public class SalesLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Icon("briefcase")
        .Page<CustomerList>("Customers", "table", "Paged list")
        .Page<CustomerScrollList>("Customers (scroll)", "scroll", "Infinite scroll")
        .Page<CustomerCard>("New customer", "user-plus", "Create a customer");
}

/// <summary>Inicio del gestor de ventas; es el perfil por defecto del tenant de ejemplo.</summary>
[Profile("SALES MANAGER", Caption = "Sales Manager", IsDefault = true), Caption("Sales Manager")]
public class SalesManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<CustomersCue>();
        roleCenter.Widget<BlockedCustomersCue>();
        roleCenter.Widget<NewCustomersCue>();
        roleCenter.Widget<CreditLimitCue>();
        roleCenter.Widget<LatestCustomersList>().Size(5, 7);
        roleCenter.Widget<CustomersByKindChart>().Size(4, 7);
        roleCenter.Widget<SalesLinks>().Size(3, 7);
        roleCenter.Widget<CreditByKindChart>().Size(6, 7);
        roleCenter.Widget<SalesByYearChart>().Size(6, 7);
    }
}
