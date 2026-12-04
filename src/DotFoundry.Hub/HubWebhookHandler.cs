using Dynasoft.Hub.Sdk;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Hub;

/// <summary>
/// Hub webhooks: an accepted person joins the organization, a license or subscription change
/// rechecks the customer's environments (and a subscription to the base product creates the customer if it does not exist),
/// and a released seat is removed from the shadow user.
/// </summary>
internal sealed class HubWebhookHandler(IServiceProvider services, LicensingState state, LicensingOptions options, EnvironmentRegistry registry) : HubWebhookReceiver
{
    public override Task OnUserAcceptedAsync(HubUserAccepted acceptance, HubWebhookContext context, CancellationToken cancellationToken)
        => services.GetRequiredService<HubUsers>().JoinAsync(acceptance.UserId, acceptance.OrganizationId, acceptance.Role);

    public override Task OnSeatReleasedAsync(HubSeatReleased release, HubWebhookContext context, CancellationToken cancellationToken)
        => release.UserId is { } user ? services.GetRequiredService<HubUsers>().ReleaseSeatAsync(user, release.OrganizationId, release.ProductKey) : Task.CompletedTask;

    public override Task OnLicenseChangedAsync(HubLicenseChanged change, HubWebhookContext context, CancellationToken cancellationToken)
    {
        CheckCustomer(change.OrganizationId);
        return Task.CompletedTask;
    }

    public override async Task OnSubscriptionChangedAsync(HubSubscriptionChanged change, HubWebhookContext context, CancellationToken cancellationToken)
    {
        state.InvalidateCustomers();
        if (state.CustomerOf(change.OrganizationId) is null && change.InForce != false
            && string.Equals(change.ProductKey, options.BaseProduct, StringComparison.OrdinalIgnoreCase))
        {
            await using var scope = registry.ControlPlane.CreateScope(services.GetRequiredService<IServiceScopeFactory>());
            var code = change.OrganizationId.ToString("D");
            await scope.ServiceProvider.GetRequiredService<ControlPlaneService>().SaveCustomerAsync(code, code, null, cancellationToken, change.OrganizationId);
            return;
        }
        CheckCustomer(change.OrganizationId);
    }

    /// <summary>Enqueues the check of each environment of the organization's customer.</summary>
    private void CheckCustomer(Guid organization)
    {
        state.InvalidateCustomers();
        if (state.CustomerOf(organization) is not { } customer) return;
        foreach (var environment in registry.Environments.Where(e => string.Equals(e.CustomerCode, customer.Code, StringComparison.OrdinalIgnoreCase)))
            LicenseHeartbeat.Enqueue(services, environment.Name);
    }
}

/// <summary>
/// Extension usage events go to the Hub through the SDK's PostgreSQL queue, with the customer's organization
/// (<c>organizationId</c>, which matches the event with the subscription), the environment and the company. The type
/// must pass the <see cref="UsageEventTypes"/> rules (DF0337).
/// </summary>
internal sealed class HubUsageEvents(IHubEvents events, EnvironmentAccessor session, LicensingState state, LicensingOptions options) : DotFoundry.Licensing.IUsageEvents
{
    public Task SendAsync(string type, IReadOnlyDictionary<string, object?> properties, string? id = null, CancellationToken cancellationToken = default)
    {
        UsageEventTypes.Check(type, session, options);
        events.Enqueue(type, Properties(properties, session, state), id: id);
        return Task.CompletedTask;
    }

    /// <summary>What is sent: the event data plus the session's organization, environment and company.</summary>
    public static Dictionary<string, object?> Properties(IReadOnlyDictionary<string, object?> properties, EnvironmentAccessor session, LicensingState state)
        => new(properties)
        {
            ["organizationId"] = state.Customer(session.Current.CustomerCode)?.OrganizationId,
            ["environment"] = session.Current.Name,
            ["customer"] = session.Current.CustomerCode,
            ["sandbox"] = session.Current.Type == ControlPlane.EnvironmentType.Sandbox,
            ["company"] = session.CompanyName,
        };
}
