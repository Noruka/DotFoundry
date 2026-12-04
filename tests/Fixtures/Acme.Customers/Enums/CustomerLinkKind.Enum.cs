using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// Type of relationship between two customers; each value carries the style used to render it as a badge.
/// </summary>
public enum CustomerLinkKind
{
    [Caption("Partner"), Style(FieldStyle.StandardAccent)] Partner,
    [Caption("Supplier"), Style(FieldStyle.Ambiguous)] Supplier,
    [Caption("Subsidiary"), Style(FieldStyle.Favorable)] Subsidiary,
    [Caption("Competitor"), Style(FieldStyle.Unfavorable)] Competitor,
}
