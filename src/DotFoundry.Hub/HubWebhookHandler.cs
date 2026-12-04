using Dynasoft.Hub.Sdk;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Hub;

/// <summary>
/// Los avisos del Hub (24/11/2026): una persona aceptada se une a la organización, un cambio de licencia o de suscripción
/// vuelve a comprobar los entornos del cliente (y una suscripción al producto base crea el cliente si no existe), y un
/// asiento liberado se quita del usuario sombra.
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

    /// <summary>Encola la comprobación de cada entorno del cliente de la organización.</summary>
    private void CheckCustomer(Guid organization)
    {
        state.InvalidateCustomers();
        if (state.CustomerOf(organization) is not { } customer) return;
        foreach (var environment in registry.Environments.Where(e => string.Equals(e.CustomerCode, customer.Code, StringComparison.OrdinalIgnoreCase)))
            LicenseHeartbeat.Enqueue(services, environment.Name);
    }
}

/// <summary>
/// Los eventos de uso de las extensiones van al Hub por la cola en PostgreSQL del SDK, con la organización del cliente
/// (<c>organizationId</c>, la que empareja el evento con la suscripción), el entorno y la empresa. El tipo pasa las reglas
/// de <see cref="UsageEventTypes"/> (DF0337).
/// </summary>
internal sealed class HubUsageEvents(IHubEvents events, EnvironmentAccessor session, LicensingState state, LicensingOptions options) : DotFoundry.Licensing.IUsageEvents
{
    public Task SendAsync(string type, IReadOnlyDictionary<string, object?> properties, string? id = null, CancellationToken cancellationToken = default)
    {
        UsageEventTypes.Check(type, session, options);
        events.Enqueue(type, Properties(properties, session, state), id: id);
        return Task.CompletedTask;
    }

    /// <summary>Lo que se envía: los datos del evento más la organización, el entorno y la empresa de la sesión.</summary>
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
