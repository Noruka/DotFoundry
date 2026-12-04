using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

public enum TicketStatus
{
    [Style(FieldStyle.Ambiguous)] New,
    [Style(FieldStyle.StandardAccent)] Open,
    [Caption("Waiting on customer"), Style(FieldStyle.Attention)] Pending,
    [Style(FieldStyle.Favorable)] Resolved,
    [Style(FieldStyle.Subordinate)] Closed,
}
