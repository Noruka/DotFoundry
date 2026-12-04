using DotFoundry.Events;

namespace Northwind.Crm;

/// <summary>Integration event the CRM publishes when an opportunity is won; Subscriptions subscribes to it to start a trial.</summary>
public sealed record OpportunityWon(string OpportunityNo, string AccountNo, decimal Amount) : IIntegrationEvent;
