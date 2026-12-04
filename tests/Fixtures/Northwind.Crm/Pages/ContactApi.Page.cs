using DotFoundry.Pages;

namespace Northwind.Crm;

[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "contact", EntitySetName = "contacts")]
public class ContactApi : ApiPage<Contact>
{
    protected override void Build(ApiBuilder<Contact> api)
    {
        api.Field(c => c.No).Name("number");
        api.Field(c => c.Name).Name("displayName");
        api.Field(c => c.AccountNo).Name("accountNumber");
        api.Field(c => c.JobTitle);
        api.Field(c => c.Email);
        api.Field(c => c.Phone);
        api.Field(c => c.DecisionMaker);
        api.Field(c => c.OptedOut);
    }
}
