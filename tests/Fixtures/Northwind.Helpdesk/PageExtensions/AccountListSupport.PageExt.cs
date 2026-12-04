using Northwind.Crm;
using DotFoundry.Pages;

namespace Northwind.Helpdesk;

[ExtendsPage(typeof(AccountList))]
public class AccountListSupport : PageExtension<Account>
{
    protected override void Build(PageExtensionBuilder<Account> page)
    {
        page.AddColumn<AccountSupport>(s => s.SupportTier).After<Account>(a => a.Type).Control(FieldControl.Badge);
        page.AddColumn<AccountSupport>(s => s.OpenTickets).After<AccountSupport>(s => s.SupportTier);
        page.AddView("With open tickets", v => v.Where<AccountSupport>(s => s.OpenTickets, ">0"));
        page.AddFilterField<AccountSupport>(s => s.SupportUntil);
    }
}
