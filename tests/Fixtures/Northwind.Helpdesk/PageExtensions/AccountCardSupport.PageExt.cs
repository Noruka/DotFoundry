using Northwind.Crm;
using DotFoundry.Pages;

namespace Northwind.Helpdesk;

[ExtendsPage(typeof(AccountCard))]
public class AccountCardSupport : PageExtension<Account>
{
    protected override void Build(PageExtensionBuilder<Account> page)
    {
        // Anchors: the Support group right after General, and tickets before contacts.
        page.AddAfter("General", c => c.Group("Support", g =>
        {
            g.Field<AccountSupport>(s => s.SupportTier).Control(FieldControl.ToggleGroup);
            g.Field<AccountSupport>(s => s.SupportEmail).Control(FieldControl.Email);
            g.Field<AccountSupport>(s => s.SupportUntil);
            g.Field<AccountSupport>(s => s.SupportAgent);
            g.Field<AccountSupport>(s => s.SupportAgentEmail);
            g.Field<AccountSupport>(s => s.OpenTickets);
        }));
        page.AddBefore("AccountContactsPart", c => c.Part<AccountTicketsPart>().Caption("Tickets").Link<Ticket>(t => t.AccountNo, a => a.No));
    }

    [PageAction("New ticket", Icon = Icon.LifeBuoy, Area = ActionArea.Process, Permission = "northwind_helpdesk.ticket:Insert")]
    public void NewTicket(Account account, ActionContext<Account> context) => context.Open<TicketCard>();
}
