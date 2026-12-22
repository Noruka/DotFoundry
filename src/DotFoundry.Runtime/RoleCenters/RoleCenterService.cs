using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.RoleCenters;

/// <summary>A user's home: their profile (assigned or the default) and the Role Center it opens.</summary>
public sealed record ResolvedRoleCenter(Profile? Profile, RoleCenterMetadata? RoleCenter, bool IsAssigned);

/// <summary>
/// What the home page needs: resolving the user's Role Center, creating the profiles declared by installed extensions,
/// changing one's own profile, and saving, reading or restoring the per-user widget layout.
/// </summary>
public sealed class RoleCenterService(IDbContextFactory<PlatformDbContext> factory, IMetadataModelProvider models)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The user's profile and Role Center. It first creates missing profiles (the <c>[Profile]</c> attributes of the Role
    /// Centers in the current model), so a newly installed extension shows up without a restart. Without a user profile,
    /// the default one; if no profile is the default, the first one; if there are no profiles, the model's first Role Center.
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

    /// <summary>The profile assigned to each user (users missing from the dictionary have the default profile).</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> ListUserProfilesAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<UserProfile>().AsNoTracking().ToDictionaryAsync(u => u.UserId, u => u.ProfileCode, cancellationToken);
    }

    /// <summary>Deletes a user's home data (profile and layouts) when the user is deleted.</summary>
    public Task ForgetUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            context.RemoveRange(await context.Set<UserProfile>().Where(u => u.UserId == userId).ToListAsync(cancellationToken));
            context.RemoveRange(await context.Set<RoleCenterUserLayout>().Where(l => l.UserId == userId).ToListAsync(cancellationToken));
        }, cancellationToken);

    /// <summary>Assigns a profile to the user (or null to go back to the default profile).</summary>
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
    /// The user's widgets on that Role Center: their saved layout or, if none, the default one. A saved widget that no
    /// longer exists (its extension was uninstalled) is skipped. Also returns whether the layout is the user's own.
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

    /// <summary>Saves the user's layout for that Role Center (creates or replaces the row).</summary>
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

    /// <summary>Goes back to the Role Center's default layout by deleting the user's.</summary>
    public Task ResetLayoutAsync(Guid userId, RoleCenterMetadata roleCenter, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var rows = await context.Set<RoleCenterUserLayout>().Where(l => l.UserId == userId && l.RoleCenter == roleCenter.Name).ToListAsync(cancellationToken);
            context.RemoveRange(rows);
        }, cancellationToken);

    /// <summary>
    /// Keeps <c>dotfoundry.profile</c> in step with the installed Role Centers. Profiles whose Role Center no longer exists
    /// (its extension was uninstalled) are deleted with their user assignments, so an environment never offers a profile
    /// that cannot open. Then the profiles declared with <c>[Profile]</c> that do not exist yet are created; existing rows
    /// are left alone (the administrator may have changed them). Only one profile stays the default: the first that asks
    /// for it if there is none; if none asks and there is none, the first one created.
    /// </summary>
    public async Task EnsureProfilesAsync(MetadataModel model, CancellationToken cancellationToken = default)
    {
        var installed = model.RoleCenters.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var existing = await context.Set<Profile>().AsNoTracking().Select(p => new { p.Code, p.RoleCenter }).ToListAsync(cancellationToken);
        var orphaned = existing.Where(p => !installed.Contains(p.RoleCenter)).Select(p => p.Code).ToList();
        if (orphaned.Count > 0)
            await RemoveProfilesAsync(orphaned, cancellationToken);

        var declared = model.RoleCenters.Where(r => r.Profile is not null).ToList();
        if (declared.Count == 0) return;
        var codes = existing.Select(p => p.Code).Except(orphaned).ToList();
        var missing = declared.Where(r => !codes.Contains(r.Profile!.Code.Trim().ToUpperInvariant())).ToList();
        if (missing.Count == 0) return;

        try
        {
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
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Someone else opening home at the same time created the same profiles first.
        }
    }

    /// <summary>
    /// Deletes those profiles and the users' choice of them (those users go back to the default profile). If the default
    /// one goes, the first remaining profile becomes the default.
    /// </summary>
    private Task RemoveProfilesAsync(IReadOnlyList<string> codes, CancellationToken cancellationToken)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var profiles = await context.Set<Profile>().Where(p => codes.Contains(p.Code)).ToListAsync(cancellationToken);
            var lostDefault = profiles.Any(p => p.IsDefault);
            context.RemoveRange(profiles);
            context.RemoveRange(await context.Set<UserProfile>().Where(u => codes.Contains(u.ProfileCode)).ToListAsync(cancellationToken));
            if (lostDefault && await context.Set<Profile>().Where(p => !codes.Contains(p.Code)).OrderBy(p => p.Code).FirstOrDefaultAsync(cancellationToken) is { } next)
                next.IsDefault = true;
        }, cancellationToken);
}
