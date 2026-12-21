using DotFoundry.Jobs;
using DotFoundry.Notifications;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

[Job("sla-monitor", Caption = "Flag tickets past their SLA", Cron = "*/15 * * * *")]
public sealed class SlaMonitorJob(TimeProvider clock, INotifications notifications) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var now = clock.GetUtcNow();
        var breached = context.Data.Query<Ticket>().Where(t => !Ticket.Done.Contains(t.Status) && !t.Breached && t.DueAt < now).ToList();
        foreach (var ticket in breached)
        {
            ticket.Breached = true;
            if (ticket.Priority < TicketPriority.Urgent) ticket.Priority++;   // escalate on breach
        }
        // Each agent hears about their tickets in their inbox, once the flags are committed with the messages.
        var agents = breached.Select(t => t.AgentCode).Where(a => a != null).Distinct().ToList();
        var users = context.Data.Query<Agent>().Where(a => agents.Contains(a.Code) && a.UserCode != null).ToDictionary(a => a.Code, a => a.UserCode!);
        foreach (var ticket in breached)
        {
            if (ticket.AgentCode is not { } agent || !users.TryGetValue(agent, out var user)) continue;
            try
            {
                await notifications.SendAsync(user, T("Ticket #{0} is past its SLA: {1}", ticket.No, ticket.Subject), ticket, context.CancellationToken);
            }
            catch (PlatformException)
            {
                // An agent whose user no longer exists: the ticket is flagged all the same.
            }
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
