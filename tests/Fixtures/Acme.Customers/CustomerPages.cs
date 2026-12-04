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
    [PageAction("Block", Icon = "ban", Promoted = true, Confirm = "Block {count} customer(s)? They will not be able to place orders.", Destructive = true, Permission = "Modify")]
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

    [PageAction("Unblock", Icon = "circle-check", Promoted = true)]
    public void Unblock(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.Blocked = false;
    }

    /// <summary>In the "Actions" menu, inside the "Credit" submenu.</summary>
    [PageAction("Raise credit limit 10%", Icon = "trending-up", Group = "Credit")]
    public void RaiseCreditLimit(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.CreditLimit = Math.Round(customer.CreditLimit * 1.10m, 2);
    }

    /// <summary>
    /// A business error: everything the action changed is rolled back and the message reaches the UI.
    /// </summary>
    [PageAction("Clear credit limit", Icon = "circle-x", Group = "Credit", Confirm = "Set the credit limit of {count} customer(s) to zero?")]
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
    [PageAction("Customer statistics", Icon = "chart-bar", Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)
    {
        var customers = context.Data.Query<Customer>();
        var total = customers.Count();
        var blocked = customers.Count(c => c.Blocked);
        var credit = total == 0 ? 0 : customers.Sum(c => c.CreditLimit);
        context.Message(T("{0} customers, {1} blocked, {2:N2} total credit.", total, blocked, credit));
    }

    /// <summary>Navigation: opens another page stacked on top of this one.</summary>
    [PageAction("Customers (scroll)", Icon = "rows-3", Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();

    /// <summary>The customer network as a diagram (nodes and links), stacked on top of the list.</summary>
    [PageAction("Customer network", Icon = "workflow", Area = ActionArea.Navigation)]
    public void OpenNetwork(ActionContext<Customer> context) => context.Open<CustomerNetworkDiagram>();
}

/// <summary>The same list with infinite scrolling (virtualized batches of 50), to compare both paging modes.</summary>
[Page(UsageCategory.Lists), Caption("Customers (scroll)")]
public class CustomerScrollList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.Name);
        list.Column(c => c.CreditLimit).Format("N2");
        list.Column(c => c.Kind);
        list.CardPage<CustomerCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.InfiniteScroll);
    }
}

[Page, Caption("Customer Card")]
public class CustomerCard : CardPage<Customer>
{
    protected override void Build(CardBuilder<Customer> card)
    {
        // FastTabs: each group collapses and, when collapsed, summarizes its promoted fields in its header.
        card.Layout(CardLayout.FastTabs);
        card.Group("General", g =>
        {
            g.Description("Identification and how to reach the customer.");
            g.Field(c => c.No);
            g.Field(c => c.Name).Importance(Importance.Promoted).Placeholder("Company or person name");
            g.Field(c => c.Status).Control(FieldControl.ToggleGroup).Importance(Importance.Promoted);
            g.Field(c => c.Kind);
            g.Field(c => c.Priority).Control(FieldControl.Radio);
            g.Field(c => c.Email).Control(FieldControl.Email).Placeholder("name@example.com");
            g.Field(c => c.Phone).Control(FieldControl.Masked).Mask("999 999 999").Help("Nine digits; the spaces are added for you.");
            g.Field(c => c.Website).Control(FieldControl.Url);
            g.Field(c => c.OpeningTime);                                   // TimeOnly: time editor
            g.Field(c => c.CustomerSince);
            g.Field(c => c.LastContactAt).Importance(Importance.Additional);
            g.Field(c => c.Newsletter).Control(FieldControl.Checkbox).Importance(Importance.Additional);
            g.Field(c => c.Blocked).Importance(Importance.Additional);
        });
        card.Group("Commercial", g =>
        {
            g.Field(c => c.Channels).Help("Every channel the customer accepts.");        // [Flags]: multi-select
            g.Field(c => c.Tags).Control(FieldControl.Tags).Placeholder("Add a tag…");
            g.Field(c => c.Rating).Control(FieldControl.Rating).Range(0, 5);
            g.Field(c => c.DiscountPct).Control(FieldControl.Slider).Range(0, 50, 0.5).Format("N1").Importance(Importance.Promoted);
            g.Field(c => c.MonthlyOrders).Control(FieldControl.Stepper).Range(0, 999);
            g.Field(c => c.Satisfaction).Control(FieldControl.Progress).Range(0, 100).Help("Measured by the yearly survey.");
            g.Field(c => c.Color).Control(FieldControl.Color);
        });
        card.Group("Credit", g => g.Field(c => c.CreditLimit).Control(FieldControl.Currency).Importance(Importance.Promoted));
        card.Group("Notes", g =>
        {
            g.Columns(1).Collapsed();
            g.Field(c => c.Notes).Control(FieldControl.RichText).Placeholder("Anything worth remembering about this customer…");
            g.Field(c => c.Logo).Control(FieldControl.Image);
        });
        card.Group("Statistics", g =>
        {
            g.Collapsed();
            // FlowFields: always read-only, with the value from when the card opened.
            g.Field(c => c.Balance).Format("N2").Style<Customer>(c => c.Balance > c.CreditLimit ? FieldStyle.Unfavorable : FieldStyle.Favorable);
            g.Field(c => c.OpenAmount).Format("N2");
            g.Field(c => c.InvoiceCount);
            g.Field(c => c.LastInvoiceDate);
            g.Field(c => c.AvailableCredit).Format("N2");
            g.Field(c => c.CreditUsedPct).Format("N1");
        });
        // Subpage in the content (like document lines) and a FactBox on the right.
        card.Part<CustomerContactsPart>().Caption("Contact persons").Link<CustomerContact>(c => c.CustomerNo, c => c.No);
        // Inline insertion: "New" adds a comment in the subpage grid, numbered on insert.
        card.Part<CustomerCommentsPart>().Caption("Comments").Link<CustomerComment>(c => c.CustomerNo, c => c.No);
        card.FactBox<CustomerDetailsFactBox>();
    }

    // Card actions: they receive the (tracked) row and whatever they change is saved at the end. The card saves its
    // own changes before running them. With a new (unsaved) row they are disabled.

    [PageAction("Toggle blocked", Icon = "ban", Promoted = true)]
    public void ToggleBlocked(Customer customer, ActionContext<Customer> context)
    {
        customer.Blocked = !customer.Blocked;
        context.Message(customer.Blocked ? T("{0} is now blocked.", customer.Name) : T("{0} is no longer blocked.", customer.Name));
    }

    [PageAction("Contacted today", Icon = "phone", Promoted = true, Tooltip = "Sets the last contact to now")]
    public void ContactedToday(Customer customer) => customer.LastContactAt = DateTimeOffset.UtcNow;

    /// <summary>Page boolean: it is false, so the first action below is hidden and the second is disabled.</summary>
    public bool Off() => false;

    [PageAction("Hidden by a boolean", Icon = "eye-off", Promoted = true, Visible = nameof(Off))]
    public void HiddenByBoolean(ActionContext<Customer> context) { }

    [PageAction("Disabled by a boolean", Icon = "lock", Promoted = true, Enabled = nameof(Off))]
    public void DisabledByBoolean(ActionContext<Customer> context) { }

    [PageAction("All customers", Icon = "rows-3", Area = ActionArea.Navigation)]
    public void OpenList(ActionContext<Customer> context) => context.Open<CustomerList>();

    /// <summary>The same card with groups in tabs, stacked on top of this one.</summary>
    [PageAction("Customer (tabs)", Icon = "panels-top-left", Area = ActionArea.Navigation)]
    public void OpenTabs(Customer customer, ActionContext<Customer> context) => context.Open<CustomerTabsCard>(customer);
}

/// <summary>
/// The customer card with <see cref="CardLayout.Tabs"/>: one tab per group. No category: opened from the card.
/// </summary>
[Page, Caption("Customer (tabs)")]
public class CustomerTabsCard : CardPage<Customer>
{
    protected override void Build(CardBuilder<Customer> card)
    {
        card.Layout(CardLayout.Tabs);
        card.Group("General", g =>
        {
            g.Field(c => c.No);
            g.Field(c => c.Name);
            g.Field(c => c.Status);
            g.Field(c => c.Kind);
            g.Field(c => c.Email).Control(FieldControl.Email);
        });
        card.Group("Commercial", g =>
        {
            g.Field(c => c.Channels);
            g.Field(c => c.Rating).Control(FieldControl.Rating);
            g.Field(c => c.DiscountPct).Control(FieldControl.Stepper).Range(0, 50, 0.5);
            g.Field(c => c.Satisfaction).Control(FieldControl.Progress);
        });
        card.Group("Notes", g =>
        {
            g.Columns(1);
            g.Field(c => c.Notes).Control(FieldControl.Markdown).Help("Markdown here, rich text on the main card: the same column, two editors.");
        });
    }
}
