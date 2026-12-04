using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>Sales pipeline stages. <see cref="Won"/> and <see cref="Lost"/> close the opportunity.</summary>
public enum OpportunityStage
{
    [Style(FieldStyle.Subordinate)] Lead,
    [Style(FieldStyle.Ambiguous)] Qualified,
    [Style(FieldStyle.StandardAccent)] Proposal,
    [Style(FieldStyle.Attention)] Negotiation,
    [Style(FieldStyle.Favorable)] Won,
    [Style(FieldStyle.Unfavorable)] Lost,
}
