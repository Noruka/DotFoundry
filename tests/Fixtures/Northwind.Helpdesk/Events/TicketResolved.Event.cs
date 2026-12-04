using DotFoundry.Events;

namespace Northwind.Helpdesk;

/// <summary>Published when a ticket is resolved; the helpdesk itself subscribes to it to log the resolution in the CRM.</summary>
public sealed record TicketResolved(int TicketNo, string AccountNo, string Subject, string ResolvedBy) : IIntegrationEvent;
