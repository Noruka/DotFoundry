using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>Account type; each value's style renders it as a badge in lists, cards and diagrams.</summary>
public enum AccountType
{
    [Caption("Prospect"), Style(FieldStyle.Ambiguous)] Prospect,
    [Caption("Customer"), Style(FieldStyle.Favorable)] Customer,
    [Caption("Partner"), Style(FieldStyle.StandardAccent)] Partner,
    [Caption("Former customer"), Style(FieldStyle.Subordinate)] Former,
}
