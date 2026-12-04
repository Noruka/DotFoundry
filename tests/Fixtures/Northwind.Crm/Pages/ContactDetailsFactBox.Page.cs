using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>A person's contact details for the account card's FactBox pane (follows the selected contact).</summary>
[Page, Caption("Contact Details")]
public class ContactDetailsFactBox : FactBoxPage<Contact>
{
    protected override void Build(FactBoxBuilder<Contact> factBox)
    {
        factBox.Field(c => c.Name);
        factBox.Field(c => c.JobTitle);
        factBox.Field(c => c.Email);
        factBox.Field(c => c.Phone);
        factBox.Field(c => c.DecisionMaker);
    }
}
