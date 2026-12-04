using Northwind.Crm;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

/// <summary>A FactBox on another table (the CRM account with its support fields), linked by account number.</summary>
[Page, Caption("Customer")]
public class TicketAccountFactBox : FactBoxPage<Account>
{
    protected override void Build(FactBoxBuilder<Account> factBox)
    {
        factBox.Field(a => a.Name);
        factBox.Field(a => a.Type);
        factBox.Field(a => a.Phone).Control(FieldControl.Phone);
        factBox.Field(a => a.OpenPipeline).Format("N0");
    }
}
