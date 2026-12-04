using System.Security.Claims;
using Dynasoft.Hub.Sdk;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;

namespace DotFoundry.Hub;

/// <summary>
/// Hub shadow users: linking by <c>sub</c> or verified email is the shared logic of
/// <see cref="ExternalUsers"/>, always creating the user if it does not exist. In addition, each sign-in refreshes
/// their organizations and seats, and the Hub is the source of truth for local members (external origin).
/// </summary>
public sealed class HubUsers(UserManager<AppUser> users, TimeProvider time, ExternalUsers external)
{
    private static readonly ExternalLinkOptions LinkOptions = new() { CreateUsers = true };

    /// <summary>
    /// The shadow user of a Hub identity, created or linked if needed; null if sign-in is not allowed. The
    /// organizations come from <paramref name="memberships"/> (those the Hub supplies) or, if they could not be read,
    /// from the token claims.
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

    /// <summary>The stored organizations (<c>id|role</c>) as memberships.</summary>
    private static List<ExternalMembership> Memberships(IEnumerable<string> organizations)
        => [.. organizations.Select(ExternalUsers.ParseMembership).OfType<ExternalMembership>()];

    /// <summary>Updates local members with external origin to match the person's organizations (<c>id|role</c>).</summary>
    private Task SyncMembersAsync(AppUser user, CancellationToken cancellationToken)
        => external.SyncMembersAsync(user.Id, Memberships(user.ExternalOrganizations), cancellationToken);

    /// <summary>The token's organizations as <c>id|role</c>.</summary>
    public static List<string> Organizations(ClaimsPrincipal hub)
    {
        var role = hub.FindFirstValue(HubClaims.OrganizationRole) ?? "member";
        return [.. hub.FindAll(HubClaims.Organization).Select(c => Guid.TryParse(c.Value, out var id) ? $"{id:D}|{role}" : null).OfType<string>().Distinct()];
    }

    /// <summary>The usable seats in the token (<c>licenses</c>), as <c>organization|product</c>.</summary>
    public static List<string> Licenses(ClaimsPrincipal hub, DateTimeOffset now)
    {
        var organization = Guid.TryParse(hub.FindFirstValue(HubClaims.Organization), out var id) ? id : (Guid?)null;
        return [.. HubLicenseJson.ReadClaimValues(hub.FindAll(HubClaims.Licenses).Select(c => c.Value))
            .Where(p => HubProductStatuses.AllowsUse(p.Status) && (p.ValidUntil is null || p.ValidUntil > now))
            .Select(p => (p.OrganizationId ?? organization) is { } org ? $"{org:D}|{p.Product}" : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Adds an organization to the person ("user.accepted" webhook) if they already have a shadow user.</summary>
    public async Task JoinAsync(Guid hubUserId, Guid organization, string? role)
    {
        if (await FindAsync(hubUserId) is not { } user) return;
        var entry = $"{organization:D}|{role ?? "member"}";
        user.ExternalOrganizations = [.. user.ExternalOrganizations.Where(o => !o.StartsWith($"{organization:D}|", StringComparison.OrdinalIgnoreCase)), entry];
        await users.UpdateAsync(user);
        await SyncMembersAsync(user, CancellationToken.None);
        await users.UpdateSecurityStampAsync(user);
    }

    /// <summary>Removes a seat ("seat.released" webhook): the cookie is refreshed on the next security stamp validation.</summary>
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
