using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Lo que dice un proveedor de identidad externo de una persona: su <c>sub</c>, su correo y su nombre.
/// <c>EmailVerifiedByProvider</c>: si el propio proveedor dijo que el correo está verificado (<c>email_verified</c>), no la configuración
/// (<c>TrustEmail</c>). Solo así se enlaza por correo a alguien del personal de la plataforma (auditoría S-15, 03/12/2026).
/// </summary>
public sealed record ExternalPerson(string? Subject, string? Email, bool EmailVerified, string? Name, bool EmailVerifiedByProvider = true);

/// <summary>Una organización de una persona según el proveedor: su id externo (GUID) o su código, y su papel en ella.</summary>
public sealed record ExternalMembership(string Organization, string? Role);

/// <summary>Cómo enlazar una persona externa con su usuario sombra.</summary>
public sealed record ExternalLinkOptions
{
    /// <summary>Si se crea el usuario cuando no existe (el Hub siempre; el modo Oidc solo con <c>NewUsers=Create</c>).</summary>
    public bool CreateUsers { get; init; } = true;

    /// <summary>Si tiene valores, solo entran correos de esos dominios.</summary>
    public IReadOnlyCollection<string> AllowedEmailDomains { get; init; } = [];
}

/// <summary>El resultado de enlazar: el usuario sombra, o el código del motivo por el que no puede entrar.</summary>
public sealed record ExternalLinkResult(AppUser? User, string? Error)
{
    public static ExternalLinkResult Denied(string error) => new(null, error);
}

/// <summary>
/// Los usuarios sombra de un proveedor de identidad externo (24/11/2026 con el Hub; común al Hub y al modo Oidc desde el
/// 26/11/2026): cada persona tiene un <see cref="AppUser"/> local con sus roles y conjuntos de permisos, enlazado por el
/// <c>sub</c> del proveedor (<see cref="AppUser.ExternalSubject"/>). La primera vez se enlaza por el correo verificado con
/// un usuario que ya existía o, si se permite, se crea uno sin roles. Un correo ya enlazado a otro <c>sub</c> no entra
/// (DF0363). Si el proveedor da las organizaciones, se copian como miembros locales con origen externo: se añaden, cambian
/// de papel y se quitan según lo que diga, y un propietario nuevo recibe su SUPER por defecto en los entornos de la
/// organización.
/// </summary>
public sealed class ExternalUsers(UserManager<AppUser> users, UserService service, OrganizationMembers members, LicensingState licensing,
    RoleAssignments assignments, ControlPlaneService control)
{
    /// <summary>
    /// El usuario sombra de <paramref name="person"/>, enlazado o creado si hace falta. <paramref name="memberships"/> null deja
    /// las organizaciones como están (se gestionan en el centro de administración).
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
            // El personal (Administrator, Technician) no se enlaza por un correo que solo da por bueno la configuración: con
            // un proveedor que no verifica correos, cualquiera que pusiera ese correo en su cuenta entraría como administrador.
            // Se enlaza por su identificador (DOTFOUNDRY_ADMIN_SUBJECT para el primero) o se le da el papel después.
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
                // Existe un usuario con ese correo, pero el proveedor no lo da por verificado: no se enlaza a ciegas.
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

    /// <summary>Deja los miembros locales con origen externo como dicen las organizaciones de la persona.</summary>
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

    /// <summary>El código del cliente de una organización externa: por su id externo (GUID) o por su código; null si no es de la plataforma.</summary>
    public string? CustomerCodeOf(string organization)
    {
        if (string.IsNullOrWhiteSpace(organization)) return null;
        var value = organization.Trim();
        if (Guid.TryParse(value, out var id) && licensing.CustomerOf(id) is { } byId) return byId.Code;
        return licensing.Customer(value.ToLowerInvariant())?.Code;
    }

    /// <summary>Lee un valor <c>id</c> o <c>id|rol</c> del claim de organizaciones.</summary>
    public static ExternalMembership? ParseMembership(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split('|', 2, StringSplitOptions.TrimEntries);
        return parts[0].Length == 0 ? null : new ExternalMembership(parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
    }

    /// <summary>Si el correo es de uno de los dominios permitidos (sin lista, todos).</summary>
    public static bool DomainAllowed(string? email, IReadOnlyCollection<string> domains)
    {
        if (domains.Count == 0) return true;
        var at = email?.LastIndexOf('@') ?? -1;
        if (at < 0) return false;
        var domain = email![(at + 1)..];
        return domains.Any(d => string.Equals(d.Trim().TrimStart('@'), domain, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Los códigos de error del inicio de sesión con un proveedor externo (26/11/2026, tramo <c>DF0360</c>–<c>DF0369</c>).</summary>
public static class IdentityErrors
{
    /// <summary>Falta <c>Authority</c> o <c>ClientId</c> con el modo Oidc, o la autoridad no es https fuera de desarrollo.</summary>
    public const string OidcMisconfigured = "DF0360";

    /// <summary>No se puede leer la configuración del proveedor o falla el canje del código.</summary>
    public const string ProviderUnavailable = "DF0361";

    /// <summary>La persona no puede entrar: no tiene usuario, su dominio no está permitido o está bloqueada.</summary>
    public const string UserNotAllowed = "DF0362";

    /// <summary>El correo ya está enlazado a otra identidad, o el token no trae identificador o correo.</summary>
    public const string SubjectConflict = "DF0363";

    /// <summary>Con inicio de sesión externo no hay contraseñas locales.</summary>
    public const string ExternalPasswords = "DF0364";

    /// <summary>Los códigos de este tramo que puede ver quien inicia sesión.</summary>
    public static readonly string[] SignInErrors = [ProviderUnavailable, UserNotAllowed, SubjectConflict];
}
