using DotFoundry.Events;
using DotFoundry.Pages;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>Opportunity closing shared by the list and the card: closes, reports and publishes <see cref="OpportunityWon"/>.</summary>
internal static class OpportunityClosing
{
    /// <summary>Closes the still-open ones as lost, with the closing date from the options.</summary>
    public static void Lose(IReadOnlyList<Opportunity> opportunities, LoseOptions options)
    {
        foreach (var opportunity in opportunities.Where(o => !o.Closed))
            opportunity.MoveTo(OpportunityStage.Lost, options.ClosedOn);
    }

    public static async Task WinAsync(IReadOnlyList<Opportunity> opportunities, ActionContext<Opportunity> context, IEventPublisher events)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var won = 0;
        foreach (var opportunity in opportunities.Where(o => !o.Closed))
        {
            opportunity.MoveTo(OpportunityStage.Won, today);
            var account = context.Data.Query<Account>().First(a => a.No == opportunity.AccountNo);
            if (account.Type == AccountType.Prospect) account.Type = AccountType.Customer;
            await events.PublishAsync(new OpportunityWon(opportunity.No, opportunity.AccountNo, opportunity.Amount), context.CancellationToken);
            won++;
        }
        context.Message(won == 0 ? T("Nothing to close: the opportunities were already closed.") : T("{0} opportunity(ies) won. Congratulations!", won));
    }
}
