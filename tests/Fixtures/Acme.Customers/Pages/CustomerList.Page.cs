using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

[Page(UsageCategory.Lists), Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.Name);
        list.Column(c => c.Status).Control(FieldControl.Badge);   // badge with each value's [Style]
        list.Column(c => c.CreditLimit).Format("N2");
        list.Column(c => c.Kind);
        list.Column(c => c.Rating).Control(FieldControl.Rating).Width(130);
        list.Column(c => c.Email).Control(FieldControl.Email);
        list.Column(c => c.CustomerSince);
        list.Column(c => c.Blocked);
        list.Column(c => c.Balance).Format("N2").Style<Customer>(c => c.Balance > c.CreditLimit ? FieldStyle.Unfavorable : FieldStyle.Standard); // FlowFields: sorted and filtered in SQL
        list.Column(c => c.InvoiceCount);
        // Computed: the Sql one sorts and filters like FlowFields; the in-memory one does not.
        list.Column(c => c.AvailableCredit).Format("N2");
        list.Column(c => c.CreditUsedPct).Format("N1");
        list.CardPage<CustomerCard>();
        list.OrderBy(c => c.No);
        list.Paging(PagingMode.Pages, 10);
        // Filter pane: all columns plus tags, which are not a column.
        list.FilterField(c => c.Tags);
        // Right side pane (FactBoxes), which follows the selected row.
        list.FactBox<CustomerDetailsFactBox>();
        list.FactBox<CustomerContactsPart>().Link<CustomerContact>(c => c.CustomerNo, c => c.No);
    }

    // List actions. Those that receive IQueryable<Customer> act on the selection (including "all matching"); those
    // that receive no rows are page actions.

    /// <summary>Promoted: its own button in the bar. Asks for confirmation with the number of rows.</summary>
    [PageAction("Block", Icon = Icon.Ban, Promoted = true, Confirm = "Block {count} customer(s)? They will not be able to place orders.", Destructive = true, Permission = "Modify")]
    public async Task Block(IQueryable<Customer> selected, ActionContext<Customer> context)
    {
        var count = 0;
        foreach (var customer in selected.Where(c => !c.Blocked))
        {
            customer.Blocked = true;
            count++;
        }
        context.Message(count == 0 ? T("The selected customers were already blocked.") : T("{0} customer(s) blocked.", count));
        await Task.CompletedTask;
    }

    [PageAction("Unblock", Icon = Icon.CircleCheck, Promoted = true)]
    public void Unblock(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.Blocked = false;
    }

    /// <summary>In the "Actions" menu, inside the "Credit" submenu.</summary>
    [PageAction("Raise credit limit 10%", Icon = ExtensionIcons.CreditLimit, Group = "Credit")]
    public void RaiseCreditLimit(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.CreditLimit = Math.Round(customer.CreditLimit * 1.10m, 2);
    }

    /// <summary>
    /// A business error: everything the action changed is rolled back and the message reaches the UI.
    /// </summary>
    [PageAction("Clear credit limit", Icon = Icon.CircleX, Group = "Credit", Confirm = "Set the credit limit of {count} customer(s) to zero?")]
    public void ClearCreditLimit(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
        {
            if (customer.Blocked)
                throw new PlatformException(T("Customer {0} is blocked; unblock it before changing its credit.", customer.No));
            customer.CreditLimit = 0;
        }
    }

    /// <summary>Page action: needs no selection. Reports through a notification.</summary>
    [PageAction("Customer statistics", Icon = Icon.ChartBar, Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)
    {
        var customers = context.Data.Query<Customer>();
        var total = customers.Count();
        var blocked = customers.Count(c => c.Blocked);
        var credit = total == 0 ? 0 : customers.Sum(c => c.CreditLimit);
        context.Message(T("{0} customers, {1} blocked, {2:N2} total credit.", total, blocked, credit));
    }

    /// <summary>Navigation: opens another page stacked on top of this one.</summary>
    [PageAction("Customers (scroll)", Icon = Icon.Rows3, Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();

    /// <summary>The customer network as a diagram (nodes and links), stacked on top of the list.</summary>
    [PageAction("Customer network", Icon = Icon.Workflow, Area = ActionArea.Navigation)]
    public void OpenNetwork(ActionContext<Customer> context) => context.Open<CustomerNetworkDiagram>();
}
