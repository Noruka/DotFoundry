namespace Northwind.Crm;

/// <summary>What an activity relates to besides its account: selects the table for <see cref="Activity.RelatedNo"/>.</summary>
public enum ActivityRelatedType
{
    None,
    Account,
    Opportunity,
}
