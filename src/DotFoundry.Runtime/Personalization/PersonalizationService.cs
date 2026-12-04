using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Runtime.Security;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Personalization;

/// <summary>
/// Reads and saves page personalization: the user's profile with the user's own on top. Each user saves their own without
/// extra permission; a profile's requires modify permission on <c>dotfoundry.page_personalization</c> (an administrator).
/// </summary>
public sealed class PersonalizationService(IDbContextFactory<PlatformDbContext> factory, IPermissions? permissions = null)
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Whether the acting user can personalize a profile's pages.</summary>
    public bool CanPersonalizeProfiles => _permissions.Can(typeof(PagePersonalizationEntry), TablePermission.Modify);

    /// <summary>The page personalization in effect for the user: their profile's with their own on top.</summary>
    public async Task<PagePersonalization> LoadAsync(PageMetadata page, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!page.Personalizable) return PagePersonalization.Empty;
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var profile = await ProfileCodeAsync(context, userId, cancellationToken);
        var user = userId.ToString();
        var rows = await context.Set<PagePersonalizationEntry>().AsNoTracking()
            .Where(r => r.Page == page.Name && ((r.Scope == PersonalizationScope.User && r.Owner == user) || (r.Scope == PersonalizationScope.Profile && r.Owner == profile)))
            .ToListAsync(cancellationToken);
        var ofProfile = PagePersonalization.FromJson(rows.FirstOrDefault(r => r.Scope == PersonalizationScope.Profile)?.Content);
        var ofUser = PagePersonalization.FromJson(rows.FirstOrDefault(r => r.Scope == PersonalizationScope.User)?.Content);
        return PagePersonalization.Merge(ofProfile, ofUser);
    }

    /// <summary>The stored personalization of a scope, as is (not merged), or empty.</summary>
    public async Task<PagePersonalization> ReadAsync(PageMetadata page, PersonalizationScope scope, string owner, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var row = await context.Set<PagePersonalizationEntry>().AsNoTracking().FirstOrDefaultAsync(r => r.Page == page.Name && r.Scope == scope && r.Owner == owner, cancellationToken);
        return PagePersonalization.FromJson(row?.Content);
    }

    /// <summary>Saves (or, when empty, deletes) the page personalization of the user or a profile.</summary>
    public Task SaveAsync(PageMetadata page, PersonalizationScope scope, string owner, PagePersonalization personalization, CancellationToken cancellationToken = default)
    {
        if (!page.Personalizable)
            throw new PlatformException(T("The page {0} cannot be personalized.", page.Caption));
        if (scope == PersonalizationScope.Profile)
            _permissions.Require(typeof(PagePersonalizationEntry), TablePermission.Modify);
        return UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var rows = await context.Set<PagePersonalizationEntry>().Where(r => r.Page == page.Name && r.Scope == scope && r.Owner == owner).ToListAsync(cancellationToken);
            if (personalization.IsEmpty)
            {
                context.RemoveRange(rows);
                return;
            }
            var row = rows.FirstOrDefault();
            if (row is null)
                context.Add(new PagePersonalizationEntry { Scope = scope, Owner = owner, Page = page.Name, Content = personalization.ToJson() });
            else
                row.Content = personalization.ToJson();
            context.RemoveRange(rows.Skip(1));
        }, cancellationToken);
    }

    /// <summary>The user's profile: the assigned one or else the default (or null if there are no profiles).</summary>
    public async Task<string?> ProfileCodeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await ProfileCodeAsync(context, userId, cancellationToken);
    }

    /// <summary>The profiles, to choose which one to personalize.</summary>
    public async Task<IReadOnlyList<(string Code, string Caption)>> ProfilesAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var rows = await context.Set<Profile>().AsNoTracking().OrderBy(p => p.Code).Select(p => new { p.Code, p.Caption }).ToListAsync(cancellationToken);
        return [.. rows.Select(p => (p.Code, p.Caption))];
    }

    private static async Task<string?> ProfileCodeAsync(PlatformDbContext context, Guid userId, CancellationToken cancellationToken)
    {
        var assigned = await context.Set<UserProfile>().AsNoTracking().Where(u => u.UserId == userId).Select(u => u.ProfileCode).FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrEmpty(assigned)) return assigned;
        return await context.Set<Profile>().AsNoTracking().OrderByDescending(p => p.IsDefault).ThenBy(p => p.Code).Select(p => p.Code).FirstOrDefaultAsync(cancellationToken);
    }
}

/// <summary>
/// Each user's favorite and recent pages, for the search (Ctrl+K): one row per user and page with the favorite flag and
/// when it was last opened.
/// </summary>
[Table("user_page_bookmark", DataPerCompany = false), Caption("User Page Bookmark"), NoChangeLog]
public class UserPageBookmark : TableEntity
{
    [Key]
    [Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    [Key, MaxLength(300), Field("page"), Caption("Page")]
    public string Page { get; set; } = string.Empty;

    [Field("favorite"), Caption("Favorite")]
    public bool Favorite { get; set; }

    [Field("last_opened"), Caption("Last opened")]
    public DateTimeOffset? LastOpened { get; set; }
}

/// <summary>What the search shows before typing: favorites and the last opened pages.</summary>
public sealed record PageBookmarks(IReadOnlyList<string> Favorites, IReadOnlyList<string> Recent);

/// <summary>Saves and reads the user's favorite and recent pages.</summary>
public sealed class PageBookmarkService(IDbContextFactory<PlatformDbContext> factory, TimeProvider time)
{
    /// <summary>How many recent pages are shown.</summary>
    public const int RecentCount = 10;

    /// <summary>Records that the user opened the page.</summary>
    public Task TouchAsync(Guid userId, string page, CancellationToken cancellationToken = default)
        => UpdateAsync(userId, page, row => row.LastOpened = time.GetUtcNow(), cancellationToken);

    /// <summary>Marks or unmarks the page as a favorite.</summary>
    public Task SetFavoriteAsync(Guid userId, string page, bool favorite, CancellationToken cancellationToken = default)
        => UpdateAsync(userId, page, row => row.Favorite = favorite, cancellationToken);

    public async Task<bool> IsFavoriteAsync(Guid userId, string page, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<UserPageBookmark>().AsNoTracking().AnyAsync(b => b.UserId == userId && b.Page == page && b.Favorite, cancellationToken);
    }

    /// <summary>The favorites (ordered by page name) and the last <see cref="RecentCount"/> opened, most recent first.</summary>
    public async Task<PageBookmarks> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var rows = context.Set<UserPageBookmark>().AsNoTracking().Where(b => b.UserId == userId);
        var favorites = await rows.Where(b => b.Favorite).Select(b => b.Page).ToListAsync(cancellationToken);
        var recent = await rows.Where(b => b.LastOpened != null).OrderByDescending(b => b.LastOpened).Take(RecentCount).Select(b => b.Page).ToListAsync(cancellationToken);
        return new PageBookmarks(favorites, recent);
    }

    private Task UpdateAsync(Guid userId, string page, Action<UserPageBookmark> change, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return Task.CompletedTask;
        return UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<UserPageBookmark>().FirstOrDefaultAsync(b => b.UserId == userId && b.Page == page, cancellationToken);
            if (row is null)
            {
                row = new UserPageBookmark { UserId = userId, Page = page };
                context.Add(row);
            }
            change(row);
        }, cancellationToken);
    }
}
