using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Al arrancar: aplica las migraciones del esquema de seguridad, garantiza el conjunto SUPER y el rol Administrator,
/// y crea el primer administrador si lo dan las variables de entorno (<c>DOTFOUNDRY_ADMIN_EMAIL</c>,
/// <c>DOTFOUNDRY_ADMIN_PASSWORD</c>, <c>DOTFOUNDRY_ADMIN_NAME</c>) y aún no existe un usuario con ese correo.
/// </summary>
public sealed class SecurityBootstrap(IServiceScopeFactory scopes, IOptions<SecurityOptions> options, ILogger<SecurityBootstrap> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
        await SeedAsync(scope.ServiceProvider, options.Value.Admin, logger, cancellationToken);
    }

    /// <summary>
    /// Las líneas de LOGIN (<see cref="SecurityDefaults.LoginPermissionSet"/>): la página «My settings» y las tablas que usa, y
    /// la bandeja de informes.
    /// Se reescriben en cada arranque, así que siguen a la versión de la plataforma.
    /// </summary>
    public static IReadOnlyList<PermissionEntryInput> LoginEntries { get; } =
    [
        new(PermissionObjectType.Page, typeof(Platform.UserSettingsCard).FullName!, false, false, false, false, true),
        new(PermissionObjectType.Table, $"{SecurityDefaults.Schema}.user_settings", true, false, true, false, false),
        new(PermissionObjectType.Table, $"{SecurityDefaults.Schema}.language", true, false, false, false, false),
        new(PermissionObjectType.Table, $"{SecurityDefaults.Schema}.region", true, false, false, false, false),
        new(PermissionObjectType.Table, "dotfoundry.time_zone", true, false, false, false, false),
        // La bandeja de informes (13/11/2026): cada uno ve y borra los suyos (la lista filtra por %me); el estado lo escribe el runtime.
        new(PermissionObjectType.Page, typeof(DotFoundry.Runtime.Reports.ReportInboxList).FullName!, false, false, false, false, true),
        new(PermissionObjectType.Table, "dotfoundry.report_inbox_entry", true, false, false, true, false),
    ];

    private static async Task EnsureLoginSetAsync(SecurityDbContext db, CancellationToken cancellationToken)
    {
        var login = await db.PermissionSets.Include(s => s.Entries).FirstOrDefaultAsync(s => s.Code == SecurityDefaults.LoginPermissionSet, cancellationToken);
        if (login is null)
        {
            login = new PermissionSet { Id = Guid.CreateVersion7(), Code = SecurityDefaults.LoginPermissionSet };
            db.PermissionSets.Add(login);
        }
        login.Name = "Every signed-in user: My settings and report inbox";
        login.IsSystem = true;
        var wanted = LoginEntries.Select(e => (e.ObjectType, e.ObjectName, e.Read, e.Insert, e.Modify, e.Delete, e.Execute)).ToHashSet();
        var current = login.Entries.Select(e => (e.ObjectType, e.ObjectName, e.Read, e.Insert, e.Modify, e.Delete, e.Execute)).ToHashSet();
        if (!wanted.SetEquals(current))
        {
            db.PermissionSetEntries.RemoveRange(login.Entries);
            login.Entries = [.. LoginEntries.Select(e => new PermissionSetEntry
            {
                Id = Guid.CreateVersion7(), PermissionSetId = login.Id, ObjectType = e.ObjectType, ObjectName = e.ObjectName,
                Read = e.Read, Insert = e.Insert, Modify = e.Modify, Delete = e.Delete, Execute = e.Execute,
            })];
            db.PermissionSetEntries.AddRange(login.Entries);
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Lo que necesita cualquier base de datos de seguridad; se expone para las pruebas.</summary>
    public static async Task SeedAsync(IServiceProvider services, SecurityOptions.AdminOptions admin, ILogger logger, CancellationToken cancellationToken = default)
    {
        var db = services.GetRequiredService<SecurityDbContext>();
        var roles = services.GetRequiredService<RoleManager<AppRole>>();
        var users = services.GetRequiredService<UserManager<AppUser>>();

        var super = await db.PermissionSets.Include(s => s.Entries).FirstOrDefaultAsync(s => s.Code == SecurityDefaults.SuperPermissionSet, cancellationToken);
        if (super is null)
        {
            super = new PermissionSet
            {
                Id = Guid.CreateVersion7(),
                Code = SecurityDefaults.SuperPermissionSet,
                Name = "Full access to everything",
                IsSystem = true,
                Entries =
                [
                    new PermissionSetEntry { Id = Guid.CreateVersion7(), ObjectType = PermissionObjectType.Table, ObjectName = SecurityDefaults.AnyObject, Read = true, Insert = true, Modify = true, Delete = true },
                    new PermissionSetEntry { Id = Guid.CreateVersion7(), ObjectType = PermissionObjectType.Page, ObjectName = SecurityDefaults.AnyObject, Execute = true },
                    new PermissionSetEntry { Id = Guid.CreateVersion7(), ObjectType = PermissionObjectType.Report, ObjectName = SecurityDefaults.AnyObject, Execute = true },
                ],
            };
            db.PermissionSets.Add(super);
            await db.SaveChangesAsync(cancellationToken);
        }
        else if (!super.Entries.Any(e => e.ObjectType == PermissionObjectType.Report && e.ObjectName == SecurityDefaults.AnyObject))
        {
            // Un SUPER creado antes de los informes (13/11/2026): también los ejecuta todos.
            var entry = new PermissionSetEntry { Id = Guid.CreateVersion7(), PermissionSetId = super.Id, ObjectType = PermissionObjectType.Report, ObjectName = SecurityDefaults.AnyObject, Execute = true };
            db.PermissionSetEntries.Add(entry);
            await db.SaveChangesAsync(cancellationToken);
        }

        await EnsureLoginSetAsync(db, cancellationToken);

        var administrator = await roles.FindByNameAsync(SecurityDefaults.AdministratorRole);
        if (administrator is null)
        {
            administrator = new AppRole { Id = Guid.CreateVersion7(), Name = SecurityDefaults.AdministratorRole, Description = "Manages users, roles, permissions, clients and extensions.", IsSystem = true };
            RoleService.Check(await roles.CreateAsync(administrator));
        }
        if (!await db.RolePermissionSets.AnyAsync(l => l.RoleId == administrator.Id && l.PermissionSetId == super.Id, cancellationToken))
        {
            db.RolePermissionSets.Add(new RolePermissionSet { RoleId = administrator.Id, PermissionSetId = super.Id });
            await db.SaveChangesAsync(cancellationToken);
        }

        // El técnico de la plataforma y el SUPER que se asigna en una organización o un entorno (26/11/2026).
        await EnsureSuperRoleAsync(db, roles, super, SecurityDefaults.TechnicianRole,
            "Platform technician: everything, like the super administrator, except managing super administrators and technicians.", cancellationToken);
        await EnsureSuperRoleAsync(db, roles, super, SecurityDefaults.SuperuserRole,
            "All permissions where it is assigned: an organization or one of its environments. Owners get it in their environments.", cancellationToken);

        if (await roles.FindByNameAsync(SecurityDefaults.AnonymousRole) is null)
            RoleService.Check(await roles.CreateAsync(new AppRole
            {
                Id = Guid.CreateVersion7(), Name = SecurityDefaults.AnonymousRole, IsSystem = true,
                Description = "Visitors without a session on public pages. Give it only the permission sets you want public.",
            }));

        await EnsureFirstPartyClientAsync(services.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>(), cancellationToken);
        await services.GetRequiredService<UserService>().EnsureCodesAsync(cancellationToken);

        // Con inicio de sesión externo (26/11/2026) el primer administrador no lleva contraseña: se enlaza por su correo la
        // primera vez que entra por el proveedor.
        var external = services.GetService<PlatformIdentityOptions>()?.ExternalSignIn == true;
        if (string.IsNullOrWhiteSpace(admin.Email) || !external && string.IsNullOrWhiteSpace(admin.Password))
        {
            if (!await db.Users.AnyAsync(cancellationToken))
                logger.LogWarning("There are no users and no first administrator is configured: set DOTFOUNDRY_ADMIN_EMAIL and DOTFOUNDRY_ADMIN_PASSWORD (see docs/despliegue.md).");
            return;
        }
        if (await users.FindByEmailAsync(admin.Email) is { } existing)
        {
            if (external && !string.IsNullOrWhiteSpace(admin.Subject) && existing.ExternalSubject is null)
            {
                existing.ExternalSubject = admin.Subject.Trim();
                RoleService.Check(await users.UpdateAsync(existing));
            }
            // Vuelta al modo Local (26/11/2026): un administrador creado con inicio de sesión externo no tiene contraseña;
            // recibe la configurada para poder entrar, sin tocar la de quien ya tiene una.
            if (!external && !await users.HasPasswordAsync(existing))
            {
                RoleService.Check(await users.AddPasswordAsync(existing, admin.Password!));
                logger.LogInformation("First administrator {Email} had no password: the configured one was set.", admin.Email);
            }
            return;
        }
        var user = new AppUser { Id = Guid.CreateVersion7(), UserName = admin.Email, Email = admin.Email, EmailConfirmed = true, DisplayName = string.IsNullOrWhiteSpace(admin.Name) ? "Administrator" : admin.Name, LockoutEnabled = true,
            UserCode = await services.GetRequiredService<UserService>().SuggestCodeAsync(admin.Email, cancellationToken: cancellationToken),
            ExternalSubject = external && !string.IsNullOrWhiteSpace(admin.Subject) ? admin.Subject.Trim() : null };
        RoleService.Check(external ? await users.CreateAsync(user) : await users.CreateAsync(user, admin.Password!));
        RoleService.Check(await users.AddToRoleAsync(user, SecurityDefaults.AdministratorRole));
        logger.LogInformation("First administrator {Email} created.", admin.Email);
        services.GetRequiredService<PermissionCache>().Invalidate();
    }

    /// <summary>Un rol del sistema con el conjunto SUPER, si no existe.</summary>
    private static async Task EnsureSuperRoleAsync(SecurityDbContext db, RoleManager<AppRole> roles, PermissionSet super, string name, string description, CancellationToken cancellationToken)
    {
        var role = await roles.FindByNameAsync(name);
        if (role is null)
        {
            role = new AppRole { Id = Guid.CreateVersion7(), Name = name, Description = description, IsSystem = true };
            RoleService.Check(await roles.CreateAsync(role));
        }
        if (!await db.RolePermissionSets.AnyAsync(l => l.RoleId == role.Id && l.PermissionSetId == super.Id, cancellationToken))
        {
            db.RolePermissionSets.Add(new RolePermissionSet { RoleId = role.Id, PermissionSetId = super.Id });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// La web como aplicación de OpenIddict (<see cref="FirstPartyClient"/>): pública, código con PKCE, consentimiento
    /// implícito y los ámbitos de perfil, correo y roles. Se crea o se pone al día en cada arranque.
    /// </summary>
    public static async Task EnsureFirstPartyClientAsync(OpenIddict.Abstractions.IOpenIddictApplicationManager applications, CancellationToken cancellationToken = default)
    {
        var descriptor = new OpenIddict.Abstractions.OpenIddictApplicationDescriptor
        {
            ClientId = FirstPartyClient.ClientId,
            DisplayName = FirstPartyClient.DisplayName,
            ClientType = OpenIddict.Abstractions.OpenIddictConstants.ClientTypes.Public,
            ConsentType = OpenIddict.Abstractions.OpenIddictConstants.ConsentTypes.Implicit,
        };
        foreach (var permission in new[]
                 {
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.Authorization,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.Token,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.EndSession,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.ResponseTypes.Code,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.Scopes.Profile,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.Scopes.Email,
                     OpenIddict.Abstractions.OpenIddictConstants.Permissions.Scopes.Roles,
                 })
            descriptor.Permissions.Add(permission);
        descriptor.Requirements.Add(OpenIddict.Abstractions.OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange);
        var existing = await applications.FindByClientIdAsync(FirstPartyClient.ClientId, cancellationToken);
        if (existing is null)
            await applications.CreateAsync(descriptor, cancellationToken);
        else
            await applications.UpdateAsync(existing, descriptor, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
