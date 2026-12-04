using DotFoundry.Tables;

namespace Northwind.Helpdesk;

public enum TicketChannel
{
    [Caption("E-mail")] Email,
    Phone,
    Portal,
    Chat,
}
