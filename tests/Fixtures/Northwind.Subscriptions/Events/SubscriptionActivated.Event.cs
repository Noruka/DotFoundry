using DotFoundry.Events;

namespace Northwind.Subscriptions;

/// <summary>A subscription became active (trial ended or direct sign-up); any subscriber may listen.</summary>
public sealed record SubscriptionActivated(int SubscriptionNo, string AccountNo, decimal Mrr) : IIntegrationEvent;
