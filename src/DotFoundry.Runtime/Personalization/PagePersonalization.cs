using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Personalization;

/// <summary>Who owns a personalization: a user or a profile (the baseline for all its users).</summary>
public enum PersonalizationScope
{
    User,
    Profile,
}

/// <summary>
/// A page's personalization for a user or a profile. <see cref="Content"/> is JSON (<see cref="PagePersonalization"/>)
/// with stable keys: a key that no longer exists is ignored and a new field appears in its code position, so updating
/// an extension never breaks a personalization.
/// </summary>
[Table("page_personalization", DataPerCompany = false), Caption("Page Personalization"), NoChangeLog]
public class PagePersonalizationEntry : TableEntity
{
    [Key]
    [Field("scope"), Caption("Scope")]
    public PersonalizationScope Scope { get; set; }

    /// <summary>The user id or the profile code.</summary>
    [Key, MaxLength(50), Field("owner"), Caption("Owner")]
    public string Owner { get; set; } = string.Empty;

    /// <summary>The page name (its type name).</summary>
    [Key, MaxLength(300), Field("page"), Caption("Page")]
    public string Page { get; set; } = string.Empty;

    [Field("content"), Caption("Content")]
    public string Content { get; set; } = "{}";
}

/// <summary>How an item was personalized: its key, whether it is hidden and, for a column, its width; for a group, whether it starts collapsed.</summary>
public sealed record PersonalizedItem(string Key, bool Hidden = false, string? Width = null, bool? Collapsed = null);

/// <summary>
/// A page's personalization. Each list stores the order and what changed in its items: a list's columns (by
/// <see cref="FieldMetadata.Key"/>), a card's groups (by their code caption) and each group's fields, and the subpages
/// and FactBoxes (by their page name). An empty list means "as in code".
/// </summary>
public sealed record PagePersonalization
{
    public static readonly PagePersonalization Empty = new();

    public IReadOnlyList<PersonalizedItem> Columns { get; init; } = [];
    public IReadOnlyList<PersonalizedItem> Groups { get; init; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<PersonalizedItem>> Fields { get; init; } = new Dictionary<string, IReadOnlyList<PersonalizedItem>>();
    public IReadOnlyList<PersonalizedItem> Parts { get; init; } = [];
    public IReadOnlyList<PersonalizedItem> FactBoxes { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Columns.Count == 0 && Groups.Count == 0 && Fields.Count == 0 && Parts.Count == 0 && FactBoxes.Count == 0;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads the stored JSON; unparsable JSON counts as empty (the page shows as in code).</summary>
    public static PagePersonalization FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try { return JsonSerializer.Deserialize<PagePersonalization>(json, Json) ?? Empty; }
        catch (JsonException) { return Empty; }
    }

    /// <summary>The profile's with the user's on top: for each list, the user's if present; otherwise the profile's.</summary>
    public static PagePersonalization Merge(PagePersonalization profile, PagePersonalization user) => new()
    {
        Columns = user.Columns.Count > 0 ? user.Columns : profile.Columns,
        Groups = user.Groups.Count > 0 ? user.Groups : profile.Groups,
        Fields = profile.Fields.Keys.Union(user.Fields.Keys)
            .ToDictionary(k => k, k => user.Fields.TryGetValue(k, out var mine) && mine.Count > 0 ? mine : profile.Fields.GetValueOrDefault(k) ?? []),
        Parts = user.Parts.Count > 0 ? user.Parts : profile.Parts,
        FactBoxes = user.FactBoxes.Count > 0 ? user.FactBoxes : profile.FactBoxes,
    };
}

/// <summary>A personalized item: the code item, its key, whether it is visible, whether it can be hidden, and its width or collapse state.</summary>
public sealed record Personalized<T>(T Item, string Key, bool Hidden, bool Locked, string? Width = null, bool? Collapsed = null);

/// <summary>
/// Applies a personalization over what the code declares: orders, hides and resizes. Keys that no longer exist are
/// ignored; an item the code added later goes after the item that precedes it in code. Locked items (the key, required
/// fields and anything marked <c>Locked()</c>) are never hidden.
/// </summary>
public static class PersonalizedLayout
{
    /// <summary>All of a list's columns (hidden ones too, so they can be shown), in personalized order.</summary>
    public static IReadOnlyList<Personalized<PageFieldLayout>> Columns(PageMetadata page, PagePersonalization personalization)
        => Order(page.Layout.Columns, c => page.Field(c.Property).Key, c => c.Hidden, c => IsLocked(page, c), personalization.Columns);

    /// <summary>All of a card's groups, in personalized order, with their default collapse state.</summary>
    public static IReadOnlyList<Personalized<PageGroupLayout>> Groups(PageMetadata page, PagePersonalization personalization)
        => Order(page.Layout.Groups, g => g.Caption, _ => false, _ => false, personalization.Groups);

    /// <summary>All of a group's fields, in personalized order.</summary>
    public static IReadOnlyList<Personalized<PageFieldLayout>> Fields(PageMetadata page, PageGroupLayout group, PagePersonalization personalization)
        => Order(group.Fields, f => page.Field(f.Property).Key, f => f.Hidden, f => IsLocked(page, f), personalization.Fields.GetValueOrDefault(group.Caption) ?? []);

    /// <summary>
    /// The visible groups, in order, each with only its visible fields and its personalized collapse state: what the card
    /// renders. A group left without visible fields is not rendered.
    /// </summary>
    public static IReadOnlyList<PageGroupLayout> VisibleGroups(PageMetadata page, PagePersonalization personalization)
        => [.. Groups(page, personalization).Where(g => !g.Hidden)
            .Select(g => g.Item with
            {
                Fields = [.. Fields(page, g.Item, personalization).Where(f => !f.Hidden).Select(f => f.Item)],
                Collapsed = g.Collapsed ?? g.Item.Collapsed,
            })
            .Where(g => g.Fields.Count > 0 || page.Layout.Groups.Single(o => o.Caption == g.Caption).Fields.Count == 0)];

    /// <summary>Subpages or FactBoxes (by their page name), in order and without the hidden ones.</summary>
    public static IReadOnlyList<T> Parts<T>(IReadOnlyList<T> parts, Func<T, string> key, IReadOnlyList<PersonalizedItem> saved)
        => [.. Order(parts, key, _ => false, _ => false, saved).Where(p => !p.Hidden).Select(p => p.Item)];

    /// <summary>The key, required fields and anything marked <c>Locked()</c> cannot be hidden.</summary>
    public static bool IsLocked(PageMetadata page, PageFieldLayout item)
    {
        if (item.Locked) return true;
        if (item.IsVariable) return false;
        var field = page.Table.FindField(item.Property);
        // "Required" means marked [Required], not any NOT NULL column (a decimal is one).
        return field is not null && (field.IsKey || field.Property.IsDefined(typeof(RequiredAttribute), true));
    }

    /// <summary>Orders <paramref name="items"/> by what was saved and applies the personalization.</summary>
    public static IReadOnlyList<Personalized<T>> Order<T>(IReadOnlyList<T> items, Func<T, string> key, Func<T, bool> hiddenByDefault, Func<T, bool> locked, IReadOnlyList<PersonalizedItem> saved)
    {
        var byKey = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items) byKey.TryAdd(key(item), item);
        var settings = new Dictionary<string, PersonalizedItem>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var setting in saved)
        {
            if (!byKey.ContainsKey(setting.Key) || !settings.TryAdd(setting.Key, setting)) continue;
            order.Add(setting.Key);
        }
        // Items the code added after saving go after the item that precedes them in code.
        string? previous = null;
        foreach (var item in items)
        {
            var k = key(item);
            if (!order.Contains(k))
                order.Insert(previous is null ? 0 : order.IndexOf(previous) + 1, k);
            previous = k;
        }
        return [.. order.Select(k =>
        {
            var item = byKey[k];
            var isLocked = locked(item);
            var hidden = settings.TryGetValue(k, out var s) ? s.Hidden : hiddenByDefault(item);
            return new Personalized<T>(item, k, hidden && !isLocked, isLocked, s?.Width, s?.Collapsed);
        })];
    }
}

/// <summary>The keys of the system FactBoxes (attachments, preview and change log) in <see cref="PagePersonalization.FactBoxes"/>.</summary>
public static class FactBoxKeys
{
    public const string Attachments = "attachments";
    public const string Preview = "preview";
    public const string ChangeLog = "change-log";
}
