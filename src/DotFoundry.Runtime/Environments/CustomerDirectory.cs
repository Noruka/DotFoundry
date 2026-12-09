using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.ControlPlane;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>A customer's external organization and whether it is blocked.</summary>
public sealed record CustomerOrganization(string Code, Guid? OrganizationId, bool Blocked);

/// <summary>
/// The control plane's customers kept in memory: permissions and membership ask on every operation, so it only hits the
/// database the first time and after a change. Singleton.
/// </summary>
public sealed class CustomerDirectory(EnvironmentRegistry registry, IServiceScopeFactory scopes)
{
    private volatile IReadOnlyDictionary<string, CustomerOrganization>? _customers;

    /// <summary>A customer by code, or null if it does not exist.</summary>
    public CustomerOrganization? Customer(string customerCode)
    {
        var customers = _customers;
        if (customers is null)
        {
            using var scope = registry.ControlPlane.CreateScope(scopes);
            using var context = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext();
            customers = _customers = context.Set<Customer>().AsNoTracking()
                .Select(c => new CustomerOrganization(c.Code, c.ExternalOrganizationId, c.Blocked))
                .ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);
        }
        return customers.GetValueOrDefault(customerCode);
    }

    /// <summary>The customer of an external organization, or null.</summary>
    public CustomerOrganization? CustomerOf(Guid organizationId)
    {
        Customer(string.Empty);
        return _customers?.Values.FirstOrDefault(c => c.OrganizationId == organizationId);
    }

    /// <summary>Drops the cached customers (after one is created, changed or blocked).</summary>
    public void Invalidate() => _customers = null;
}
