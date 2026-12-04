using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>
/// The sales pipeline as a board: one column per stage; dropping a card on another stage validates it as the card page
/// does (probability and weighted amount follow). Negotiation holds at most 8 opportunities at a time.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Sales Pipeline")]
public class OpportunityPipeline : KanbanPage<Opportunity>
{
    protected override void Build(KanbanBuilder<Opportunity> board)
    {
        board.Column(o => o.Stage).Limit(OpportunityStage.Negotiation, 8);
        board.Title(o => o.Title).Subtitle(o => o.AccountName);
        board.Field(o => o.ExpectedClose);
        board.Badge(o => o.Amount).Format("N0");
        board.OrderBy(o => o.ExpectedClose);
        board.CardPage<OpportunityCard>();
        board.FactBox<AccountStatisticsFactBox>().Link<Account>(a => a.No, o => o.AccountNo);
    }
}
