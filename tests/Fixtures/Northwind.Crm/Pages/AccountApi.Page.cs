using DotFoundry.Pages;

namespace Northwind.Crm;

/// <summary>
/// Accounts over the OData API (<c>/{tenant}/{environment}/api/northwind/crm/v1.0/companies({id})/accounts</c>), with
/// contacts and opportunities as navigation properties (<c>$expand=contacts</c>).
/// </summary>
[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "account", EntitySetName = "accounts")]
public class AccountApi : ApiPage<Account>
{
    protected override void Build(ApiBuilder<Account> api)
    {
        api.Field(a => a.No).Name("number");
        api.Field(a => a.Name).Name("displayName");
        api.Field(a => a.Type);
        api.Field(a => a.Industry);
        api.Field(a => a.Email);
        api.Field(a => a.Phone);
        api.Field(a => a.City);
        api.Field(a => a.Country);
        api.Field(a => a.Employees);
        api.Field(a => a.Attributes);
        api.Field(a => a.AnnualRevenue);
        api.Field(a => a.OpenPipeline);
        api.Field(a => a.WonAmount);
        api.Field(a => a.SystemModifiedAt).Name("lastModifiedDateTime");
        api.Part<ContactApi>("contacts").Link<Contact>(c => c.AccountNo, a => a.No);
        api.Part<OpportunityApi>("opportunities").Link<Opportunity>(o => o.AccountNo, a => a.No);
    }

    /// <summary>
    /// Embedded page: <c>POST …/accounts({id})/DotFoundry.embedLink</c> returns <c>{"value": "https://…"}</c>,
    /// the URL of the account card for an iframe, read-only and valid for 10 minutes.
    /// </summary>
    [PageAction("Embed link", Permission = "Read"), ServiceEnabled]
    public void EmbedLink(Account account, ActionContext<Account> context, IEmbedLinks links) => context.Hyperlink(links.Create<AccountCard>(account));

    /// <summary>Embedded hierarchy of the account's group: <c>POST …/accounts({id})/DotFoundry.hierarchyLink</c>.</summary>
    [PageAction("Hierarchy link", Permission = "Read"), ServiceEnabled]
    public void HierarchyLink(Account account, ActionContext<Account> context, IEmbedLinks links)
        => context.Hyperlink(links.Create<AccountHierarchy>(new Dictionary<string, string> { [nameof(Account.No)] = $"{account.No}|{account.ParentNo ?? account.No}" }));
}
