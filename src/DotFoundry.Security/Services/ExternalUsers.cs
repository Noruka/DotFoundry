using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// What an external identity provider says about a person: their <c>sub</c>, email and name.
/// <c>EmailVerifiedByProvider</c>: whether the provider itself said the email is verified (<c>email_verified</c>), not the
/// configuration (<c>TrustEmail</c>). Only then is a platform staff member linked by email.
/// </summary>
public sealed record ExternalPerson(string? Subject, string? Email, bool EmailVerified, string? Name, bool EmailVerifiedByProvider = true);

/// <summary>
/// An organization of a person according to the provider: its external id (GUID) or its code, and the person's role in
/// it.
/// </summary>
public sealed record ExternalMembership(string Organization, string? Role);

/// <summary>How to link an external person to their shadow user.</summary>
public sealed record ExternalLinkOptions
{
    /// <summary>
    /// Whether the user is created when it does not exist (always with the Hub; in Oidc mode only with
    /// <c>NewUsers=Create</c>).
    /// </summary>
    public bool CreateUsers { get; init; } = true;

    /// <summary>If set, only emails from these domains are accepted.</summary>
    public IReadOnlyCollection<string> AllowedEmailDomains { get; init; } = [];
}

/// <summary>The result of linking: the shadow user, or the code of the reason the person cannot sign in.</summary>
public sealed record ExternalLinkResult(AppUser? User, string? Error)
{
    public static ExternalLinkResult Denied(string error) => new(null, error);
}

/// <summary>
/// The shadow users of an external identity provider (shared by the Hub and Oidc mode): each person has a local
/// <see cref="AppUser"/> with their roles and permission sets, linked by the provider's <c>sub</c>
/// (<see cref="AppUser.ExternalSubject"/>). The first time, the person is linked by verified email to an existing user
/// or, if allowed, a user without roles is created. An email already linked to another <c>sub</c> cannot sign in
/// (DF0363). If the provider supplies organizations, they are copied as local members with an external source: they are
/// added, change role and are removed as the provider says, and a new owner gets their default SUPER in the
/// organization's environments.
/// </summary>
public sealed class ExternalUsers(UserManager<AppUser> users, UserService service, OrganizationMembers members, LicensingState licensing,
    RoleAssignments assignments, ControlPlaneService control)
{
    /// <summary>
    /// The shadow user of <paramref name="person"/>, linked or created if needed. A null <paramref name="memberships"/>
    /// leaves organizations as they are (they are managed in the admin center).
    /// </summary>
    public async Task<ExternalLinkResult> LinkAsync(ExternalPerson person, ExternalLinkOptions options, IReadOnlyCollection<ExternalMembership>? memberships = null,
        Action<AppUser>? update = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(person.Subject))
            return ExternalLinkResult.Denied(IdentityErrors.SubjectConflict);
        var email = string.IsNullOrWhiteSpace(person.Email) ? null : person.Email.Trim();
        var user = await users.Users.FirstOrDefaultAsync(u => u.ExternalSubject == person.Subject, cancellationToken);
        if (user is null && person.EmailVerified && email is not null)
        {
            user = await users.FindByEmailAsync(email);
            if (user is not null && user.ExternalSubject is not null && user.ExternalSubject != person.Subject)
                return ExternalLinkResult.Denied(IdentityErrors.SubjectConflict);
            // Staff (Administrator, Technician) are not linked by an email that only the configuration trusts: with a
            // provider that does not verify emails, anyone who put that email on their account would sign in as an
            // administrator. Link them by identifier (DOTFOUNDRY_ADMIN_SUBJECT for the first one) or grant the role
            // later.
            if (user is not null && user.ExternalSubject is null && !person.EmailVerifiedByProvider
                && (await users.GetRolesAsync(user)).Any(r => SecurityDefaults.StaffRoles.Contains(r, StringComparer.Ordinal)))
                return ExternalLinkResult.Denied(IdentityErrors.SubjectConflict);
        }
        if (!DomainAllowed(user?.Email ?? email, options.AllowedEmailDomains))
            return ExternalLinkResult.Denied(IdentityErrors.UserNotAllowed);
        var created = user is null;
        if (user is null)
        {
            if (email is null)
                return ExternalLinkResult.Denied(IdentityErrors.SubjectConflict);
            if (!options.CreateUsers)
                return ExternalLinkResult.Denied(IdentityErrors.UserNotAllowed);
            if (await users.FindByEmailAsync(email) is not null)
                // A user with that email exists, but the provider does not vouch for it: do not link blindly.
                return ExternalLinkResult.Denied(IdentityErrors.SubjectConflict);
            user = new AppUser
            {
                Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = person.EmailVerified, LockoutEnabled = true,
                UserCode = await service.SuggestCodeAsync(email, cancellationToken: cancellationToken),
            };
        }
        if (await users.IsLockedOutAsync(user))
            return ExternalLinkResult.Denied(IdentityErrors.UserNotAllowed);

        user.ExternalSubject = person.Subject;
        if (!string.IsNullOrWhiteSpace(person.Name)) user.DisplayName = person.Name.Trim();
        else if (string.IsNullOrEmpty(user.DisplayName)) user.DisplayName = email ?? person.Subject;
        update?.Invoke(user);
        var result = created ? await users.CreateAsync(user) : await users.UpdateAsync(user);
        if (!result.Succeeded)
            return ExternalLinkResult.Denied(IdentityErrors.UserNotAllowed);
        if (memberships is not null)
            await SyncMembersAsync(user.Id, memberships, cancellationToken);
        return new ExternalLinkResult(user, null);
    }

    /// <summary>Makes the local members with an external source match the person's organizations.</summary>
    public async Task SyncMembersAsync(Guid userId, IReadOnlyCollection<ExternalMembership> memberships, CancellationToken cancellationToken = default)
    {
        var wanted = memberships
            .Select(m => (Customer: CustomerCodeOf(m.Organization), Role: PlatformAdminCenterAccess.RoleOf(m.Role)))
            .Where(m => m.Customer is not null)
            .GroupBy(m => m.Customer!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Any(m => m.Role == OrganizationRole.Owner) ? OrganizationRole.Owner : OrganizationRole.Member))
            .ToList();
        var promoted = await members.SyncAsync(userId, MemberSource.External, wanted, cancellationToken);
        if (promoted.Count == 0) return;
        var environments = await control.ListEnvironmentsAsync(cancellationToken);
        foreach (var organization in promoted)
            await assignments.GrantOwnerDefaultsAsync(userId, organization,
                environments.Where(e => string.Equals(e.Environment.CustomerCode, organization, StringComparison.OrdinalIgnoreCase)).Select(e => e.Environment.Name), cancellationToken);
    }

    /// <summary>
    /// The customer code of an external organization: by external id (GUID) or by code; null if it is not in the
    /// platform.
    /// </summary>
    public string? CustomerCodeOf(string organization)
    {
        if (string.IsNullOrWhiteSpace(organization)) return null;
        var value = organization.Trim();
        if (Guid.TryParse(value, out var id) && licensing.CustomerOf(id) is { } byId) return byId.Code;
        return licensing.Customer(value.ToLowerInvariant())?.Code;
    }

    /// <summary>Parses an <c>id</c> or <c>id|role</c> value of the organizations claim.</summary>
    public static ExternalMembership? ParseMembership(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split('|', 2, StringSplitOptions.TrimEntries);
        return parts[0].Length == 0 ? null : new ExternalMembership(parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
    }

    /// <summary>Whether the email belongs to one of the allowed domains (no list: all).</summary>
    public static bool DomainAllowed(string? email, IReadOnlyCollection<string> domains)
    {
        if (domains.Count == 0) return true;
        var at = email?.LastIndexOf('@') ?? -1;
        if (at < 0) return false;
        var domain = email![(at + 1)..];
        return domains.Any(d => string.Equals(d.Trim().TrimStart('@'), domain, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Error codes for sign-in with an external provider (range <c>DF0360</c>–<c>DF0369</c>).</summary>
public static class IdentityErrors
{
    /// <summary>
    /// <c>Authority</c> or <c>ClientId</c> is missing in Oidc mode, or the authority is not https outside development.
    /// </summary>
    public const string OidcMisconfigured = "DF0360";

    /// <summary>The provider configuration cannot be read or the code redemption fails.</summary>
    public const string ProviderUnavailable = "DF0361";

    /// <summary>
    /// The person cannot sign in: they have no user, their domain is not allowed or they are blocked.
    /// </summary>
    public const string UserNotAllowed = "DF0362";

    /// <summary>The email is already linked to another identity, or the token has no identifier or email.</summary>
    public const string SubjectConflict = "DF0363";

    /// <summary>With external sign-in there are no local passwords.</summary>
    public const string ExternalPasswords = "DF0364";

    /// <summary>The codes of this range that the person signing in can see.</summary>
    public static readonly string[] SignInErrors = [ProviderUnavailable, UserNotAllowed, SubjectConflict];
}
