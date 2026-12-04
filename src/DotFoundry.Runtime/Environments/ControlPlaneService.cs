using Hangfire;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>Un entorno con el nombre de su cliente, tal como lo lista el centro de administración.</summary>
public sealed record EnvironmentInfo(TenantEnvironment Environment, string CustomerName, int Companies);

/// <summary>
/// Lo que hace el centro de administración (<c>/admin</c>): clientes y entornos del plano de control. Crear, copiar y borrar
/// un entorno dejan la fila en el estado pedido y encolan el job de <see cref="EnvironmentJobs"/>; la pantalla consulta el
/// estado hasta que queda Active o Failed. Trabaja siempre sobre la base de datos de control, sea cual sea el entorno de la sesión.
/// </summary>
public sealed class ControlPlaneService(EnvironmentRegistry registry, EnvironmentProvisioner provisioner, EntityHooksInterceptor interceptor, IBackgroundJobClient jobs,
    Licensing.LicensingState? licensing = null, IEnumerable<IEnvironmentLifecycleEvents>? lifecycle = null, OrganizationMembers? members = null)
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
                    // Un entorno que se está creando: su base o su esquema aún no existen.
                }
            }
            result.Add(new EnvironmentInfo(environment, customers.GetValueOrDefault(environment.CustomerCode, environment.CustomerCode), companies));
        }
        return result;
    }

    /// <summary>
    /// Crea un cliente nuevo o actualiza su nombre y contacto y, si se dan, su organización externa (la del Hub, 24/11/2026)
    /// y si está bloqueado.
    /// </summary>
    public async Task SaveCustomerAsync(string code, string name, string? contactEmail, CancellationToken cancellationToken = default,
        Guid? externalOrganizationId = null, bool? blocked = null, bool setExternalOrganization = false)
    {
        code = EnvironmentProvisioner.NormalizeCustomerCode(code);
        if (!EnvironmentProvisioner.IsValidCustomerCode(code))
            throw new PlatformException(T("The customer code must be 2 to 40 lowercase letters, digits or hyphens (a GUID is valid), starting with a letter or a digit."));
        // «admin» es el tramo del centro de administración en la dirección (/admin/…), 26/11/2026.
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

    /// <summary>Borra un cliente sin entornos.</summary>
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

    /// <summary>Registra el entorno (Creating) y encola su creación. Devuelve la fila tal como quedó.</summary>
    public async Task<TenantEnvironment> RequestCreateAsync(string customerCode, string name, EnvironmentType type, string firstCompany, CancellationToken cancellationToken = default)
    {
        var environment = await RegisterRowAsync(customerCode, name, type, EnvironmentState.Creating, copiedFrom: null, cancellationToken);
        var company = string.IsNullOrWhiteSpace(firstCompany) ? registry.Default.Name : firstCompany.Trim();
        jobs.Enqueue<EnvironmentJobs>(job => job.CreateAsync(environment.Name, company, CancellationToken.None));
        await RegisteredAsync(environment, cancellationToken);
        return environment;
    }

    /// <summary>Solo al arrancar con el plano de control vacío: registra el entorno por defecto sin encolar nada (lo crea el propio arranque).</summary>
    public Task RegisterDefaultEnvironmentAsync(string customerCode, string name, CancellationToken cancellationToken = default)
        => RegisterRowAsync(customerCode, name, EnvironmentType.Production, EnvironmentState.Creating, copiedFrom: null, cancellationToken);

    /// <summary>Registra la copia (Copying) y encola la copia de la base de datos. La copia pertenece al mismo cliente que el origen.</summary>
    public async Task<TenantEnvironment> RequestCopyAsync(string sourceName, string targetName, EnvironmentType type, CancellationToken cancellationToken = default)
    {
        TenantEnvironment? source;
        await using (var context = Context())
            source = await context.Set<TenantEnvironment>().AsNoTracking().FirstOrDefaultAsync(e => e.Name == sourceName, cancellationToken);
        if (source is null || source.State != EnvironmentState.Active)
            throw new PlatformException(T("Environment '{0}' is not active and cannot be copied.", sourceName));
        var environment = await RegisterRowAsync(source.CustomerCode, targetName, type, EnvironmentState.Copying, sourceName, cancellationToken);
        jobs.Enqueue<EnvironmentJobs>(job => job.CopyAsync(sourceName, environment.Name, CancellationToken.None));
        await RegisteredAsync(environment, cancellationToken);
        return environment;
    }

    /// <summary>
    /// Cambia la zona horaria del entorno (identificador IANA; null, la de la plataforma). Las sesiones abiertas la toman al
    /// momento: la lleva el <see cref="EnvironmentRuntime"/> cargado.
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

    /// <summary>Marca el entorno Deleting y encola el borrado de su base de datos.</summary>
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

    /// <summary>El entorno ya está registrado: la seguridad da SUPER en él a los propietarios de su organización.</summary>
    private async Task RegisteredAsync(TenantEnvironment environment, CancellationToken cancellationToken)
    {
        foreach (var events in _lifecycle)
            await events.EnvironmentRegisteredAsync(environment.CustomerCode, environment.Name, cancellationToken);
    }

    private async Task<TenantEnvironment> RegisterRowAsync(string customerCode, string name, EnvironmentType type, EnvironmentState state, string? copiedFrom, CancellationToken cancellationToken)
    {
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
        var databaseName = provisioner.DatabaseNameFor(customerCode, name);
        if (await context.Set<TenantEnvironment>().AnyAsync(e => e.DatabaseName == databaseName, cancellationToken))
            throw new PlatformException(T("Another environment already uses database '{0}'.", databaseName));
        var environment = new TenantEnvironment
        {
            Name = name, CustomerCode = customerCode, Type = type, State = state, CopiedFrom = copiedFrom,
            DatabaseName = databaseName, StatusMessage = state == EnvironmentState.Creating ? "Creating…" : $"Copying from {copiedFrom}…",
        };
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), db => { db.Add(environment); return Task.CompletedTask; }, cancellationToken);
        return environment;
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Entrega un contexto ya creado a <see cref="UnitOfWorkScope"/>, que lo cierra al terminar.</summary>
internal sealed class SingleContextFactory(PlatformDbContext context) : IDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext() => context;
}
