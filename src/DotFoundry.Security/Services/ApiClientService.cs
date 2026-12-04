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
/// The result of creating or regenerating: the secret is only returned here and is never shown again.
/// </summary>
public sealed record ApiClientCredentials(Guid Id, string ClientId, string? Secret);

/// <summary>
/// Credentials for integrations ("API clients" page, <c>PlatformApiClientList</c>). All clients are machine-to-machine
/// (there are no applications that connect with PKCE): they get tokens at <c>/connect/token</c> with
/// <c>grant_type=client_credentials</c> and their permissions come from the assigned roles. OpenIddict stores the secret
/// as a hash, so it is only shown when it is created or regenerated. A client can be limited to some environments
/// (<c>customer/environment</c>): its token carries them and the OData API rejects the rest; with none, all of them. The
/// web app (<see cref="FirstPartyClient"/>) is also an OpenIddict application, but is not listed here.
/// </summary>
public sealed class ApiClientService(IOpenIddictApplicationManager applications, SecurityDbContext db, PermissionCache cache, ActiveApiClients? active = null)
{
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
        string? organization = null)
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
        await db.SaveChangesAsync(cancellationToken);
        return new ApiClientCredentials(id, clientId, secret);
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

    /// <summary>
    /// New secret for an M2M client; the previous one stops working immediately. Returns the secret, which is not shown
    /// again.
    /// </summary>
    public async Task<ApiClientCredentials> RegenerateSecretAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var application = await Find(id, cancellationToken);
        var secret = NewSecret();
        var descriptor = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(descriptor, application, cancellationToken);
        descriptor.ClientSecret = secret;
        await applications.UpdateAsync(application, descriptor, cancellationToken);
        active?.Forget(id);
        return new ApiClientCredentials(id, (await applications.GetClientIdAsync(application, cancellationToken))!, secret);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var application = await applications.FindByIdAsync(id.ToString(), cancellationToken);
        if (application is not null)
            await applications.DeleteAsync(application, cancellationToken);
        await db.ClientRoles.Where(cr => cr.ApplicationId == id).ExecuteDeleteAsync(cancellationToken);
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
