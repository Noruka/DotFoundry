using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page, Caption("Account Statistics")]
public class AccountStatisticsFactBox : FactBoxPage<Account>
{
    protected override void Build(FactBoxBuilder<Account> factBox)
    {
        factBox.Field(a => a.Type);
        factBox.Field(a => a.OpenPipeline).Format("N2");
        factBox.Field(a => a.WonAmount).Format("N2");
        factBox.Field(a => a.OpportunityCount);
        factBox.Field(a => a.HasOpenOpportunities);
        factBox.Field(a => a.AverageDeal).Format("N2");
        factBox.Field(a => a.LastActivity);
        factBox.Field(a => a.ParentName);
        factBox.Field(a => a.Rating).Control(FieldControl.Rating);
    }
}
