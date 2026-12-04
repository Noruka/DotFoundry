using Northwind.Crm;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

internal static class SlaCalculator
{
    public static async Task ApplyAsync(Ticket ticket, IDataContext data)
    {
        var account = data.Query<Account>().FirstOrDefault(a => a.No == ticket.AccountNo);
        var tier = SupportTier.Basic;
        if (account is not null)
        {
            await data.LoadExtensionsAsync(account);
            var support = account.Extension<AccountSupport>();
            if (support.SupportUntil is null || support.SupportUntil >= DateOnly.FromDateTime(ticket.OpenedAt.UtcDateTime))
                tier = support.SupportTier;
        }
        var policy = data.Query<SlaPolicy>().FirstOrDefault(p => p.Tier == tier && p.Priority == ticket.Priority);
        if (policy is null) return;
        var opened = ticket.OpenedAt == default ? DateTimeOffset.UtcNow : ticket.OpenedAt;
        ticket.FirstResponseDue = opened.AddHours(policy.FirstResponseHours);
        ticket.DueAt = opened.AddHours(policy.ResolutionHours);
    }
}
