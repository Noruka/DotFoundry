using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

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

    [PageAction("Toggle blocked", Icon = Icon.Ban, Promoted = true)]
    public void ToggleBlocked(Customer customer, ActionContext<Customer> context)
    {
        customer.Blocked = !customer.Blocked;
        context.Message(customer.Blocked ? T("{0} is now blocked.", customer.Name) : T("{0} is no longer blocked.", customer.Name));
    }

    [PageAction("Contacted today", Icon = Icon.Phone, Promoted = true, Tooltip = "Sets the last contact to now")]
    public void ContactedToday(Customer customer) => customer.LastContactAt = DateTimeOffset.UtcNow;

    /// <summary>Page boolean: it is false, so the first action below is hidden and the second is disabled.</summary>
    public bool Off() => false;

    [PageAction("Hidden by a boolean", Icon = Icon.EyeOff, Promoted = true, Visible = nameof(Off))]
    public void HiddenByBoolean(ActionContext<Customer> context) { }

    [PageAction("Disabled by a boolean", Icon = Icon.Lock, Promoted = true, Enabled = nameof(Off))]
    public void DisabledByBoolean(ActionContext<Customer> context) { }

    [PageAction("All customers", Icon = Icon.Rows3, Area = ActionArea.Navigation)]
    public void OpenList(ActionContext<Customer> context) => context.Open<CustomerList>();

    /// <summary>The same card with groups in tabs, stacked on top of this one.</summary>
    [PageAction("Customer (tabs)", Icon = Icon.PanelsTopLeft, Area = ActionArea.Navigation)]
    public void OpenTabs(Customer customer, ActionContext<Customer> context) => context.Open<CustomerTabsCard>(customer);
}
