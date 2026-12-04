using Dynasoft.Hub.Sdk;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Hub;

/// <summary>
/// A person's organizations according to the Hub: <c>GET api/v1/organizations/context</c>
/// with their token returns each active membership with its role, so the role does not depend on the token carrying
/// <c>org_role</c>. Cached in memory for a while (<see cref="HubSettings.OrganizationCache"/>). If the Hub does not answer
/// it returns null and the caller falls back to what the token says.
/// </summary>
public sealed class HubOrganizations(IHubClient client, IMemoryCache cache, HubSettings settings, ILogger<HubOrganizations> logger)
{
    /// <summary>The memberships of the token's person, or null if they could not be read.</summary>
    public async Task<IReadOnlyList<HubOrganizationMembership>?> OfAsync(string? userAccessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userAccessToken)) return null;
        var key = (typeof(HubOrganizations), userAccessToken);
        if (cache.TryGetValue(key, out IReadOnlyList<HubOrganizationMembership>? known)) return known;
        try
        {
            var context = await client.GetOrganizationContextAsync(userAccessToken, cancellationToken);
            IReadOnlyList<HubOrganizationMembership> memberships = [.. context.Organizations];
            cache.Set(key, memberships, settings.OrganizationCache);
            return memberships;
        }
        catch (Exception exception) when (exception is HubException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The organizations of a Dynasoft Hub user could not be read; using the token.");
            return null;
        }
    }

    /// <summary>The memberships as <c>id|role</c>, the <c>AppUser.ExternalOrganizations</c> format.</summary>
    public static List<string> Entries(IEnumerable<HubOrganizationMembership> memberships)
        => [.. memberships.Select(m => $"{m.OrganizationId:D}|{(string.IsNullOrWhiteSpace(m.Role) ? "member" : m.Role.Trim().ToLowerInvariant())}").Distinct(StringComparer.OrdinalIgnoreCase)];
}
