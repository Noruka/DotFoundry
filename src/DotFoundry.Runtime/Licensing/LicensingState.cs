using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Licensing;

/// <summary>A customer's external organization and whether it is blocked.</summary>
public sealed record CustomerOrganization(string Code, Guid? OrganizationId, bool Blocked);

/// <summary>
/// What the platform caches about licensing, read from the control plane and kept in memory: each environment's last
/// check and each customer's external organization. Permissions query it on every operation, so it only hits the
/// database the first time and after a change. Singleton.
/// </summary>
public sealed class LicensingState(EnvironmentRegistry registry, IServiceScopeFactory scopes, IEnumerable<ILicenseChecker> checkers)
{
    private readonly ConcurrentDictionary<string, EnvironmentLicenseSnapshot> _licenses = new(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyDictionary<string, CustomerOrganization>? _customers;

    /// <summary>Whether a license checker is registered: without one, no extension needs a license.</summary>
    public bool Enabled { get; } = checkers.Any();

    /// <summary>An environment's last check (empty if it was never checked).</summary>
    public EnvironmentLicenseSnapshot License(string environment)
        => _licenses.GetOrAdd(environment, name =>
        {
            using var scope = registry.ControlPlane.CreateScope(scopes);
            using var context = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext();
            var row = context.Set<EnvironmentLicense>().AsNoTracking().FirstOrDefault(l => l.EnvironmentName == name);
            var grace = context.Set<TenantEnvironment>().AsNoTracking().Where(e => e.Name == name).Select(e => e.LicenseGraceUntil).FirstOrDefault();
            return (row is null ? EnvironmentLicenseSnapshot.Empty(name) : Snapshot(row)) with { GraceUntil = grace };
        });

    /// <summary>The external organization of an environment's customer, or null if the customer does not exist.</summary>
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

    /// <summary>Drops an environment's cached data (after its check is saved).</summary>
    public void InvalidateLicense(string environment) => _licenses.TryRemove(environment, out _);

    /// <summary>Drops the cached customers (after one is created, changed or blocked).</summary>
    public void InvalidateCustomers() => _customers = null;

    public static EnvironmentLicenseSnapshot Snapshot(EnvironmentLicense row)
        => new(row.EnvironmentName, row.CheckedAt, row.OrganizationId, LicensedProducts.Deserialize(row.Products), row.LastError);
}
