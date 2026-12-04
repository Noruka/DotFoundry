using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.RoleCenters;

/// <summary>El inicio de un usuario: su perfil (asignado o el por defecto) y el Role Center que abre.</summary>
public sealed record ResolvedRoleCenter(Profile? Profile, RoleCenterMetadata? RoleCenter, bool IsAssigned);

/// <summary>
/// Lo que necesita la página de inicio: resolver el Role Center del usuario, crear los perfiles que declaran las
/// extensiones instaladas, cambiar el perfil propio y guardar, leer o restaurar la disposición de widgets por usuario.
/// </summary>
public sealed class RoleCenterService(IDbContextFactory<PlatformDbContext> factory, IMetadataModelProvider models)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Perfil y Role Center del usuario. Antes crea los perfiles que faltan (los <c>[Profile]</c> de los Role Centers del
    /// modelo vigente), de modo que una extensión recién instalada aparece sin reiniciar. Si el usuario no tiene perfil,
    /// el por defecto; si ningún perfil es por defecto, el primero; si no hay perfiles, el primer Role Center del modelo.
    /// </summary>
    public async Task<ResolvedRoleCenter> ResolveAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var model = models.Current;
        await EnsureProfilesAsync(model, cancellationToken);

        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var profiles = await context.Set<Profile>().AsNoTracking().OrderBy(p => p.Code).ToListAsync(cancellationToken);
        var assigned = await context.Set<UserProfile>().AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

        var profile = assigned is null ? null : profiles.FirstOrDefault(p => p.Code == assigned.ProfileCode);
        var isAssigned = profile is not null;
        profile ??= profiles.FirstOrDefault(p => p.IsDefault) ?? profiles.FirstOrDefault();
        var roleCenter = profile is null ? model.RoleCenters.FirstOrDefault() : model.FindRoleCenter(profile.RoleCenter);
        return new ResolvedRoleCenter(profile, roleCenter, isAssigned);
    }

    public async Task<IReadOnlyList<Profile>> ListProfilesAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<Profile>().AsNoTracking().OrderBy(p => p.Caption).ToListAsync(cancellationToken);
    }

    /// <summary>El perfil asignado a cada usuario (los que no están en el diccionario tienen el perfil por defecto).</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> ListUserProfilesAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<UserProfile>().AsNoTracking().ToDictionaryAsync(u => u.UserId, u => u.ProfileCode, cancellationToken);
    }

    /// <summary>Borra lo que un usuario tenía en el inicio (su perfil y sus disposiciones), al borrar el usuario.</summary>
    public Task ForgetUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            context.RemoveRange(await context.Set<UserProfile>().Where(u => u.UserId == userId).ToListAsync(cancellationToken));
            context.RemoveRange(await context.Set<RoleCenterUserLayout>().Where(l => l.UserId == userId).ToListAsync(cancellationToken));
        }, cancellationToken);

    /// <summary>Asigna un perfil al usuario (o null para volver al perfil por defecto).</summary>
    public Task SetUserProfileAsync(Guid userId, string? profileCode, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<UserProfile>().FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
            if (profileCode is null)
            {
                if (row is not null) context.Remove(row);
                return;
            }
            if (!await context.Set<Profile>().AnyAsync(p => p.Code == profileCode, cancellationToken))
                throw new InvalidOperationException($"Profile '{profileCode}' does not exist.");
            if (row is null)
                context.Add(new UserProfile { UserId = userId, ProfileCode = profileCode });
            else
                row.ProfileCode = profileCode;
        }, cancellationToken);

    /// <summary>
    /// Los widgets del usuario en ese Role Center: su disposición guardada o, si no tiene, la por defecto. Un widget guardado
    /// que ya no exista (su extensión se desinstaló) se omite. Devuelve también si la disposición es la propia del usuario.
    /// </summary>
    public async Task<(IReadOnlyList<RoleCenterWidget> Widgets, bool IsCustom)> GetLayoutAsync(Guid userId, RoleCenterMetadata roleCenter, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var saved = await context.Set<RoleCenterUserLayout>().AsNoTracking()
            .FirstOrDefaultAsync(l => l.UserId == userId && l.RoleCenter == roleCenter.Name, cancellationToken);
        if (saved is null)
            return (roleCenter.Widgets, false);

        var model = models.Current;
        var slots = JsonSerializer.Deserialize<List<WidgetSlot>>(saved.Layout, Json) ?? [];
        var widgets = slots
            .Select(s => (Slot: s, Widget: model.FindWidget(s.Widget)))
            .Where(x => x.Widget is not null)
            .Select(x => new RoleCenterWidget(x.Widget!, Math.Max(1, x.Slot.Column), Math.Max(1, x.Slot.Row), Math.Max(1, x.Slot.ColumnSpan), Math.Max(1, x.Slot.RowSpan)))
            .ToList();
        return (widgets, true);
    }

    /// <summary>Guarda la disposición del usuario para ese Role Center (crea o sustituye la fila).</summary>
    public Task SaveLayoutAsync(Guid userId, RoleCenterMetadata roleCenter, IReadOnlyList<WidgetSlot> slots, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var json = JsonSerializer.Serialize(slots, Json);
            var row = await context.Set<RoleCenterUserLayout>().FirstOrDefaultAsync(l => l.UserId == userId && l.RoleCenter == roleCenter.Name, cancellationToken);
            if (row is null)
                context.Add(new RoleCenterUserLayout { UserId = userId, RoleCenter = roleCenter.Name, Layout = json });
            else
                row.Layout = json;
        }, cancellationToken);

    /// <summary>Vuelve a la disposición por defecto del Role Center: borra la del usuario.</summary>
    public Task ResetLayoutAsync(Guid userId, RoleCenterMetadata roleCenter, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var rows = await context.Set<RoleCenterUserLayout>().Where(l => l.UserId == userId && l.RoleCenter == roleCenter.Name).ToListAsync(cancellationToken);
            context.RemoveRange(rows);
        }, cancellationToken);

    /// <summary>
    /// Crea en <c>dotfoundry.profile</c> los perfiles declarados con <c>[Profile]</c> que aún no existen. Las filas que ya están no
    /// se tocan (el administrador puede haberlas cambiado). Solo un perfil queda por defecto: el primero que lo pide si no
    /// hay ninguno; si ninguno lo pide y no hay ninguno, el primero creado.
    /// </summary>
    public async Task EnsureProfilesAsync(MetadataModel model, CancellationToken cancellationToken = default)
    {
        var declared = model.RoleCenters.Where(r => r.Profile is not null).ToList();
        if (declared.Count == 0) return;
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var codes = await context.Set<Profile>().AsNoTracking().Select(p => p.Code).ToListAsync(cancellationToken);
        var missing = declared.Where(r => !codes.Contains(r.Profile!.Code.Trim().ToUpperInvariant())).ToList();
        if (missing.Count == 0) return;

        await UnitOfWorkScope.RunAsync(factory, async scope =>
        {
            var hasDefault = await scope.Set<Profile>().AnyAsync(p => p.IsDefault, cancellationToken);
            foreach (var roleCenter in missing)
            {
                var attribute = roleCenter.Profile!;
                var isDefault = !hasDefault && (attribute.IsDefault || missing.All(r => !r.Profile!.IsDefault));
                scope.Add(new Profile
                {
                    Code = attribute.Code.Trim().ToUpperInvariant(),
                    Caption = attribute.Caption ?? roleCenter.SourceCaption,
                    RoleCenter = roleCenter.Name,
                    IsDefault = isDefault,
                });
                hasDefault |= isDefault;
            }
        }, cancellationToken);
    }
}
