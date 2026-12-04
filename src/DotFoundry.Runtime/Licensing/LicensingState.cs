using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Licensing;

/// <summary>La organización externa de un cliente y si está bloqueado.</summary>
public sealed record CustomerOrganization(string Code, Guid? OrganizationId, bool Blocked);

/// <summary>
/// Lo que la plataforma recuerda del licenciamiento, leído del plano de control y guardado en memoria (24/11/2026): la
/// última comprobación de cada entorno y la organización externa de cada cliente. Los permisos lo consultan en cada
/// operación, así que no va a la base de datos más que la primera vez y después de un cambio. Singleton.
/// </summary>
public sealed class LicensingState(EnvironmentRegistry registry, IServiceScopeFactory scopes, IEnumerable<ILicenseChecker> checkers)
{
    private readonly ConcurrentDictionary<string, EnvironmentLicenseSnapshot> _licenses = new(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyDictionary<string, CustomerOrganization>? _customers;

    /// <summary>Si hay un licenciador registrado: sin él, ninguna extensión necesita licencia.</summary>
    public bool Enabled { get; } = checkers.Any();

    /// <summary>La última comprobación de un entorno (vacía si nunca se comprobó).</summary>
    public EnvironmentLicenseSnapshot License(string environment)
        => _licenses.GetOrAdd(environment, name =>
        {
            using var scope = registry.ControlPlane.CreateScope(scopes);
            using var context = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext();
            var row = context.Set<EnvironmentLicense>().AsNoTracking().FirstOrDefault(l => l.EnvironmentName == name);
            var grace = context.Set<TenantEnvironment>().AsNoTracking().Where(e => e.Name == name).Select(e => e.LicenseGraceUntil).FirstOrDefault();
            return (row is null ? EnvironmentLicenseSnapshot.Empty(name) : Snapshot(row)) with { GraceUntil = grace };
        });

    /// <summary>La organización externa del cliente de un entorno, o null si el cliente no existe.</summary>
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

    /// <summary>El cliente de una organización externa, o null.</summary>
    public CustomerOrganization? CustomerOf(Guid organizationId)
    {
        Customer(string.Empty);
        return _customers?.Values.FirstOrDefault(c => c.OrganizationId == organizationId);
    }

    /// <summary>Olvida lo leído de un entorno (tras guardar su comprobación).</summary>
    public void InvalidateLicense(string environment) => _licenses.TryRemove(environment, out _);

    /// <summary>Olvida los clientes (tras crear, cambiar o bloquear uno).</summary>
    public void InvalidateCustomers() => _customers = null;

    public static EnvironmentLicenseSnapshot Snapshot(EnvironmentLicense row)
        => new(row.EnvironmentName, row.CheckedAt, row.OrganizationId, LicensedProducts.Deserialize(row.Products), row.LastError);
}
