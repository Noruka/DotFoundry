using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

public enum SupportTier
{
    [Style(FieldStyle.Subordinate)] Basic,
    [Style(FieldStyle.StandardAccent)] Business,
    [Style(FieldStyle.Strong)] Premium,
}
