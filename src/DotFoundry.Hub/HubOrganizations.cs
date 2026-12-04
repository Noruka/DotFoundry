using Dynasoft.Hub.Sdk;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Hub;

/// <summary>
/// Las organizaciones de una persona según el Hub (26/11/2026, capacidad C2 de la guía): <c>GET api/v1/organizations/context</c>
/// con su token devuelve cada pertenencia activa con su papel, así el papel ya no depende de que el token traiga
/// <c>org_role</c>. Se guarda en memoria un rato (<see cref="HubSettings.OrganizationCache"/>). Si el Hub no responde
/// devuelve null y quien llama sigue con lo que dice el token.
/// </summary>
public sealed class HubOrganizations(IHubClient client, IMemoryCache cache, HubSettings settings, ILogger<HubOrganizations> logger)
{
    /// <summary>Las pertenencias de la persona del token, o null si no se pudieron leer.</summary>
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

    /// <summary>Las pertenencias como <c>id|papel</c>, el formato de <c>AppUser.ExternalOrganizations</c>.</summary>
    public static List<string> Entries(IEnumerable<HubOrganizationMembership> memberships)
        => [.. memberships.Select(m => $"{m.OrganizationId:D}|{(string.IsNullOrWhiteSpace(m.Role) ? "member" : m.Role.Trim().ToLowerInvariant())}").Distinct(StringComparer.OrdinalIgnoreCase)];
}
