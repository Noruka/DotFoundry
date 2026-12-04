using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Personalization;

/// <summary>De quién es una personalización: de un usuario o de un perfil (la base de todos sus usuarios).</summary>
public enum PersonalizationScope
{
    User,
    Profile,
}

/// <summary>
/// La personalización de una página para un usuario o un perfil (13/11/2026). <see cref="Content"/> es JSON
/// (<see cref="PagePersonalization"/>) con claves estables: una clave que ya no existe se ignora y un campo nuevo aparece en
/// su sitio del código, así que actualizar una extensión nunca rompe una personalización.
/// </summary>
[Table("page_personalization", DataPerCompany = false), Caption("Page Personalization"), NoChangeLog]
public class PagePersonalizationEntry : TableEntity
{
    [Key]
    [Field("scope"), Caption("Scope")]
    public PersonalizationScope Scope { get; set; }

    /// <summary>El id del usuario o el código del perfil.</summary>
    [Key, MaxLength(50), Field("owner"), Caption("Owner")]
    public string Owner { get; set; } = string.Empty;

    /// <summary>El nombre de la página (el de su tipo).</summary>
    [Key, MaxLength(300), Field("page"), Caption("Page")]
    public string Page { get; set; } = string.Empty;

    [Field("content"), Caption("Content")]
    public string Content { get; set; } = "{}";
}

/// <summary>Cómo quedó un elemento al personalizar: su clave, si está oculto y, en una columna, su ancho; en un grupo, si empieza plegado.</summary>
public sealed record PersonalizedItem(string Key, bool Hidden = false, string? Width = null, bool? Collapsed = null);

/// <summary>
/// Lo personalizado de una página. Cada lista guarda el orden y lo que cambió de sus elementos: las columnas de una lista
/// (por <see cref="FieldMetadata.Key"/>), los grupos de una ficha (por su caption del código) y los campos de cada grupo,
/// y las subpáginas y FactBoxes (por el nombre de su página). Una lista vacía es «como en el código».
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

    /// <summary>Lee el JSON guardado; uno que no se entiende cuenta como vacío (la página sale como en el código).</summary>
    public static PagePersonalization FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try { return JsonSerializer.Deserialize<PagePersonalization>(json, Json) ?? Empty; }
        catch (JsonException) { return Empty; }
    }

    /// <summary>La del perfil con la del usuario encima: en cada lista, la del usuario si la tiene; si no, la del perfil.</summary>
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

/// <summary>Un elemento ya personalizado: el del código, su clave, si se ve, si se puede ocultar y su ancho o plegado.</summary>
public sealed record Personalized<T>(T Item, string Key, bool Hidden, bool Locked, string? Width = null, bool? Collapsed = null);

/// <summary>
/// Aplica una personalización sobre lo que declara el código: ordena, oculta y ensancha. Las claves que ya no existen se
/// ignoran; un elemento que el código añadió después se coloca detrás del que le precede en el código. Lo bloqueado (la
/// clave, los campos obligatorios y lo marcado <c>Locked()</c>) no se oculta nunca.
/// </summary>
public static class PersonalizedLayout
{
    /// <summary>Las columnas de una lista, todas (también las ocultas, para poder mostrarlas), en el orden personalizado.</summary>
    public static IReadOnlyList<Personalized<PageFieldLayout>> Columns(PageMetadata page, PagePersonalization personalization)
        => Order(page.Layout.Columns, c => page.Field(c.Property).Key, c => c.Hidden, c => IsLocked(page, c), personalization.Columns);

    /// <summary>Los grupos de una ficha, todos, en el orden personalizado, con su plegado por defecto.</summary>
    public static IReadOnlyList<Personalized<PageGroupLayout>> Groups(PageMetadata page, PagePersonalization personalization)
        => Order(page.Layout.Groups, g => g.Caption, _ => false, _ => false, personalization.Groups);

    /// <summary>Los campos de un grupo, todos, en el orden personalizado.</summary>
    public static IReadOnlyList<Personalized<PageFieldLayout>> Fields(PageMetadata page, PageGroupLayout group, PagePersonalization personalization)
        => Order(group.Fields, f => page.Field(f.Property).Key, f => f.Hidden, f => IsLocked(page, f), personalization.Fields.GetValueOrDefault(group.Caption) ?? []);

    /// <summary>
    /// Los grupos que se ven, en su orden, cada uno con solo sus campos visibles y su plegado personalizado: lo que pinta la
    /// ficha. Un grupo que se queda sin campos visibles no se pinta.
    /// </summary>
    public static IReadOnlyList<PageGroupLayout> VisibleGroups(PageMetadata page, PagePersonalization personalization)
        => [.. Groups(page, personalization).Where(g => !g.Hidden)
            .Select(g => g.Item with
            {
                Fields = [.. Fields(page, g.Item, personalization).Where(f => !f.Hidden).Select(f => f.Item)],
                Collapsed = g.Collapsed ?? g.Item.Collapsed,
            })
            .Where(g => g.Fields.Count > 0 || page.Layout.Groups.Single(o => o.Caption == g.Caption).Fields.Count == 0)];

    /// <summary>Subpáginas o FactBoxes (por el nombre de su página), en su orden y sin los ocultos.</summary>
    public static IReadOnlyList<T> Parts<T>(IReadOnlyList<T> parts, Func<T, string> key, IReadOnlyList<PersonalizedItem> saved)
        => [.. Order(parts, key, _ => false, _ => false, saved).Where(p => !p.Hidden).Select(p => p.Item)];

    /// <summary>La clave, los campos obligatorios y lo marcado <c>Locked()</c> no se pueden ocultar.</summary>
    public static bool IsLocked(PageMetadata page, PageFieldLayout item)
    {
        if (item.Locked) return true;
        if (item.IsVariable) return false;
        var field = page.Table.FindField(item.Property);
        // «Obligatorio» es lo marcado [Required], no cualquier columna NOT NULL (un decimal lo es).
        return field is not null && (field.IsKey || field.Property.IsDefined(typeof(RequiredAttribute), true));
    }

    /// <summary>Ordena <paramref name="items"/> según lo guardado y les pone lo personalizado.</summary>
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
        // Lo que el código añadió después de guardar: detrás del que le precede en el código.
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

/// <summary>Las claves de los FactBoxes del sistema (adjuntos, visor y registro de cambios) en <see cref="PagePersonalization.FactBoxes"/>.</summary>
public static class FactBoxKeys
{
    public const string Attachments = "attachments";
    public const string Preview = "preview";
    public const string ChangeLog = "change-log";
}
