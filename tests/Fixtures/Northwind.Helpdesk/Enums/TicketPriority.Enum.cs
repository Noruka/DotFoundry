using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

public enum TicketPriority
{
    [Style(FieldStyle.Subordinate)] Low,
    [Style(FieldStyle.Standard)] Normal,
    [Style(FieldStyle.Attention)] High,
    [Style(FieldStyle.Unfavorable)] Urgent,
}
