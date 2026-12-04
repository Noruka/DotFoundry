using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

// ---- API OData (punto 4 del plan SaaS): /{tenant}/{entorno}/api/northwind/crm/v1.0/companies({id})/accounts ----

/// <summary>Cuentas por la API, con sus contactos y oportunidades como navegaciones (<c>$expand=contacts</c>).</summary>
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
    /// Página incrustada (13/11/2026): <c>POST …/accounts({id})/DotFoundry.embedLink</c> devuelve <c>{"value": "https://…"}</c>,
    /// la dirección de la ficha de la cuenta para un iframe, de solo lectura y válida 10 minutos.
    /// </summary>
    [PageAction("Embed link", Permission = "Read"), ServiceEnabled]
    public void EmbedLink(Account account, ActionContext<Account> context, IEmbedLinks links) => context.Hyperlink(links.Create<AccountCard>(account));

    /// <summary>La jerarquía del grupo de la cuenta incrustada: <c>POST …/accounts({id})/DotFoundry.hierarchyLink</c>.</summary>
    [PageAction("Hierarchy link", Permission = "Read"), ServiceEnabled]
    public void HierarchyLink(Account account, ActionContext<Account> context, IEmbedLinks links)
        => context.Hyperlink(links.Create<AccountHierarchy>(new Dictionary<string, string> { [nameof(Account.No)] = $"{account.No}|{account.ParentNo ?? account.No}" }));
}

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

/// <summary>Oportunidades; <c>POST …/opportunities({id})/DotFoundry.markWon</c> la cierra como ganada, igual que la ficha, y <c>markLost</c> como perdida.</summary>
[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "opportunity", EntitySetName = "opportunities", DeleteAllowed = false)]
public class OpportunityApi : ApiPage<Opportunity>
{
    protected override void Build(ApiBuilder<Opportunity> api)
    {
        api.Field(o => o.No).Name("number");
        api.Field(o => o.Title);
        api.Field(o => o.AccountNo).Name("accountNumber");
        api.Field(o => o.Stage);
        api.Field(o => o.Amount);
        api.Field(o => o.Probability);
        api.Field(o => o.WeightedAmount);
        api.Field(o => o.ExpectedClose);
        api.Field(o => o.Closed);
    }

    [PageAction("Mark as won", Permission = "Modify"), ServiceEnabled]
    public async Task MarkWon(Opportunity opportunity, ActionContext<Opportunity> context, IEventPublisher events)
        => await OpportunityClosing.WinAsync([opportunity], context, events);

    /// <summary>Con parámetros: <c>POST …/DotFoundry.markLost</c> con <c>{"closedOn": "2026-10-01"}</c> (sin cuerpo, hoy).</summary>
    [PageAction("Mark as lost", Permission = "Modify"), ServiceEnabled]
    public void MarkLost(Opportunity opportunity, LoseOptions options) => OpportunityClosing.Lose([opportunity], options);
}
