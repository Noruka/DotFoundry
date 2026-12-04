using DotFoundry.Events;
using DotFoundry.Pages;

namespace Northwind.Crm;

/// <summary>Opportunities; <c>POST …/opportunities({id})/DotFoundry.markWon</c> closes one as won, like the card, and <c>markLost</c> as lost.</summary>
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

    /// <summary>With parameters: <c>POST …/DotFoundry.markLost</c> with <c>{"closedOn": "2026-10-01"}</c> (no body: today).</summary>
    [PageAction("Mark as lost", Permission = "Modify"), ServiceEnabled]
    public void MarkLost(Opportunity opportunity, LoseOptions options) => OpportunityClosing.Lose([opportunity], options);
}
