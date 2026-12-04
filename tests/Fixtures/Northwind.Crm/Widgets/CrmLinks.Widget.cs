using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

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
