using Microsoft.EntityFrameworkCore;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

/// <summary>
/// The API clients in the admin center: those of their organizations for an owner, all of them for platform staff. An
/// organization's client only gets into that organization's environments. Creating one returns its secret in the row
/// (only that once).
/// </summary>
public sealed class PlatformApiClientSource(ApiClientService clients, RoleService roles, SecurityHere here, EnvironmentRegistry registry, ICurrentUser me,
    TimeProvider time) : AdministratorSource<PlatformApiClient>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformApiClient>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var credentials = (await clients.AllCredentialsAsync(cancellationToken)).Where(c => c.IsActive(now)).ToLookup(c => c.ApplicationId);
        return [.. (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).Select(c => new PlatformApiClient
        {
            SystemId = c.Id, ClientId = c.ClientId, DisplayName = c.DisplayName, Roles = Join(c.Roles), Environments = string.Join(',', c.Environments), CustomerCode = c.Organization,
            ActiveCredentials = credentials[c.Id].Count(),
            ExpiringSoon = credentials[c.Id].Any(k => k.ExpiresAt is { } expires && expires - now <= ApiClientService.ExpiryNotice),
        })];
    }

    public override async Task<PlatformApiClient> InsertAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        var organization = Here.OwnerForNew(row.CustomerCode);
        var credentials = await clients.CreateAsync(row.DisplayName, [], Environments(row.Environments, organization), cancellationToken, organization, ApiClientActions.Who(me));
        var created = await ReloadAsync(credentials.Id, cancellationToken);
        created.Secret = credentials.Secret;
        return created;
    }

    public override async Task<PlatformApiClient> ModifyAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        var current = await ReloadAsync(row.SystemId, cancellationToken);
        Here.RequireEdit(current.CustomerCode);
        var organization = Blank(row.CustomerCode);
        if (!string.Equals(organization, current.CustomerCode, StringComparison.OrdinalIgnoreCase))
            Here.RequireEdit(organization);
        await clients.UpdateAsync(row.SystemId, row.DisplayName, await ApiClientRoles.IdsAsync(roles, PlatformUserSource.Split(current.Roles), cancellationToken),
            Environments(row.Environments, organization), cancellationToken, organization, setOrganization: true);
        var saved = await ReloadAsync(row.SystemId, cancellationToken);
        // The newly created secret stays visible while the card stays open.
        saved.Secret = row.Secret;
        return saved;
    }

    public override async Task DeleteAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        Here.RequireEdit((await ReloadAsync(row.SystemId, cancellationToken)).CustomerCode);
        await clients.DeleteAsync(row.SystemId, cancellationToken);
    }

    private async Task<PlatformApiClient> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(c => c.SystemId == id) ?? throw new PlatformException(T("The client no longer exists."));

    /// <summary>
    /// The environments in the list (<c>organization/environment</c>); with an organization, only its own (DF0357).
    /// </summary>
    private IReadOnlyCollection<string> Environments(string? text, string? organization)
    {
        var list = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in list)
        {
            var parts = entry.Split('/', 2);
            var customer = parts.Length == 2 ? parts[0] : registry.Find(entry)?.CustomerCode;
            if (organization is not null && !string.Equals(customer, organization, StringComparison.OrdinalIgnoreCase))
                throw new FieldValidationException(nameof(PlatformApiClient.Environments),
                    T("'{0}' is not an environment of organization '{1}'. ({2})", entry, organization, AdminCenterErrors.ClientEnvironment));
        }
        return list;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

/// <summary>
/// The roles of each API client: shared or its organization's; platform roles can only be assigned by platform staff.
/// </summary>
public sealed class PlatformApiClientRoleSource(ApiClientService clients, RoleService roles, SecurityHere here) : AdministratorSource<PlatformApiClientRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformApiClientRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).ToList();
        if (query.TryGet<Guid>(nameof(PlatformApiClientRole.ClientId), out var id))
            list = [.. list.Where(c => c.Id == id)];
        return [.. list.SelectMany(c => c.Roles.Select(role => new PlatformApiClientRole { ClientId = c.Id, RoleName = role }))];
    }

    public override async Task<PlatformApiClientRole> InsertAsync(PlatformApiClientRole row, CancellationToken cancellationToken)
    {
        var client = await FindAsync(row.ClientId, cancellationToken);
        Here.RequireEdit(client.Organization);
        if (client.Roles.Contains(row.RoleName, StringComparer.Ordinal))
            throw new PlatformException(T("The client already has the role {0}.", row.RoleName));
        if (SecurityDefaults.PlatformRoles.Contains(row.RoleName, StringComparer.OrdinalIgnoreCase) && (client.Organization is not null || !Here.Scope.IsStaff))
            throw new PermissionDeniedException(T("The role {0} belongs to the platform: it cannot be assigned in an organization or an environment. ({1})", row.RoleName, AdminCenterErrors.PlatformRole));
        var role = (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == row.RoleName);
        if (role?.CustomerCode is { } owner && !string.Equals(owner, client.Organization, StringComparison.OrdinalIgnoreCase))
            throw new PermissionDeniedException(T("The role {0} belongs to another organization. ({1})", row.RoleName, AdminCenterErrors.NotYourOrganization));
        await clients.UpdateAsync(client.Id, client.DisplayName, await ApiClientRoles.IdsAsync(roles, [.. client.Roles, row.RoleName], cancellationToken), client.Environments, cancellationToken);
        return row;
    }

    public override async Task DeleteAsync(PlatformApiClientRole row, CancellationToken cancellationToken)
    {
        var client = await FindAsync(row.ClientId, cancellationToken);
        Here.RequireEdit(client.Organization);
        await clients.UpdateAsync(client.Id, client.DisplayName, await ApiClientRoles.IdsAsync(roles, client.Roles.Where(r => r != row.RoleName), cancellationToken), client.Environments, cancellationToken);
    }

    private async Task<ApiClientSummary> FindAsync(Guid id, CancellationToken cancellationToken)
        => (await clients.ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == id) ?? throw new PlatformException(T("The client no longer exists."));
}

/// <summary>
/// The credentials of the API clients the admin center shows to whoever opens it: the name can be changed; "New
/// credential" on the client and "Revoke" on the row do the rest.
/// </summary>
public sealed class PlatformApiClientCredentialSource(ApiClientService clients, SecurityHere here, TimeProvider time) : AdministratorSource<PlatformApiClientCredential>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override async Task<IReadOnlyList<PlatformApiClientCredential>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var visible = (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).Select(c => c.Id).ToHashSet();
        if (query.TryGet<Guid>(nameof(PlatformApiClientCredential.ClientId), out var id))
            visible.IntersectWith([id]);
        var now = time.GetUtcNow();
        return [.. (await clients.AllCredentialsAsync(cancellationToken)).Where(c => visible.Contains(c.ApplicationId)).Select(c => Row(c, now))];
    }

    public override async Task<PlatformApiClientCredential> ModifyAsync(PlatformApiClientCredential row, CancellationToken cancellationToken)
    {
        await RequireEditAsync(clients, Here, row.ClientId, cancellationToken);
        await clients.RenameCredentialAsync(row.ClientId, row.SystemId, row.Name, cancellationToken);
        return (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(c => c.SystemId == row.SystemId);
    }

    /// <summary>Only whoever can edit the client changes its credentials.</summary>
    internal static async Task<ApiClientSummary> RequireEditAsync(ApiClientService clients, SecurityHere here, Guid clientId, CancellationToken cancellationToken)
    {
        var client = (await clients.ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == clientId) ?? throw new PlatformException(T("The client no longer exists."));
        here.RequireEdit(client.Organization);
        return client;
    }

    private static PlatformApiClientCredential Row(Model.ApiClientCredential credential, DateTimeOffset now) => new()
    {
        SystemId = credential.Id, ClientId = credential.ApplicationId, Name = credential.Name, CreatedAt = credential.CreatedAt, CreatedBy = credential.CreatedBy,
        ExpiresAt = credential.ExpiresAt, LastUsedAt = credential.LastUsedAt, RevokedAt = credential.RevokedAt,
        Status = credential.RevokedAt is not null ? ApiCredentialStatus.Revoked
            : !credential.IsActive(now) ? ApiCredentialStatus.Expired
            : credential.ExpiresAt is { } expires && expires - now <= ApiClientService.ExpiryNotice ? ApiCredentialStatus.ExpiringSoon
            : ApiCredentialStatus.Active,
    };
}

internal static class ApiClientRoles
{
    /// <summary>The role ids by name; a name that does not exist is a field error.</summary>
    public static async Task<IReadOnlyCollection<Guid>> IdsAsync(RoleService roles, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var all = (await roles.AllAsync(cancellationToken)).ToDictionary(r => r.Name!, r => r.Id, StringComparer.Ordinal);
        return [.. names.Select(name => all.TryGetValue(name, out var id) ? id
            : throw new FieldValidationException(nameof(PlatformApiClientRole.RoleName), T("'{0}' does not exist in {1}.", name, T("Roles"))))];
    }
}
