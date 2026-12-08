using Hangfire;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>An environment with its customer's name, as the admin center lists it.</summary>
public sealed record EnvironmentInfo(TenantEnvironment Environment, string CustomerName, int Companies);

/// <summary>
/// What the admin center (<c>/admin</c>) does: control plane customers and environments. Creating, copying and deleting an
/// environment leave the row in the requested state and queue the <see cref="EnvironmentJobs"/> job; the screen polls the
/// state until it is Active or Failed. Always works on the control database, whatever the session's environment.
/// </summary>
public sealed class ControlPlaneService(EnvironmentRegistry registry, EnvironmentProvisioner provisioner, EntityHooksInterceptor interceptor, IBackgroundJobClient jobs,
    Licensing.LicensingState? licensing = null, IEnumerable<IEnvironmentLifecycleEvents>? lifecycle = null, OrganizationMembers? members = null,
    Quotas.QuotaService? quotas = null, Hosting.HostingOptions? hosting = null, Hosting.ContainerEnvironments? containers = null)
{
    private readonly IReadOnlyList<IEnvironmentLifecycleEvents> _lifecycle = [.. lifecycle ?? []];

    private PlatformDbContext Context() => registry.ControlPlane.CreateContext(interceptor);

    public async Task<IReadOnlyList<Customer>> ListCustomersAsync(CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        return await context.Set<Customer>().AsNoTracking().OrderBy(c => c.Code).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EnvironmentInfo>> ListEnvironmentsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        var customers = await context.Set<Customer>().AsNoTracking().ToDictionaryAsync(c => c.Code, c => c.Name, cancellationToken);
        var environments = await context.Set<TenantEnvironment>().AsNoTracking().OrderBy(e => e.CustomerCode).ThenBy(e => e.Type).ThenBy(e => e.Name).ToListAsync(cancellationToken);
        var result = new List<EnvironmentInfo>(environments.Count);
        foreach (var environment in environments)
        {
            var companies = 0;
            if (registry.Find(environment.Name) is { } runtime)
            {
                await using var tenant = runtime.CreateContext(interceptor);
                try
                {
                    companies = await tenant.Set<Company>().CountAsync(cancellationToken);
                }
                catch (Npgsql.PostgresException ex) when (ex.SqlState is "42P01" or "3D000")
                {
                    // An environment being created: its database or schema does not exist yet.
                }
            }
            result.Add(new EnvironmentInfo(environment, customers.GetValueOrDefault(environment.CustomerCode, environment.CustomerCode), companies));
        }
        return result;
    }

    /// <summary>
    /// Creates a new customer or updates its name and contact and, if given, its external organization (the Hub's) and
    /// whether it is blocked.
    /// </summary>
    public async Task SaveCustomerAsync(string code, string name, string? contactEmail, CancellationToken cancellationToken = default,
        Guid? externalOrganizationId = null, bool? blocked = null, bool setExternalOrganization = false)
    {
        code = EnvironmentProvisioner.NormalizeCustomerCode(code);
        if (!EnvironmentProvisioner.IsValidCustomerCode(code))
            throw new PlatformException(T("The customer code must be 2 to 40 lowercase letters, digits or hyphens (a GUID is valid), starting with a letter or a digit."));
        // "admin" is the admin center's address segment (/admin/…).
        if (string.Equals(code, AdminCenter.PathSegment, StringComparison.OrdinalIgnoreCase))
            throw new PlatformException(T("'{0}' is reserved for the admin center.", code));
        await using var context = Context();
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var customer = await db.Set<Customer>().FirstOrDefaultAsync(c => c.Code == code, cancellationToken);
            if (customer is null)
            {
                customer = new Customer { Code = code };
                db.Add(customer);
            }
            customer.Name = name.Trim();
            customer.ContactEmail = Blank(contactEmail);
            if (setExternalOrganization || externalOrganizationId is not null)
            {
                if (externalOrganizationId is { } organization
                    && await db.Set<Customer>().AnyAsync(c => c.ExternalOrganizationId == organization && c.Code != code, cancellationToken))
                    throw new PlatformException(T("Another customer is already linked to organization {0}.", organization));
                customer.ExternalOrganizationId = externalOrganizationId;
            }
            if (blocked is { } value)
                customer.Blocked = value;
        }, cancellationToken);
        licensing?.InvalidateCustomers();
    }

    /// <summary>Deletes a customer without environments.</summary>
    public async Task DeleteCustomerAsync(string code, CancellationToken cancellationToken = default)
    {
        code = EnvironmentProvisioner.NormalizeCustomerCode(code);
        await using var context = Context();
        if (await context.Set<TenantEnvironment>().AnyAsync(e => e.CustomerCode == code, cancellationToken))
            throw new PlatformException(T("Customer '{0}' still has environments. Delete them first.", code));
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var customer = await db.Set<Customer>().FirstOrDefaultAsync(c => c.Code == code, cancellationToken);
            if (customer is not null) db.Remove(customer);
        }, cancellationToken);
        if (members is not null)
            await members.ForgetOrganizationAsync(code, cancellationToken);
        foreach (var events in _lifecycle)
            await events.OrganizationDeletedAsync(code, cancellationToken);
        licensing?.InvalidateCustomers();
    }

    /// <summary>Registers the environment (Creating) and queues its creation. Returns the row as stored.</summary>
    public async Task<TenantEnvironment> RequestCreateAsync(string customerCode, string name, EnvironmentType type, string firstCompany, CancellationToken cancellationToken = default,
        EnvironmentHosting? hosting = null)
    {
        var environment = await RegisterRowAsync(customerCode, name, type, EnvironmentState.Creating, copiedFrom: null, cancellationToken, hosting);
        var company = string.IsNullOrWhiteSpace(firstCompany) ? registry.Default.Name : firstCompany.Trim();
        jobs.Enqueue<EnvironmentJobs>(job => job.CreateAsync(environment.Name, company, CancellationToken.None));
        await RegisteredAsync(environment, cancellationToken);
        return environment;
    }

    /// <summary>Only at startup with an empty control plane: registers the default environment without queuing anything (startup creates it).</summary>
    public Task RegisterDefaultEnvironmentAsync(string customerCode, string name, CancellationToken cancellationToken = default)
        => RegisterRowAsync(customerCode, name, EnvironmentType.Production, EnvironmentState.Creating, copiedFrom: null, cancellationToken);

    /// <summary>Registers the copy (Copying) and queues the database copy. The copy belongs to the same customer as the source.</summary>
    public async Task<TenantEnvironment> RequestCopyAsync(string sourceName, string targetName, EnvironmentType type, CancellationToken cancellationToken = default,
        EnvironmentHosting? hosting = null)
    {
        TenantEnvironment? source;
        await using (var context = Context())
            source = await context.Set<TenantEnvironment>().AsNoTracking().FirstOrDefaultAsync(e => e.Name == sourceName, cancellationToken);
        if (source is null || source.State != EnvironmentState.Active)
            throw new PlatformException(T("Environment '{0}' is not active and cannot be copied.", sourceName));
        var environment = await RegisterRowAsync(source.CustomerCode, targetName, type, EnvironmentState.Copying, sourceName, cancellationToken, hosting);
        jobs.Enqueue<EnvironmentJobs>(job => job.CopyAsync(sourceName, environment.Name, CancellationToken.None));
        await RegisteredAsync(environment, cancellationToken);
        return environment;
    }

    /// <summary>
    /// Changes the environment's time zone (IANA identifier; null means the platform's). Open sessions pick it up immediately:
    /// the loaded <see cref="EnvironmentRuntime"/> holds it.
    /// </summary>
    public async Task SetTimeZoneAsync(string name, string? timeZone, CancellationToken cancellationToken = default)
    {
        timeZone = string.IsNullOrWhiteSpace(timeZone) ? null : timeZone.Trim();
        if (timeZone is not null && UserTimeZone.Find(timeZone) is null)
            throw new FieldValidationException("TimeZone", T("'{0}' is not a time zone. Use an IANA name such as Europe/Madrid.", timeZone));
        await using var context = Context();
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == name, cancellationToken)
                ?? throw new PlatformException(T("Environment '{0}' does not exist.", name));
            row.TimeZone = timeZone;
        }, cancellationToken);
        if (registry.Find(name) is { } runtime)
            runtime.TimeZone = timeZone;
    }

    /// <summary>
    /// Queues moving an active environment to its own container or back to the main instance (DF0440 without a container
    /// provider, DF0445 if it is not active).
    /// </summary>
    public async Task RequestMoveAsync(string name, EnvironmentHosting target, CancellationToken cancellationToken = default)
    {
        if (target == EnvironmentHosting.Container && hosting?.CanStartContainers != true)
            throw new PlatformException(T("No container provider is configured in this installation (DotFoundry:Hosting:Provider). ({0})", Hosting.HostingErrors.NoProvider));
        await using var context = Context();
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == name, cancellationToken)
                ?? throw new PlatformException(T("Environment '{0}' does not exist.", name));
            if (row.State != EnvironmentState.Active)
                throw new PlatformException(T("Only an active environment can be moved. ({0})", Hosting.HostingErrors.MoveNotAllowed));
            if (row.Hosting == target)
                throw new PlatformException(T("Environment '{0}' already runs there. ({1})", name, Hosting.HostingErrors.MoveNotAllowed));
            row.StatusMessage = "Moving…";
        }, cancellationToken);
        jobs.Enqueue<EnvironmentJobs>(job => job.MoveAsync(name, target, CancellationToken.None));
    }

    /// <summary>
    /// Changes the environment's tier and whether it stays running without traffic. A tier above the organization's plan
    /// needs platform staff (DF0422). A container takes the new size when it starts again: it is recreated right away.
    /// </summary>
    public async Task SetSizeAsync(string name, string? tierCode, bool? alwaysOn, bool staff, CancellationToken cancellationToken = default)
    {
        tierCode = string.IsNullOrWhiteSpace(tierCode) ? null : tierCode.Trim();
        var resized = false;
        var inContainer = false;
        await using (var context = Context())
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
            {
                var row = await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == name, cancellationToken)
                    ?? throw new PlatformException(T("Environment '{0}' does not exist.", name));
                if (!string.Equals(row.TierCode, tierCode, StringComparison.OrdinalIgnoreCase))
                {
                    if (tierCode is not null && !await db.Set<EnvironmentTier>().AnyAsync(t => t.Code == tierCode, cancellationToken))
                        throw new PlatformException(T("Tier '{0}' does not exist. ({1})", tierCode, Quotas.QuotaErrors.Unknown));
                    quotas?.CheckTier(row.CustomerCode, tierCode, staff);
                    row.TierCode = tierCode;
                    resized = true;
                }
                row.AlwaysOn = alwaysOn;
                inContainer = row.Hosting == EnvironmentHosting.Container;
            }, cancellationToken);
        }
        await registry.RefreshRemoteAsync(cancellationToken);
        if (resized && inContainer && containers is not null)
            await containers.RemoveAsync(name, cancellationToken);
    }

    /// <summary>Marks the environment Deleting and queues the deletion of its database.</summary>
    public async Task RequestDeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == name, cancellationToken)
                ?? throw new PlatformException(T("Environment '{0}' does not exist.", name));
            if (row.State is EnvironmentState.Creating or EnvironmentState.Copying)
                throw new PlatformException(T("Environment '{0}' is still being prepared; wait until it is active or failed.", name));
            row.State = EnvironmentState.Deleting;
            row.StatusMessage = "Deleting…";
        }, cancellationToken);
        jobs.Enqueue<EnvironmentJobs>(job => job.DeleteAsync(name, CancellationToken.None));
        foreach (var events in _lifecycle)
            await events.EnvironmentDeletedAsync(name, cancellationToken);
    }

    /// <summary>The environment is registered: security grants SUPER in it to its organization's owners.</summary>
    private async Task RegisteredAsync(TenantEnvironment environment, CancellationToken cancellationToken)
    {
        foreach (var events in _lifecycle)
            await events.EnvironmentRegisteredAsync(environment.CustomerCode, environment.Name, cancellationToken);
    }

    private async Task<TenantEnvironment> RegisterRowAsync(string customerCode, string name, EnvironmentType type, EnvironmentState state, string? copiedFrom, CancellationToken cancellationToken,
        EnvironmentHosting? placement = null)
    {
        var where = placement ?? hosting?.NewEnvironments ?? EnvironmentHosting.InProcess;
        if (where == EnvironmentHosting.Container && hosting?.CanStartContainers != true)
            throw new PlatformException(T("No container provider is configured in this installation (DotFoundry:Hosting:Provider). ({0})", Hosting.HostingErrors.NoProvider));
        name = Normalize(name);
        customerCode = EnvironmentProvisioner.NormalizeCustomerCode(customerCode);
        if (!EnvironmentProvisioner.IsValidName(name))
            throw new PlatformException(T("The environment name must be 2 to 40 lowercase letters, digits or hyphens, starting with a letter."));
        if (string.Equals(name, registry.ControlPlane.Name, StringComparison.OrdinalIgnoreCase))
            throw new PlatformException(T("'{0}' is reserved for the control plane.", name));
        await using var context = Context();
        if (!await context.Set<Customer>().AnyAsync(c => c.Code == customerCode, cancellationToken))
            throw new PlatformException(T("Customer '{0}' does not exist.", customerCode));
        if (await context.Set<TenantEnvironment>().AnyAsync(e => e.Name == name, cancellationToken))
            throw new PlatformException(T("An environment named '{0}' already exists.", name));
        if (quotas is not null)
            await quotas.CheckNewEnvironmentAsync(customerCode, type, cancellationToken);
        var databaseName = provisioner.DatabaseNameFor(customerCode, name);
        if (await context.Set<TenantEnvironment>().AnyAsync(e => e.DatabaseName == databaseName, cancellationToken))
            throw new PlatformException(T("Another environment already uses database '{0}'.", databaseName));
        var environment = new TenantEnvironment
        {
            Name = name, CustomerCode = customerCode, Type = type, State = state, CopiedFrom = copiedFrom,
            DatabaseName = databaseName, Hosting = where, StatusMessage = state == EnvironmentState.Creating ? "Creating…" : $"Copying from {copiedFrom}…",
        };
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), db => { db.Add(environment); return Task.CompletedTask; }, cancellationToken);
        return environment;
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Hands an already created context to <see cref="UnitOfWorkScope"/>, which disposes it when done.</summary>
internal sealed class SingleContextFactory(PlatformDbContext context) : IDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext() => context;
}
