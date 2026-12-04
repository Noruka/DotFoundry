using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

public enum SubscriptionStatus
{
    [Style(FieldStyle.Ambiguous)] Trial,
    [Style(FieldStyle.Favorable)] Active,
    [Caption("Past due"), Style(FieldStyle.Unfavorable)] PastDue,
    [Style(FieldStyle.Subordinate)] Cancelled,
}
