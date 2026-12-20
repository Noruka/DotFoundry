using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.Security.Model;

/// <summary>Platform user (ASP.NET Core Identity with Guid keys).</summary>
public class AppUser : IdentityUser<Guid>
{
    /// <summary>Name shown in the application; fills <c>DisplayName</c> of <c>ICurrentUser</c>.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Short user code (<c>ADMIN</c>, <c>EVA</c>): stored by the tables' <c>[UserCode]</c> fields and matched by
    /// <c>%me</c> in filters. Unique, uppercase.
    /// </summary>
    public string? UserCode { get; set; }

    /// <summary>
    /// UI language (<c>en</c>, <c>es</c>); null means the platform default. The user changes it in "My settings".
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// Regional format: dates, numbers and currency (<c>es-ES</c>, <c>en-US</c>); null means the language's.
    /// </summary>
    public string? Region { get; set; }

    /// <summary>
    /// Time zone (IANA, <c>Europe/Madrid</c>) used to split days and months; null means the browser's.
    /// </summary>
    public string? TimeZone { get; set; }

    /// <summary>
    /// With external identity, the person's <c>sub</c> at the provider: this user is their shadow, with local
    /// roles and permission sets. Null for a local user. Unique.
    /// </summary>
    public string? ExternalSubject { get; set; }
}

/// <summary>Role: groups permission sets and is assigned to users and M2M clients.</summary>
public class AppRole : IdentityRole<Guid>
{
    public string? Description { get; set; }

    /// <summary>A system role (Administrator) cannot be deleted or renamed.</summary>
    public bool IsSystem { get; set; }

    /// <summary>
    /// The organization that owns the role: a role created by an owner belongs to their organization and is only seen
    /// and assigned there. Null means a role shared across the platform.
    /// </summary>
    public string? CustomerCode { get; set; }

    public List<RolePermissionSet> PermissionSets { get; set; } = [];
}

/// <summary>Permission set: entries per table and per page.</summary>
public class PermissionSet
{
    public Guid Id { get; set; }

    /// <summary>Short unique code, such as <c>SUPER</c> or <c>CUSTOMERS-EDIT</c>.</summary>
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>A system set (SUPER) cannot be edited or deleted.</summary>
    public bool IsSystem { get; set; }

    /// <summary>
    /// The organization that owns the set, as in <see cref="AppRole.CustomerCode"/>; null means shared.
    /// </summary>
    public string? CustomerCode { get; set; }

    public List<PermissionSetEntry> Entries { get; set; } = [];
}

/// <summary>Type of object a permission set entry refers to.</summary>
public enum PermissionObjectType
{
    /// <summary>A table: read, insert, modify, delete. Name <c>schema.table</c> or <c>*</c>.</summary>
    Table = 0,

    /// <summary>A page: execute. Full type name of the page or <c>*</c>.</summary>
    Page = 1,

    /// <summary>A report: execute. Full type name of the report or <c>*</c>.</summary>
    Report = 2,
}

/// <summary>A permission set line: an object (or all of them) and the permissions on it.</summary>
public class PermissionSetEntry
{
    public Guid Id { get; set; }
    public Guid PermissionSetId { get; set; }
    public PermissionSet PermissionSet { get; set; } = null!;
    public PermissionObjectType ObjectType { get; set; }

    /// <summary>Table (<c>schema.table</c>), page (type name) or <see cref="SecurityDefaults.AnyObject"/>.</summary>
    public string ObjectName { get; set; } = string.Empty;
    public bool Read { get; set; }
    public bool Insert { get; set; }
    public bool Modify { get; set; }
    public bool Delete { get; set; }
    public bool Execute { get; set; }

    /// <summary>
    /// Indirect permissions on the table: they only apply inside code that declares them with
    /// <see cref="IndirectPermissionAttribute"/>. Direct permissions already include them.
    /// </summary>
    public TablePermission Indirect { get; set; }

    public TablePermission TablePermissions =>
        (Read ? TablePermission.Read : 0) | (Insert ? TablePermission.Insert : 0) | (Modify ? TablePermission.Modify : 0) | (Delete ? TablePermission.Delete : 0);
}

/// <summary>A permission set assigned to a role.</summary>
public class RolePermissionSet
{
    public Guid RoleId { get; set; }
    public AppRole Role { get; set; } = null!;
    public Guid PermissionSetId { get; set; }
    public PermissionSet PermissionSet { get; set; } = null!;
}

/// <summary>A role assigned to an OpenIddict client (machine-to-machine or interactive application).</summary>
public class ClientRole
{
    /// <summary>Application id in OpenIddict (<c>OpenIddictEntityFrameworkCoreApplication&lt;Guid&gt;</c>).</summary>
    public Guid ApplicationId { get; set; }
    public Guid RoleId { get; set; }
    public AppRole Role { get; set; } = null!;
}

/// <summary>
/// One secret of an M2M client. A client has several so a secret can be rotated without downtime: create a new one,
/// deploy it, revoke the old one. Only the hash is stored, with the same algorithm OpenIddict uses for its own secret.
/// </summary>
public class ApiClientCredential
{
    public Guid Id { get; set; }

    /// <summary>Application id in OpenIddict.</summary>
    public Guid ApplicationId { get; set; }

    public string Name { get; set; } = string.Empty;
    public string SecretHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Email of whoever created it; null for the credential migrated from the client's original secret.</summary>
    public string? CreatedBy { get; set; }

    /// <summary>Null: it does not expire (only the credential migrated from the original secret).</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }

    /// <summary>When the expiry notice was sent, so it is sent once.</summary>
    public DateTimeOffset? ExpiryNoticeSentAt { get; set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is not { } expires || expires > now);
}

/// <summary>
/// The instance's sign-in options, set by platform staff in the Admin center (<c>SignInSettingsCard</c>). A single row
/// (<see cref="SingleId"/>); without it, the defaults below apply.
/// </summary>
public class SignInSettings
{
    public const int SingleId = 1;
    public const string DefaultAcceptedAmr = "mfa, otp, hwk, swk, fido";

    public int Id { get; set; } = SingleId;

    /// <summary>"Forgot your password?" on the sign-in screen (needs the instance email).</summary>
    public bool AllowPasswordReset { get; set; } = true;

    public int ResetLinkMinutes { get; set; } = 30;
    public int WelcomeLinkHours { get; set; } = 24;
    public bool AllowPasskeys { get; set; } = true;

    /// <summary>Platform staff without two-step verification set it up on the sign-in screen before going on.</summary>
    public bool RequireStaffTwoFactor { get; set; }

    /// <summary>With an external provider: sign-in is refused unless its token says a second factor was used.</summary>
    public bool RequireProviderMfa { get; set; }

    /// <summary>The <c>amr</c> values that count as a second factor, comma-separated.</summary>
    public string AcceptedAmr { get; set; } = DefaultAcceptedAmr;

    public int MaxCredentialDays { get; set; } = 730;

    public IReadOnlyList<string> AcceptedAmrValues
        => [.. AcceptedAmr.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>
/// A role assigned to a user in an organization or in one of its environments. Platform roles (Administrator,
/// Technician) stay in Identity's <c>user_role</c> table and apply everywhere; these only apply where they are
/// assigned, so an owner grants permissions to their people without granting them in other organizations.
/// </summary>
public class RoleAssignment
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public AppRole Role { get; set; } = null!;

    /// <summary>The organization (the platform customer's code).</summary>
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>The environment; null means all of the organization's environments.</summary>
    public string? EnvironmentName { get; set; }
}

/// <summary>
/// Records that an owner already received their default SUPER in an environment. If the assignment is later removed,
/// this row keeps it from coming back on the next sign-in (it can be removed from inside the environment).
/// </summary>
public class OwnerDefaultGrant
{
    public Guid UserId { get; set; }
    public string EnvironmentName { get; set; } = string.Empty;
}

/// <summary>
/// Security database: users, roles, permission sets and the OpenIddict tables, in the <c>dotfoundry_security</c>
/// schema of the same database as the platform. It is a classic EF Core context with migrations (<c>Migrations</c>
/// folder): these are not extension tables and do not go through <c>SchemaSynchronizer</c>.
/// </summary>
public class SecurityDbContext(DbContextOptions<SecurityDbContext> options) : IdentityDbContext<AppUser, AppRole, Guid>(options)
{
    public DbSet<PermissionSet> PermissionSets => Set<PermissionSet>();
    public DbSet<PermissionSetEntry> PermissionSetEntries => Set<PermissionSetEntry>();
    public DbSet<RolePermissionSet> RolePermissionSets => Set<RolePermissionSet>();
    public DbSet<ClientRole> ClientRoles => Set<ClientRole>();
    public DbSet<ApiClientCredential> ApiClientCredentials => Set<ApiClientCredential>();
    public DbSet<SignInSettings> SignInSettings => Set<SignInSettings>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();
    public DbSet<OwnerDefaultGrant> OwnerDefaultGrants => Set<OwnerDefaultGrant>();

    // Version 3 adds passkeys. Fixed here rather than read from IdentityOptions so the design-time factory, which has no
    // application services, builds the same model as the running host.
    protected override Version SchemaVersion => IdentitySchemaVersions.Version3;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(SecurityDefaults.Schema);
        builder.UseOpenIddict<Guid>();

        builder.Entity<AppUser>(user =>
        {
            user.ToTable("user");
            user.Property(u => u.DisplayName).HasMaxLength(200);
            user.Property(u => u.UserCode).HasMaxLength(50);
            user.HasIndex(u => u.UserCode).IsUnique();
            user.Property(u => u.ExternalSubject).HasMaxLength(200);
            user.HasIndex(u => u.ExternalSubject).IsUnique();
        });
        builder.Entity<AppRole>(role =>
        {
            role.ToTable("role");
            role.Property(r => r.Description).HasMaxLength(500);
            role.Property(r => r.CustomerCode).HasMaxLength(40);
        });
        builder.Entity<IdentityUserRole<Guid>>().ToTable("user_role");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claim");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_login");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_token");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claim");
        builder.Entity<IdentityUserPasskey<Guid>>(passkey =>
        {
            passkey.ToTable("user_passkey");
            passkey.HasKey(p => p.CredentialId);
            passkey.Property(p => p.CredentialId).HasMaxLength(1024);
            passkey.OwnsOne(p => p.Data).ToJson();
            passkey.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId).IsRequired();
        });

        builder.Entity<PermissionSet>(set =>
        {
            set.ToTable("permission_set");
            set.Property(s => s.Code).HasMaxLength(50);
            set.HasIndex(s => s.Code).IsUnique();
            set.Property(s => s.Name).HasMaxLength(200);
            set.Property(s => s.CustomerCode).HasMaxLength(40);
            set.HasMany(s => s.Entries).WithOne(e => e.PermissionSet).HasForeignKey(e => e.PermissionSetId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<PermissionSetEntry>(entry =>
        {
            entry.ToTable("permission_set_entry");
            entry.Property(e => e.ObjectName).HasMaxLength(400);
            entry.Property(e => e.Indirect).HasColumnName("indirect_permissions");
            entry.HasIndex(e => new { e.PermissionSetId, e.ObjectType, e.ObjectName }).IsUnique();
        });
        builder.Entity<RolePermissionSet>(link =>
        {
            link.ToTable("role_permission_set");
            link.HasKey(l => new { l.RoleId, l.PermissionSetId });
            link.HasOne(l => l.Role).WithMany(r => r.PermissionSets).HasForeignKey(l => l.RoleId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne(l => l.PermissionSet).WithMany().HasForeignKey(l => l.PermissionSetId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<RoleAssignment>(assignment =>
        {
            assignment.ToTable("user_role_assignment");
            assignment.Property(a => a.CustomerCode).HasMaxLength(40);
            assignment.Property(a => a.EnvironmentName).HasMaxLength(40);
            assignment.HasIndex(a => new { a.UserId, a.RoleId, a.CustomerCode, a.EnvironmentName }).IsUnique().AreNullsDistinct(false);
            assignment.HasIndex(a => a.CustomerCode);
            assignment.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            assignment.HasOne(a => a.Role).WithMany().HasForeignKey(a => a.RoleId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<OwnerDefaultGrant>(grant =>
        {
            grant.ToTable("owner_default_grant");
            grant.HasKey(g => new { g.UserId, g.EnvironmentName });
            grant.Property(g => g.EnvironmentName).HasMaxLength(40);
            grant.HasOne<AppUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ClientRole>(link =>
        {
            link.ToTable("client_role");
            link.HasKey(l => new { l.ApplicationId, l.RoleId });
            link.HasOne(l => l.Role).WithMany().HasForeignKey(l => l.RoleId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<SignInSettings>(settings =>
        {
            settings.ToTable("sign_in_settings");
            settings.Property(s => s.Id).ValueGeneratedNever();
            settings.Property(s => s.AcceptedAmr).HasMaxLength(200);
            settings.Ignore(s => s.AcceptedAmrValues);
        });
        builder.Entity<ApiClientCredential>(credential =>
        {
            credential.ToTable("api_client_credential");
            credential.Property(c => c.Name).HasMaxLength(100);
            credential.Property(c => c.SecretHash).HasMaxLength(400);
            credential.Property(c => c.CreatedBy).HasMaxLength(256);
            credential.Property(c => c.RevokedBy).HasMaxLength(256);
            credential.HasIndex(c => c.ApplicationId);
            credential.HasOne<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreApplication<Guid>>().WithMany()
                .HasForeignKey(c => c.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
