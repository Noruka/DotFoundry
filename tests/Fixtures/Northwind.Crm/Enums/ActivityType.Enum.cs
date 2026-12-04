using DotFoundry.Tables;

namespace Northwind.Crm;

public enum ActivityType
{
    Call,
    [Caption("E-mail")] Email,
    Meeting,
    Task,
    Note,
}
