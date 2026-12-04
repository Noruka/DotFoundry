using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

/// <summary>Logic shared by the list and card actions.</summary>
internal static class TicketWork
{
    /// <summary>Assigns the acting user's agent (by user code; if no agent has it, by email or name).</summary>
    public static void Assign(IQueryable<Ticket> tickets, ActionContext<Ticket> context)
    {
        var code = context.User.UserCode;
        var me = context.User.DisplayName;
        var agent = (code is null ? null : context.Data.Query<Agent>().FirstOrDefault(a => a.Active && a.UserCode == code))
            ?? context.Data.Query<Agent>().FirstOrDefault(a => a.Active && a.UserCode == null && (a.Email == me || a.Name == me))
            ?? throw new PlatformException(T("There is no active agent for your user. Set your user code on an agent."));
        foreach (var ticket in tickets.ToList())
        {
            ticket.AgentCode = agent.Code;
            if (ticket.Status == TicketStatus.New) ticket.SetStatus(TicketStatus.Open, DateTimeOffset.UtcNow);
        }
        context.Message(T("Assigned to {0}.", agent.Name));
    }

    public static async Task ResolveAsync(IReadOnlyList<Ticket> tickets, ActionContext<Ticket> context, IEventPublisher events, TimeProvider clock)
    {
        foreach (var ticket in tickets.Where(t => t.IsOpen))
        {
            ticket.SetStatus(TicketStatus.Resolved, clock.GetUtcNow());
            await events.PublishAsync(new TicketResolved(ticket.No, ticket.AccountNo, ticket.Subject, context.User.DisplayName), context.CancellationToken);
        }
    }
}
