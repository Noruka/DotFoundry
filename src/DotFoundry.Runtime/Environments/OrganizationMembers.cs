using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.ControlPlane;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>Un miembro de una organización, tal como lo recuerda la plataforma.</summary>
public sealed record OrganizationMembership(string CustomerCode, Guid UserId, OrganizationRole Role, MemberSource Source);

/// <summary>
/// Los miembros de las organizaciones (<see cref="CustomerMember"/>, 26/11/2026), leídos del plano de control y guardados en
/// memoria: la pertenencia y el centro de administración los consultan en cada operación. Cualquier cambio pasa por aquí y
/// vacía lo guardado. Singleton.
/// </summary>
public sealed class OrganizationMembers(EnvironmentRegistry registry, IServiceScopeFactory scopes)
{
    private volatile IReadOnlyList<OrganizationMembership>? _all;

    /// <summary>Todos los miembros de todas las organizaciones.</summary>
    public IReadOnlyList<OrganizationMembership> All => _all ??= Load();

    /// <summary>Los miembros de una organización.</summary>
    public IReadOnlyList<OrganizationMembership> Of(string customerCode)
        => [.. All.Where(m => string.Equals(m.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Las organizaciones de un usuario.</summary>
    public IReadOnlyList<OrganizationMembership> OrganizationsOf(Guid userId) => [.. All.Where(m => m.UserId == userId)];

    /// <summary>Si el usuario es miembro (o propietario) de la organización.</summary>
    public bool IsMember(Guid userId, string customerCode)
        => All.Any(m => m.UserId == userId && string.Equals(m.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase));

    /// <summary>Las organizaciones de las que el usuario es propietario.</summary>
    public IReadOnlyList<string> OwnedBy(Guid userId) => [.. All.Where(m => m.UserId == userId && m.Role == OrganizationRole.Owner).Select(m => m.CustomerCode)];

    /// <summary>Da de alta al miembro o le cambia el papel (y el origen).</summary>
    public async Task SaveAsync(string customerCode, Guid userId, OrganizationRole role, MemberSource source, CancellationToken cancellationToken = default)
    {
        await WriteAsync(async db =>
        {
            var row = await db.Set<CustomerMember>().FirstOrDefaultAsync(m => m.CustomerCode == customerCode && m.UserId == userId, cancellationToken);
            if (row is null)
                db.Add(new CustomerMember { CustomerCode = customerCode, UserId = userId, Role = role, Source = source });
            else
            {
                row.Role = role;
                row.Source = source;
            }
        }, cancellationToken);
    }

    /// <summary>Quita al usuario de la organización.</summary>
    public Task RemoveAsync(string customerCode, Guid userId, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RemoveRange(await db.Set<CustomerMember>().Where(m => m.CustomerCode == customerCode && m.UserId == userId).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Quita al usuario de todas sus organizaciones (al borrarlo de la plataforma).</summary>
    public Task ForgetUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RemoveRange(await db.Set<CustomerMember>().Where(m => m.UserId == userId).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>Quita todos los miembros de una organización (al borrarla).</summary>
    public Task ForgetOrganizationAsync(string customerCode, CancellationToken cancellationToken = default)
        => WriteAsync(async db => db.RemoveRange(await db.Set<CustomerMember>().Where(m => m.CustomerCode == customerCode).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>
    /// Deja las pertenencias de un origen (el Hub) tal como las da: añade, cambia de papel y quita las que ya no están. Las
    /// de otro origen no se tocan. Devuelve las organizaciones en las que el usuario pasó a ser propietario.
    /// </summary>
    public async Task<IReadOnlyList<string>> SyncAsync(Guid userId, MemberSource source, IReadOnlyCollection<(string CustomerCode, OrganizationRole Role)> memberships,
        CancellationToken cancellationToken = default)
    {
        var promoted = new List<string>();
        await WriteAsync(async db =>
        {
            var current = await db.Set<CustomerMember>().Where(m => m.UserId == userId).ToListAsync(cancellationToken);
            foreach (var row in current.Where(r => r.Source == source && !memberships.Any(m => string.Equals(m.CustomerCode, r.CustomerCode, StringComparison.OrdinalIgnoreCase))))
                db.Remove(row);
            foreach (var (customer, role) in memberships)
            {
                var row = current.FirstOrDefault(r => string.Equals(r.CustomerCode, customer, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    db.Add(new CustomerMember { CustomerCode = customer, UserId = userId, Role = role, Source = source });
                    if (role == OrganizationRole.Owner) promoted.Add(customer);
                }
                else if (row.Source == source && row.Role != role)
                {
                    if (role == OrganizationRole.Owner) promoted.Add(customer);
                    row.Role = role;
                }
            }
        }, cancellationToken);
        return promoted;
    }

    /// <summary>Olvida lo leído; la siguiente consulta vuelve a la base de datos.</summary>
    public void Invalidate() => _all = null;

    private IReadOnlyList<OrganizationMembership> Load()
    {
        using var scope = registry.ControlPlane.CreateScope(scopes);
        using var context = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext();
        return [.. context.Set<CustomerMember>().AsNoTracking().OrderBy(m => m.CustomerCode)
            .Select(m => new OrganizationMembership(m.CustomerCode, m.UserId, m.Role, m.Source))];
    }

    private async Task WriteAsync(Func<PlatformDbContext, Task> change, CancellationToken cancellationToken)
    {
        await using (var scope = registry.ControlPlane.CreateScope(scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
        {
            await change(context);
            await context.SaveChangesAsync(cancellationToken);
        }
        Invalidate();
    }
}

/// <summary>
/// Lo que la seguridad hace cuando cambia un entorno (26/11/2026): al registrar uno nuevo, los propietarios de su organización
/// reciben SUPER en él (una asignación que se puede quitar); al borrarlo, sus asignaciones desaparecen. Sin seguridad, nada.
/// </summary>
public interface IEnvironmentLifecycleEvents
{
    Task EnvironmentRegisteredAsync(string customerCode, string environmentName, CancellationToken cancellationToken = default);

    Task EnvironmentDeletedAsync(string environmentName, CancellationToken cancellationToken = default);

    Task OrganizationDeletedAsync(string customerCode, CancellationToken cancellationToken = default);
}
