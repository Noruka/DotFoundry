using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// The companies of the session's environment: list, create and delete (deleting a company deletes its rows in every
/// per-company table of the environment). Works without a company filter.
/// </summary>
public sealed class CompanyService(IDbContextFactory<PlatformDbContext> factory, EnvironmentAccessor session, Extensibility.ExtensionLifecycleRunner lifecycles)
{
    public async Task<IReadOnlyList<Company>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        // Only usable ones: a copy in progress or failed is neither opened nor selected.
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
        session.Current.NotifyCompaniesChanged();
        // Per-company install steps of all extensions in the environment (initial data, setup).
        await lifecycles.CompanyCreatedAsync(session.Current, name, cancellationToken);
        return company;
    }

    /// <summary>Deletes the company and all its data; the environment's last active company cannot be deleted (a failed copy can).</summary>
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
        // Referencing tables before referenced ones: otherwise the foreign key between two company tables blocks it.
        foreach (var table in CompanyCopier.InDependencyOrder(context.Metadata, _ => true).Where(t => t.Extends is null).Reverse())
            deleted += await context.Query(table).Where(e => e.CompanyName == name).ExecuteDeleteAsync(cancellationToken);
        context.Remove(company);
        await scope.CompleteAsync(cancellationToken);
        session.Current.NotifyCompaniesChanged();
        return deleted;
    }

    /// <summary>Changes the display name (the key name cannot change: every per-company row carries it).</summary>
    public async Task<Company> RenameAsync(string name, string? displayName, CancellationToken cancellationToken = default)
    {
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        var company = await scope.Context.Set<Company>().FirstOrDefaultAsync(c => c.Name == name, cancellationToken)
            ?? throw new PlatformException(T("Company '{0}' does not exist.", name));
        company.DisplayName = string.IsNullOrWhiteSpace(displayName) ? company.Name : displayName.Trim();
        await scope.CompleteAsync(cancellationToken);
        session.Current.NotifyCompaniesChanged();
        return company;
    }

    /// <summary>The company a session enters with: the requested one if it exists; otherwise the environment's first; null if there is none.</summary>
    public async Task<string?> ResolveAsync(string? requested, CancellationToken cancellationToken = default)
    {
        var companies = await ListAsync(cancellationToken);
        if (requested is not null && companies.Any(c => string.Equals(c.Name, requested, StringComparison.Ordinal)))
            return requested;
        return companies.FirstOrDefault()?.Name;
    }

    /// <summary>Display name of the session's current company.</summary>
    public string? CurrentCompany => session.CompanyName;
}
