using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.Security.Model;

/// <summary>Usuario de la plataforma (ASP.NET Core Identity con claves Guid).</summary>
public class AppUser : IdentityUser<Guid>
{
    /// <summary>Nombre que se muestra en la aplicación y que rellena <c>DisplayName</c> de <c>ICurrentUser</c>.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Código corto del usuario (<c>ADMIN</c>, <c>EVA</c>): lo guardan los campos
    /// <c>[UserCode]</c> de las tablas y es <c>%me</c> en los filtros. Único, en mayúsculas.
    /// </summary>
    public string? UserCode { get; set; }

    /// <summary>Idioma de la interfaz (<c>en</c>, <c>es</c>); null, el por defecto de la plataforma. Lo cambia el usuario en «My settings».</summary>
    public string? Language { get; set; }

    /// <summary>Formato regional: fechas, números y moneda (<c>es-ES</c>, <c>en-US</c>); null, el del idioma.</summary>
    public string? Region { get; set; }

    /// <summary>Zona horaria (IANA, <c>Europe/Madrid</c>) con la que se cortan días y meses; null, la del navegador.</summary>
    public string? TimeZone { get; set; }

    /// <summary>
    /// Con identidad externa (24/11/2026), el <c>sub</c> de la persona en el proveedor (el Hub): este usuario es su sombra,
    /// con sus roles y conjuntos de permisos locales. Null para un usuario local. Único.
    /// </summary>
    public string? ExternalSubject { get; set; }

    /// <summary>Las organizaciones de la persona en el proveedor, como <c>id|rol</c>; las renueva cada inicio de sesión.</summary>
    public List<string> ExternalOrganizations { get; set; } = [];

    /// <summary>Los asientos que ocupa la persona, como <c>organización|producto</c>; los renuevan el inicio de sesión y los avisos del proveedor.</summary>
    public List<string> ExternalLicenses { get; set; } = [];
}

/// <summary>Rol: agrupa conjuntos de permisos y se asigna a usuarios y a clientes M2M.</summary>
public class AppRole : IdentityRole<Guid>
{
    public string? Description { get; set; }

    /// <summary>Un rol del sistema (Administrator) no se borra ni se renombra.</summary>
    public bool IsSystem { get; set; }

    /// <summary>
    /// La organización dueña del rol (26/11/2026): un rol que crea un propietario es de su organización y solo lo ve y lo
    /// asigna allí. Null, un rol compartido por toda la plataforma.
    /// </summary>
    public string? CustomerCode { get; set; }

    public List<RolePermissionSet> PermissionSets { get; set; } = [];
}

/// <summary>Conjunto de permisos: entradas por tabla y por página.</summary>
public class PermissionSet
{
    public Guid Id { get; set; }

    /// <summary>Código corto y único, como <c>SUPER</c> o <c>CUSTOMERS-EDIT</c>.</summary>
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Un conjunto del sistema (SUPER) no se edita ni se borra.</summary>
    public bool IsSystem { get; set; }

    /// <summary>La organización dueña del conjunto, como en <see cref="AppRole.CustomerCode"/>; null, compartido.</summary>
    public string? CustomerCode { get; set; }

    public List<PermissionSetEntry> Entries { get; set; } = [];
}

/// <summary>Tipo de objeto al que se refiere una entrada de un conjunto de permisos.</summary>
public enum PermissionObjectType
{
    /// <summary>Una tabla: leer, insertar, modificar, borrar. Nombre <c>esquema.tabla</c> o <c>*</c>.</summary>
    Table = 0,

    /// <summary>Una página: ejecutar. Nombre completo del tipo de la página o <c>*</c>.</summary>
    Page = 1,

    /// <summary>Un informe (13/11/2026): ejecutar. Nombre completo del tipo del informe o <c>*</c>.</summary>
    Report = 2,
}

/// <summary>Una línea de un conjunto de permisos: un objeto (o todos) y los permisos sobre él.</summary>
public class PermissionSetEntry
{
    public Guid Id { get; set; }
    public Guid PermissionSetId { get; set; }
    public PermissionSet PermissionSet { get; set; } = null!;
    public PermissionObjectType ObjectType { get; set; }

    /// <summary>Tabla (<c>esquema.tabla</c>), página (nombre del tipo) o <see cref="SecurityDefaults.AnyObject"/>.</summary>
    public string ObjectName { get; set; } = string.Empty;
    public bool Read { get; set; }
    public bool Insert { get; set; }
    public bool Modify { get; set; }
    public bool Delete { get; set; }
    public bool Execute { get; set; }

    /// <summary>
    /// Permisos indirectos sobre la tabla (03/12/2026): solo valen dentro del código que los declara con
    /// <see cref="IndirectPermissionAttribute"/>. Lo directo ya los incluye.
    /// </summary>
    public TablePermission Indirect { get; set; }

    public TablePermission TablePermissions =>
        (Read ? TablePermission.Read : 0) | (Insert ? TablePermission.Insert : 0) | (Modify ? TablePermission.Modify : 0) | (Delete ? TablePermission.Delete : 0);
}

/// <summary>Un conjunto de permisos asignado a un rol.</summary>
public class RolePermissionSet
{
    public Guid RoleId { get; set; }
    public AppRole Role { get; set; } = null!;
    public Guid PermissionSetId { get; set; }
    public PermissionSet PermissionSet { get; set; } = null!;
}

/// <summary>Un rol asignado a un cliente de OpenIddict (máquina a máquina o aplicación interactiva).</summary>
public class ClientRole
{
    /// <summary>Id de la aplicación en OpenIddict (<c>OpenIddictEntityFrameworkCoreApplication&lt;Guid&gt;</c>).</summary>
    public Guid ApplicationId { get; set; }
    public Guid RoleId { get; set; }
    public AppRole Role { get; set; } = null!;
}

/// <summary>
/// Un rol asignado a un usuario en una organización o en uno de sus entornos (26/11/2026). Los roles de la plataforma
/// (Administrator, Technician) siguen en la tabla <c>user_role</c> de Identity y valen en todas partes; estos solo valen
/// donde se asignan, así que un propietario da permisos a su gente sin dárselos en las demás organizaciones.
/// </summary>
public class RoleAssignment
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public AppRole Role { get; set; } = null!;

    /// <summary>La organización (el código del cliente de la plataforma).</summary>
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>El entorno; null, todos los de la organización.</summary>
    public string? EnvironmentName { get; set; }
}

/// <summary>
/// Que un propietario ya recibió su SUPER por defecto en un entorno (26/11/2026). Si después se le quita la asignación,
/// esta fila impide que vuelva sola al siguiente inicio de sesión (Shiruka: se le puede quitar una vez dentro del entorno).
/// </summary>
public class OwnerDefaultGrant
{
    public Guid UserId { get; set; }
    public string EnvironmentName { get; set; } = string.Empty;
}

/// <summary>
/// Base de datos de seguridad: usuarios, roles, conjuntos de permisos y las tablas de OpenIddict, en el esquema
/// <c>dotfoundry_security</c> de la misma base que la plataforma. Es un contexto de EF Core clásico con migraciones
/// (carpeta <c>Migrations</c>): no son tablas de extensión y no pasan por <c>SchemaSynchronizer</c>.
/// </summary>
public class SecurityDbContext(DbContextOptions<SecurityDbContext> options) : IdentityDbContext<AppUser, AppRole, Guid>(options)
{
    public DbSet<PermissionSet> PermissionSets => Set<PermissionSet>();
    public DbSet<PermissionSetEntry> PermissionSetEntries => Set<PermissionSetEntry>();
    public DbSet<RolePermissionSet> RolePermissionSets => Set<RolePermissionSet>();
    public DbSet<ClientRole> ClientRoles => Set<ClientRole>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();
    public DbSet<OwnerDefaultGrant> OwnerDefaultGrants => Set<OwnerDefaultGrant>();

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
    }
}
