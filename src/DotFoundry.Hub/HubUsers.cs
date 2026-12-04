using System.Security.Claims;
using Dynasoft.Hub.Sdk;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;

namespace DotFoundry.Hub;

/// <summary>
/// Los usuarios sombra del Hub (24/11/2026): el enlace por <c>sub</c> o correo verificado es el común de
/// <see cref="ExternalUsers"/> (26/11/2026), siempre creando el usuario si no existe. Además, cada inicio de sesión renueva
/// sus organizaciones y sus asientos, y el Hub manda sobre los miembros locales (origen externo).
/// </summary>
public sealed class HubUsers(UserManager<AppUser> users, TimeProvider time, ExternalUsers external)
{
    private static readonly ExternalLinkOptions LinkOptions = new() { CreateUsers = true };

    /// <summary>
    /// El usuario sombra de una identidad del Hub, creado o enlazado si hace falta; null si no se puede entrar. Las
    /// organizaciones salen de <paramref name="memberships"/> (las que da el Hub, 26/11/2026) o, si no se pudieron leer,
    /// de los claims del token.
    /// </summary>
    public async Task<AppUser?> LinkAsync(ClaimsPrincipal hub, IReadOnlyList<HubOrganizationMembership>? memberships = null, CancellationToken cancellationToken = default)
    {
        var organizations = memberships is null ? Organizations(hub) : HubOrganizations.Entries(memberships);
        var person = new ExternalPerson(hub.FindFirstValue(HubClaims.Subject), hub.FindFirstValue(HubClaims.Email),
            string.Equals(hub.FindFirstValue(HubClaims.EmailVerified), "true", StringComparison.OrdinalIgnoreCase), hub.FindFirstValue(HubClaims.Name));
        var result = await external.LinkAsync(person, LinkOptions, Memberships(organizations), user =>
        {
            user.ExternalOrganizations = organizations;
            user.ExternalLicenses = Licenses(hub, time.GetUtcNow());
        }, cancellationToken);
        return result.User;
    }

    /// <summary>Las organizaciones guardadas (<c>id|rol</c>) como pertenencias.</summary>
    private static List<ExternalMembership> Memberships(IEnumerable<string> organizations)
        => [.. organizations.Select(ExternalUsers.ParseMembership).OfType<ExternalMembership>()];

    /// <summary>Deja los miembros locales con origen externo como dicen las organizaciones de la persona (<c>id|rol</c>).</summary>
    private Task SyncMembersAsync(AppUser user, CancellationToken cancellationToken)
        => external.SyncMembersAsync(user.Id, Memberships(user.ExternalOrganizations), cancellationToken);

    /// <summary>Las organizaciones del token como <c>id|rol</c>.</summary>
    public static List<string> Organizations(ClaimsPrincipal hub)
    {
        var role = hub.FindFirstValue(HubClaims.OrganizationRole) ?? "member";
        return [.. hub.FindAll(HubClaims.Organization).Select(c => Guid.TryParse(c.Value, out var id) ? $"{id:D}|{role}" : null).OfType<string>().Distinct()];
    }

    /// <summary>Los asientos del token (<c>licenses</c>) que se pueden usar, como <c>organización|producto</c>.</summary>
    public static List<string> Licenses(ClaimsPrincipal hub, DateTimeOffset now)
    {
        var organization = Guid.TryParse(hub.FindFirstValue(HubClaims.Organization), out var id) ? id : (Guid?)null;
        return [.. HubLicenseJson.ReadClaimValues(hub.FindAll(HubClaims.Licenses).Select(c => c.Value))
            .Where(p => HubProductStatuses.AllowsUse(p.Status) && (p.ValidUntil is null || p.ValidUntil > now))
            .Select(p => (p.OrganizationId ?? organization) is { } org ? $"{org:D}|{p.Product}" : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Añade una organización a la persona (aviso «user.accepted») si ya tiene sombra.</summary>
    public async Task JoinAsync(Guid hubUserId, Guid organization, string? role)
    {
        if (await FindAsync(hubUserId) is not { } user) return;
        var entry = $"{organization:D}|{role ?? "member"}";
        user.ExternalOrganizations = [.. user.ExternalOrganizations.Where(o => !o.StartsWith($"{organization:D}|", StringComparison.OrdinalIgnoreCase)), entry];
        await users.UpdateAsync(user);
        await SyncMembersAsync(user, CancellationToken.None);
        await users.UpdateSecurityStampAsync(user);
    }

    /// <summary>Quita un asiento (aviso «seat.released»): la cookie se renueva en el siguiente contraste del sello.</summary>
    public async Task ReleaseSeatAsync(Guid hubUserId, Guid organization, string product)
    {
        if (await FindAsync(hubUserId) is not { } user) return;
        var entry = $"{organization:D}|{product}";
        if (user.ExternalLicenses.RemoveAll(l => string.Equals(l, entry, StringComparison.OrdinalIgnoreCase)) == 0) return;
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user);
    }

    private Task<AppUser?> FindAsync(Guid hubUserId)
    {
        var subject = hubUserId.ToString("D");
        return users.Users.FirstOrDefaultAsync(u => u.ExternalSubject == subject);
    }
}
