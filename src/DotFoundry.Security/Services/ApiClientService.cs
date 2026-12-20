using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>A client as the screen lists it.</summary>
public sealed record ApiClientSummary(Guid Id, string ClientId, string DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<string> Environments, string? Organization = null);

/// <summary>
/// The result of creating a client or adding a credential: the secret is only returned here and is never shown again.
/// </summary>
public sealed record ApiClientCredentials(Guid Id, string ClientId, string? Secret, Guid? CredentialId = null);

/// <summary>Errors of API client credentials.</summary>
public static class ApiCredentialErrors
{
    /// <summary>The secret belongs to a credential that was revoked or has expired.</summary>
    public const string Inactive = "DF0556";

    /// <summary>The client already has the most active credentials it can have, or the expiry is out of range.</summary>
    public const string Limit = "DF0557";
}

/// <summary>
/// Credentials for integrations ("API clients" page, <c>PlatformApiClientList</c>). All clients are machine-to-machine
/// (there are no applications that connect with PKCE): they get tokens at <c>/connect/token</c> with
/// <c>grant_type=client_credentials</c> and their permissions come from the assigned roles. A client has up to
/// <see cref="MaxActiveCredentials"/> active credentials (<see cref="ApiClientCredential"/>), each with its own secret,
/// expiry and revocation, so a secret is rotated without downtime. Only the hash is stored, so a secret is only shown
/// when it is created. A client can be limited to some environments
/// (<c>customer/environment</c>): its token carries them and the OData API rejects the rest; with none, all of them. The
/// web app (<see cref="FirstPartyClient"/>) is also an OpenIddict application, but is not listed here.
/// </summary>
public sealed class ApiClientService(IOpenIddictApplicationManager applications, SecurityDbContext db, PermissionCache cache, ActiveApiClients? active = null,
    TimeProvider? time = null, SignInSettingsService? settings = null)
{
    public const int MaxActiveCredentials = 10;
    public const int MaxCredentialNameLength = 100;

    /// <summary>How long a new credential lasts unless another lifetime is chosen.</summary>
    public static readonly TimeSpan DefaultCredentialLifetime = TimeSpan.FromDays(365);

    /// <summary>The longest lifetime a new credential can have unless Sign-in Settings says otherwise.</summary>
    public static readonly TimeSpan MaxCredentialLifetime = TimeSpan.FromDays(730);

    /// <summary>The longest lifetime a new credential can have, as Sign-in Settings says.</summary>
    public async Task<TimeSpan> MaxLifetimeAsync(CancellationToken cancellationToken = default)
        => settings is null ? MaxCredentialLifetime : TimeSpan.FromDays((await settings.GetAsync(cancellationToken)).MaxCredentialDays);

    /// <summary>How long before a credential expires its expiry is announced.</summary>
    public static readonly TimeSpan ExpiryNotice = TimeSpan.FromDays(14);

    private DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();

    /// <summary>OpenIddict application property with the allowed environments.</summary>
    public const string EnvironmentsProperty = "dotfoundry:environments";

    /// <summary>
    /// Application property with the client's organization; without it, the client belongs to the platform.
    /// </summary>
    public const string OrganizationProperty = "dotfoundry:organization";

    public async Task<List<ApiClientSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var roleNames = await db.ClientRoles.AsNoTracking()
            .Select(cr => new { cr.ApplicationId, Name = cr.Role.Name! })
            .ToListAsync(cancellationToken);
        var list = new List<ApiClientSummary>();
        await foreach (var application in applications.ListAsync(cancellationToken: cancellationToken))
        {
            var clientId = (await applications.GetClientIdAsync(application, cancellationToken))!;
            if (clientId == FirstPartyClient.ClientId) continue;
            var id = Guid.Parse((await applications.GetIdAsync(application, cancellationToken))!);
            list.Add(new ApiClientSummary(id, clientId,
                await applications.GetDisplayNameAsync(application, cancellationToken) ?? "",
                roleNames.Where(r => r.ApplicationId == id).Select(r => r.Name).Order().ToList(),
                await EnvironmentsOfAsync(application, cancellationToken), await OrganizationOfAsync(application, cancellationToken)));
        }
        return list.OrderBy(c => c.DisplayName).ToList();
    }

    /// <summary>
    /// Registers an M2M client (confidential, <c>client_credentials</c>, scope <c>dotfoundry</c>) and returns its
    /// secret, which is not shown again.
    /// </summary>
    public async Task<ApiClientCredentials> CreateAsync(string displayName, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<string>? environments = null, CancellationToken cancellationToken = default,
        string? organization = null, string? createdBy = null)
    {
        displayName = displayName.Trim();
        if (displayName.Length == 0) throw new PlatformException(T("The client needs a name."));
        var clientId = NewClientId(displayName);
        var secret = NewSecret();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientSecret = secret,
            DisplayName = displayName,
            ClientType = ClientTypes.Confidential,
        };
        descriptor.Permissions.Add(Permissions.Endpoints.Token);
        descriptor.Permissions.Add(Permissions.Prefixes.Scope + SecurityDefaults.ApiScope);
        descriptor.Permissions.Add(Permissions.GrantTypes.ClientCredentials);
        SetEnvironments(descriptor, environments);
        SetOrganization(descriptor, organization);
        var application = await applications.CreateAsync(descriptor, cancellationToken);
        var id = Guid.Parse((await applications.GetIdAsync(application, cancellationToken))!);
        foreach (var roleId in roleIds.Distinct())
            db.ClientRoles.Add(new ClientRole { ApplicationId = id, RoleId = roleId });
        var first = await MaxLifetimeAsync(cancellationToken) is var max && max < DefaultCredentialLifetime ? max : DefaultCredentialLifetime;
        var credential = await NewCredentialAsync(id, T("Initial"), secret, first, createdBy, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ApiClientCredentials(id, clientId, secret, credential.Id);
    }

    /// <summary>
    /// Changes name, roles and environments; the organization only if requested (<paramref name="setOrganization"/>).
    /// </summary>
    public async Task UpdateAsync(Guid id, string displayName, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<string>? environments = null, CancellationToken cancellationToken = default,
        string? organization = null, bool setOrganization = false)
    {
        var application = await Find(id, cancellationToken);
        var descriptor = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(descriptor, application, cancellationToken);
        descriptor.DisplayName = displayName.Trim();
        SetEnvironments(descriptor, environments);
        if (setOrganization)
            SetOrganization(descriptor, organization);
        await applications.UpdateAsync(application, descriptor, cancellationToken);
        var links = await db.ClientRoles.Where(cr => cr.ApplicationId == id).ToListAsync(cancellationToken);
        db.ClientRoles.RemoveRange(links.Where(l => !roleIds.Contains(l.RoleId)));
        foreach (var roleId in roleIds.Where(r => links.All(l => l.RoleId != r)).Distinct())
            db.ClientRoles.Add(new ClientRole { ApplicationId = id, RoleId = roleId });
        await db.SaveChangesAsync(cancellationToken);
        cache.Invalidate();
        active?.Forget(id);
    }

    /// <summary>Every client's credentials, newest first, revoked and expired ones included.</summary>
    public Task<List<ApiClientCredential>> AllCredentialsAsync(CancellationToken cancellationToken = default)
        => db.ApiClientCredentials.AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync(cancellationToken);

    /// <summary>A client's credentials, newest first, revoked and expired ones included.</summary>
    public Task<List<ApiClientCredential>> CredentialsAsync(Guid id, CancellationToken cancellationToken = default)
        => db.ApiClientCredentials.AsNoTracking().Where(c => c.ApplicationId == id).OrderByDescending(c => c.CreatedAt).ToListAsync(cancellationToken);

    /// <summary>
    /// Adds a credential that lasts <paramref name="lifetime"/> (at most <see cref="MaxCredentialLifetime"/>). The other
    /// credentials keep working. Returns the secret, which is not shown again.
    /// </summary>
    public async Task<ApiClientCredentials> AddCredentialAsync(Guid id, string name, TimeSpan lifetime, string? createdBy = null, CancellationToken cancellationToken = default)
    {
        var application = await Find(id, cancellationToken);
        var now = Now;
        var active = (await db.ApiClientCredentials.AsNoTracking().Where(c => c.ApplicationId == id).ToListAsync(cancellationToken)).Count(c => c.IsActive(now));
        if (active >= MaxActiveCredentials)
            throw new PlatformException(T("A client can have at most {0} active credentials: revoke one first. ({1})", MaxActiveCredentials, ApiCredentialErrors.Limit));
        var secret = NewSecret();
        var credential = await NewCredentialAsync(id, name, secret, lifetime, createdBy, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ApiClientCredentials(id, (await applications.GetClientIdAsync(application, cancellationToken))!, secret, credential.Id);
    }

    public async Task RenameCredentialAsync(Guid id, Guid credentialId, string name, CancellationToken cancellationToken = default)
    {
        var credential = await FindCredentialAsync(id, credentialId, cancellationToken);
        credential.Name = CredentialName(name);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Revokes a credential: its secret no longer gets tokens and the tokens it got stop working within 30 seconds.
    /// </summary>
    public async Task RevokeCredentialAsync(Guid id, Guid credentialId, string? revokedBy = null, CancellationToken cancellationToken = default)
    {
        var credential = await FindCredentialAsync(id, credentialId, cancellationToken);
        if (credential.RevokedAt is not null) return;
        credential.RevokedAt = Now;
        credential.RevokedBy = revokedBy;
        await db.SaveChangesAsync(cancellationToken);
        active?.ForgetCredential(credentialId);
    }

    private async Task<ApiClientCredential> NewCredentialAsync(Guid id, string name, string secret, TimeSpan lifetime, string? createdBy, CancellationToken cancellationToken)
    {
        var max = await MaxLifetimeAsync(cancellationToken);
        if (lifetime <= TimeSpan.Zero || lifetime > max + TimeSpan.FromDays(1))
            throw new PlatformException(T("A credential lasts between one day and {0} days. ({1})", (int)max.TotalDays, ApiCredentialErrors.Limit));
        var hasher = applications as IClientSecretHasher ?? throw new InvalidOperationException("The OpenIddict application manager cannot hash client secrets.");
        var now = Now;
        var credential = new ApiClientCredential
        {
            Id = Guid.CreateVersion7(), ApplicationId = id, Name = CredentialName(name), SecretHash = await hasher.HashAsync(secret, cancellationToken),
            CreatedAt = now, CreatedBy = createdBy, ExpiresAt = now + lifetime,
        };
        db.ApiClientCredentials.Add(credential);
        return credential;
    }

    private async Task<ApiClientCredential> FindCredentialAsync(Guid id, Guid credentialId, CancellationToken cancellationToken)
        => await db.ApiClientCredentials.FirstOrDefaultAsync(c => c.Id == credentialId && c.ApplicationId == id, cancellationToken)
            ?? throw new PlatformException(T("The credential no longer exists."));

    private static string CredentialName(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > MaxCredentialNameLength)
            throw new PlatformException(T("A credential name needs between 1 and {0} characters.", MaxCredentialNameLength));
        return name;
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var application = await applications.FindByIdAsync(id.ToString(), cancellationToken);
        if (application is not null)
            await applications.DeleteAsync(application, cancellationToken);
        await db.ClientRoles.Where(cr => cr.ApplicationId == id).ExecuteDeleteAsync(cancellationToken);
        await db.ApiClientCredentials.Where(c => c.ApplicationId == id).ExecuteDeleteAsync(cancellationToken);
        active?.Forget(id);
    }

    /// <summary>A client's roles, to put as claims in its token.</summary>
    public Task<List<string>> RolesOfAsync(Guid applicationId, CancellationToken cancellationToken = default)
        => db.ClientRoles.AsNoTracking().Where(cr => cr.ApplicationId == applicationId).Select(cr => cr.Role.Name!).ToListAsync(cancellationToken);

    /// <summary>
    /// The environments the client is limited to (<c>customer/environment</c>); empty if it can call all of them.
    /// </summary>
    public async Task<List<string>> EnvironmentsOfAsync(object application, CancellationToken cancellationToken = default)
    {
        var properties = await applications.GetPropertiesAsync(application, cancellationToken);
        return properties.TryGetValue(EnvironmentsProperty, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(e => e.GetString()!).Where(e => !string.IsNullOrEmpty(e)).Order(StringComparer.Ordinal).ToList()
            : [];
    }

    /// <summary>
    /// The client's organization (the platform customer's code), or null if it belongs to the platform.
    /// </summary>
    public async Task<string?> OrganizationOfAsync(object application, CancellationToken cancellationToken = default)
    {
        var properties = await applications.GetPropertiesAsync(application, cancellationToken);
        return properties.TryGetValue(OrganizationProperty, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } code ? code : null;
    }

    private static void SetOrganization(OpenIddictApplicationDescriptor descriptor, string? organization)
    {
        if (string.IsNullOrWhiteSpace(organization))
            descriptor.Properties.Remove(OrganizationProperty);
        else
            descriptor.Properties[OrganizationProperty] = JsonSerializer.SerializeToElement(organization.Trim().ToLowerInvariant());
    }

    private static void SetEnvironments(OpenIddictApplicationDescriptor descriptor, IReadOnlyCollection<string>? environments)
    {
        var list = (environments ?? []).Select(e => e.Trim()).Where(e => e.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (list.Length == 0)
            descriptor.Properties.Remove(EnvironmentsProperty);
        else
            descriptor.Properties[EnvironmentsProperty] = JsonSerializer.SerializeToElement(list);
    }

    private async Task<object> Find(Guid id, CancellationToken cancellationToken)
        => await applications.FindByIdAsync(id.ToString(), cancellationToken) ?? throw new PlatformException(T("The client no longer exists."));

    private static string NewClientId(string displayName)
    {
        var slug = new string(displayName.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (slug.Length > 30) slug = slug[..30];
        return $"{(slug.Length == 0 ? "client" : slug)}-{RandomNumberGenerator.GetHexString(8, lowercase: true)}";
    }

    private static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
