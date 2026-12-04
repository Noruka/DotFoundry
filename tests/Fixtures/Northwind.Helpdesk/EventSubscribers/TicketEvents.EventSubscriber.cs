using Northwind.Crm;
using DotFoundry.Events;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

/// <summary>
/// The subscribers read accounts and SLA policies and write tickets and CRM activities even when the user opening the
/// ticket cannot do so directly (a visitor of the public form): they declare indirect permissions, and the permission sets
/// that grant them say <c>Indirect</c>.
/// </summary>
[IndirectPermission(typeof(Account), TablePermission.Read)]
[IndirectPermission(typeof(SlaPolicy), TablePermission.Read)]
[IndirectPermission(typeof(Ticket), TablePermission.Read | TablePermission.Modify)]
[IndirectPermission(typeof(Activity), TablePermission.Insert)]
public class TicketEvents
{
    /// <summary>On ticket creation: opening date and due dates from the account's support tier and the priority.</summary>
    [EventSubscriber(typeof(Ticket), TableEvent.OnBeforeInsert)]
    public async Task ApplySla(Ticket ticket, IDataContext data, TimeProvider clock)
    {
        if (ticket.OpenedAt == default) ticket.OpenedAt = clock.GetUtcNow();
        await SlaCalculator.ApplyAsync(ticket, data);
    }

    /// <summary>Changing the priority on the card recalculates the due dates (a per-field <c>OnAfterValidate</c>).</summary>
    [EventSubscriber(typeof(Ticket), TableEvent.OnAfterValidate, Field = nameof(Ticket.Priority))]
    public Task PriorityChanged(Ticket ticket, IDataContext data) => SlaCalculator.ApplyAsync(ticket, data);

    /// <summary>An agent's first reply to the customer counts for the SLA and moves the ticket from "New" to "Open".</summary>
    [EventSubscriber(typeof(TicketMessage), TableEvent.OnAfterInsert)]
    public void FirstResponse(TicketMessage message, IDataContext data, TimeProvider clock)
    {
        if (!message.FromAgent || message.Internal) return;
        var ticket = data.Query<Ticket>().FirstOrDefault(t => t.No == message.TicketNo);
        if (ticket is null || ticket.FirstResponseAt is not null) return;
        ticket.FirstResponseAt = clock.GetUtcNow();
        if (ticket.Status == TicketStatus.New) ticket.SetStatus(TicketStatus.Open, clock.GetUtcNow());
    }

    /// <summary>A CRM account with open tickets cannot be deleted (a table event from another extension).</summary>
    [EventSubscriber(typeof(Account), TableEvent.OnBeforeDelete)]
    public void KeepAccountsWithOpenTickets(Account account, IDataContext data)
    {
        var open = data.Query<Ticket>().Count(t => t.AccountNo == account.No && !Ticket.Done.Contains(t.Status));
        if (open > 0)
            throw new PlatformException(T("{0} has {1} open ticket(s); resolve them before deleting the account.", account.Name, open));
    }

    /// <summary>On resolve, adds a CRM activity (a write to another extension's table, in the same transaction).</summary>
    [EventSubscriber]
    public void LogResolution(TicketResolved resolved, IDataContext data)
        => data.Add(new Activity
        {
            AccountNo = resolved.AccountNo,
            Type = ActivityType.Note,
            Subject = $"Ticket #{resolved.TicketNo} resolved: {resolved.Subject}",
            Done = true,
            Owner = resolved.ResolvedBy,
        });
}
