using DotFoundry.Jobs;

namespace Northwind.Helpdesk;

[Job("sla-monitor", Caption = "Flag tickets past their SLA", Cron = "*/15 * * * *")]
public sealed class SlaMonitorJob(TimeProvider clock) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var now = clock.GetUtcNow();
        foreach (var ticket in context.Data.Query<Ticket>().Where(t => !Ticket.Done.Contains(t.Status) && !t.Breached && t.DueAt < now))
        {
            ticket.Breached = true;
            if (ticket.Priority < TicketPriority.Urgent) ticket.Priority++;   // escalate on breach
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
