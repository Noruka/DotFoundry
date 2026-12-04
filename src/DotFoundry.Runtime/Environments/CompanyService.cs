using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Las empresas del entorno de la sesión: listar, crear y borrar (borrar una
/// empresa borra sus filas en todas las tablas por empresa del entorno). Trabaja sin filtro de empresa.
/// </summary>
public sealed class CompanyService(IDbContextFactory<PlatformDbContext> factory, EnvironmentAccessor session, Extensibility.ExtensionLifecycleRunner lifecycles)
{
    public async Task<IReadOnlyList<Company>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        // Solo las que se pueden usar: una copia en curso o fallida no se abre ni se elige (20/11/2026).
        return await context.Set<Company>().AsNoTracking().Where(c => c.Status == CompanyStatus.Active).OrderBy(c => c.Name).ToListAsync(cancellationToken);
    }

    public async Task<Company> CreateAsync(string name, string? displayName, CancellationToken cancellationToken = default)
    {
        name = name.Trim();
        if (name.Length is 0 or > MetadataCompiler.CompanyNameMaxLength)
            throw new PlatformException(T("The company name must have 1 to {0} characters.", MetadataCompiler.CompanyNameMaxLength));
        var company = new Company { Name = name, DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim() };
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        if (await scope.Context.Set<Company>().AnyAsync(c => c.Name == name, cancellationToken))
            throw new PlatformException(T("A company named '{0}' already exists in this environment.", name));
        scope.Context.Add(company);
        await scope.CompleteAsync(cancellationToken);
        // Los pasos de instalación por empresa de todas las extensiones del entorno (datos iniciales, configuración).
        await lifecycles.CompanyCreatedAsync(session.Current, name, cancellationToken);
        return company;
    }

    /// <summary>Borra la empresa y todos sus datos; la última empresa activa del entorno no se puede borrar (una copia fallida, sí).</summary>
    public async Task<int> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        var context = scope.Context;
        context.CurrentCompany = null;
        var company = await context.Set<Company>().FirstOrDefaultAsync(c => c.Name == name, cancellationToken)
            ?? throw new PlatformException(T("Company '{0}' does not exist.", name));
        if (company.Status == CompanyStatus.Active && await context.Set<Company>().CountAsync(c => c.Status == CompanyStatus.Active, cancellationToken) == 1)
            throw new PlatformException(T("The last company of an environment cannot be deleted."));
        var deleted = 0;
        // Las que referencian, antes que las referenciadas: si no, la clave foránea entre dos tablas de la empresa lo impide.
        foreach (var table in CompanyCopier.InDependencyOrder(context.Metadata, _ => true).Where(t => t.Extends is null).Reverse())
            deleted += await context.Query(table).Where(e => e.CompanyName == name).ExecuteDeleteAsync(cancellationToken);
        context.Remove(company);
        await scope.CompleteAsync(cancellationToken);
        return deleted;
    }

    /// <summary>La empresa con la que entra una sesión: la pedida si existe; si no, la primera del entorno; null si no hay ninguna.</summary>
    public async Task<string?> ResolveAsync(string? requested, CancellationToken cancellationToken = default)
    {
        var companies = await ListAsync(cancellationToken);
        if (requested is not null && companies.Any(c => string.Equals(c.Name, requested, StringComparison.Ordinal)))
            return requested;
        return companies.FirstOrDefault()?.Name;
    }

    /// <summary>Nombre visible de la empresa actual de la sesión.</summary>
    public string? CurrentCompany => session.CompanyName;
}
