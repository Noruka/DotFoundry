using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("CRM")]
public class CrmLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Page<AccountList>("Accounts", Icon.Building2)
        .Page<ContactList>("Contacts", Icon.Contact)
        .Page<OpportunityList>("Opportunities", Icon.Funnel)
        .Page<ActivityList>("Activities", Icon.ListChecks)
        .Page<AccountHierarchy>("Account hierarchy", Icon.Network);
}
