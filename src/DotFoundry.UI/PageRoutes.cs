using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;
using DotFoundry.UI.Services;

namespace DotFoundry.UI;

/// <summary>
/// Readable page addresses: each page opens by navigating to its own URL, so the browser's back button returns to the
/// previous one and a link can be shared or reloaded. A list is <c>/customers</c> (its caption, lowercase and
/// hyphenated); a row's card is the list plus the record key, <c>/customers/C0001</c> (one segment per field for a
/// composite key); a new row is <c>/customers/new</c>. A card that is not a list's declared card uses its own caption
/// (<c>/customer-tabs/C0001</c>). If two pages produce the same name, both are prefixed with their extension name
/// (<c>/acme-customers/customers</c>). The filters a list opens with go in the query using the filter syntax
/// (<c>?Status=Active&amp;CreditLimit=..5000</c>); a new card opened from a subpage receives its link the same way.
/// Legacy addresses (<c>/page/{type}</c>, <c>/page/{type}/{systemId}</c>) still work: PageHost redirects them.
/// A setup page (<c>SetupPage</c>) has no key and no "new": <c>/crm-setup</c> is its only row.
/// Everything lives under the environment prefix (<c>/default/production/customers</c>, see
/// <see cref="EnvironmentAddress"/>): the addresses this class returns are relative to the app base
/// (<c>customers/C0001</c>, no leading slash), which is that prefix; the environment home is <see cref="Home"/>.
/// </summary>
public static class PageRoutes
{
    public const string New = "new";

    /// <summary>The environment home (its Role Center), relative to the base.</summary>
    public const string Home = "./";

    /// <summary>Prefix of the legacy addresses, by the page type's full name.</summary>
    public const string LegacyPrefix = "/page/";

    /// <summary>
    /// Addresses of former hand-written system screens that are now regular pages: a saved link
    /// (<c>/system/users</c>, <c>/admin</c>) leads to the page that replaces them.
    /// </summary>
    private static readonly Dictionary<string, Type> Moved = new(StringComparer.OrdinalIgnoreCase)
    {
        ["system/extensions"] = typeof(Runtime.Platform.ExtensionPackageList),
        ["system/companies"] = typeof(Runtime.Platform.CompanyList),
        ["admin"] = typeof(Runtime.Platform.PlatformEnvironmentList),
        ["system/users"] = typeof(Security.Platform.PlatformUserList),
        ["system/roles"] = typeof(Security.Platform.PlatformRoleList),
        ["system/permission-sets"] = typeof(Security.Platform.PlatformPermissionSetList),
        ["system/clients"] = typeof(Security.Platform.PlatformApiClientList),
        ["platform-customers"] = typeof(Runtime.Platform.PlatformCustomerList),
        ["platform-background-jobs"] = typeof(Runtime.Platform.PlatformBackgroundJobList),
        ["my-settings"] = typeof(Security.Platform.UserSettingsCard),
        ["background-jobs"] = typeof(Runtime.JobQueue.JobQueueEntryList),
    };

    /// <summary>The new address of a legacy system screen, or null if <paramref name="path"/> is not one.</summary>
    public static string? MovedTo(MetadataModel model, string? path)
        => path is not null && Moved.TryGetValue(path.Trim('/'), out var type) && model.Pages.FirstOrDefault(p => p.ClrType == type) is { } page
            && For(model, page) is var moved && !string.Equals(moved, path.Trim('/'), StringComparison.OrdinalIgnoreCase)
            ? moved
            : null;

    // ---- Addresses ----

    /// <summary>
    /// Prefix of a report request: <c>reports/{name}</c>. Served by <c>Pages/ReportRequestPage</c>, a route more
    /// specific than the pages' catch-all, so a list named "Reports" cannot have cards under it.
    /// </summary>
    public const string ReportsPrefix = "reports";

    /// <summary>A report request, relative to the environment base.</summary>
    public static string ForReport(Metadata.ReportMetadata report) => $"{ReportsPrefix}/{report.Name}";

    /// <summary>A report request for a top-level row (the card it is opened from); shareable.</summary>
    public static string ForReport(Metadata.ReportMetadata report, Guid record) => $"{ForReport(report)}?record={record}";

    /// <summary>The address of a list, or of a new record if the page is a card.</summary>
    public static string For(MetadataModel model, PageMetadata page) => page.Kind == PageKind.Card && !page.Table.IsSetup ? $"{Slug(model, page)}/{New}" : Slug(model, page);

    /// <summary>The address of a list opened with filters (e.g. a home tile); without filters, the list's.</summary>
    public static string For(MetadataModel model, PageMetadata page, IReadOnlyList<ListFilter>? filters)
        => filters is { Count: > 0 } ? QueryHelpers.AddQueryString(For(model, page), FilterQuery(page.Table, filters)) : For(model, page);

    /// <summary>
    /// A row's card: the list (or card) slug plus the record key, one segment per key field. <paramref name="list"/> is the
    /// list it is opened from (<see cref="ListAt"/>), when several share the card; without it, the card's own list.
    /// </summary>
    public static string For(MetadataModel model, PageMetadata page, TableEntity entity, PageMetadata? list = null)
        => page.Table.IsSetup ? Slug(model, page) : $"{Slug(model, list ?? page)}/{string.Join('/', KeySegments(page.Table, entity))}";

    /// <summary>A card by SystemId (when the row is not loaded); PageHost redirects it to its readable key.</summary>
    public static string For(MetadataModel model, PageMetadata page, Guid systemId, PageMetadata? list = null) => $"{Slug(model, list ?? page)}/{systemId}";

    /// <summary>
    /// The card of the row with that key: a single-field key value, or a SystemId (PageHost redirects it).
    /// </summary>
    public static string ForKey(MetadataModel model, PageMetadata page, object key, PageMetadata? list = null)
        => key is Guid id ? For(model, page, id, list) : $"{Slug(model, list ?? page)}/{Uri.EscapeDataString(KeyText(key))}";

    /// <summary>A new card, with the values it inherits as filters in the query.</summary>
    public static string ForNew(MetadataModel model, PageMetadata card, IReadOnlyList<ListFilter>? defaults, PageMetadata? list = null)
    {
        if (list is null || card.Table.IsSetup) return For(model, card, defaults);
        var address = $"{Slug(model, list)}/{New}";
        return defaults is { Count: > 0 } ? QueryHelpers.AddQueryString(address, FilterQuery(card.Table, defaults)) : address;
    }

    /// <summary>
    /// A row's key segments: the primary key fields without the company, or SystemId if the table has no own key.
    /// </summary>
    public static IReadOnlyList<string> KeySegments(TableMetadata table, TableEntity entity)
    {
        var key = table.BusinessKey.ToList();
        if (key.Count == 0)
            return [entity.SystemId.ToString()];
        return [.. key.Select(k => Uri.EscapeDataString(KeyText(k.GetValue(entity))))];
    }

    private static string KeyText(object? value) => value switch
    {
        null => string.Empty,
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>
    /// A new card's values (<c>ActionContext.OpenNew</c>) as equality filters, which the new card inherits.
    /// </summary>
    public static IReadOnlyList<ListFilter> Defaults(TableMetadata table, IReadOnlyDictionary<string, object?> values)
        => [.. values.Where(v => v.Value is not null && table.FindField(v.Key) is not null).Select(v => new ListFilter(table.Field(v.Key).Key, ListOperator.Equals, v.Value))];

    // ---- Names in the address ----

    /// <summary>
    /// A page's address segment: its caption as a slug. A list's declared card shares the list's slug (the card is
    /// "a row of that list"). If a page from another extension yields the same slug, both are prefixed with their
    /// extension's slug.
    /// </summary>
    public static string Slug(MetadataModel model, PageMetadata page)
    {
        var own = OwnSlug(model, page);
        // API pages have no address in the app, so they do not collide.
        var collides = model.Pages.Any(other => other.Kind != PageKind.Api && other.Extension.Id != page.Extension.Id && OwnSlug(model, other) == own);
        return collides ? $"{Slugify(page.Extension.Name)}/{own}" : own;
    }

    private static string OwnSlug(MetadataModel model, PageMetadata page)
    {
        if (page.Kind == PageKind.Card && ListFor(model, page) is { } list && list.Layout.CardPageType == page.ClrType)
            return Slugify(list.SourceCaption);
        return Slugify(page.SourceCaption);
    }

    /// <summary>
    /// Lowercase, no accents, only letters and digits separated by hyphens ("Customers (scroll)" →
    /// "customers-scroll").
    /// </summary>
    public static string Slugify(string text)
    {
        var builder = new StringBuilder(text.Length);
        var dash = false;
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
                dash = false;
            }
            else if (!dash && builder.Length > 0)
            {
                builder.Append('-');
                dash = true;
            }
        }
        return builder.ToString().TrimEnd('-');
    }

    // ---- Resolution ----

    /// <summary>The page and row a route names: the list, its card with a key (or "new"), or nothing.</summary>
    public sealed record Match(PageMetadata Page, IReadOnlyList<string> Key)
    {
        public bool IsNew => Key.Count == 1 && Key[0] == New;
        public bool IsRecord => Key.Count > 0 && !IsNew;

        /// <summary>The list the address names, when <see cref="Page"/> is its card.</summary>
        public PageMetadata? List { get; init; }
    }

    /// <summary>
    /// Resolves a route (without query) against the model: the longest matching slug (one or two segments) names the
    /// list or card; the rest is the key. Key segments after a list open its card.
    /// </summary>
    public static Match? Resolve(MetadataModel model, string path)
    {
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (segments.Length == 0) return null;
        foreach (var take in new[] { 2, 1 })
        {
            if (segments.Length < take) continue;
            var slug = string.Join('/', segments.Take(take));
            var rest = segments.Skip(take).ToArray();
            // A list (or diagram, calendar, kanban, Gantt, worksheet or wizard) shares its slug with its declared card:
            // without a key it is the list, with a key the card. If a subpage has the same name as a list (the "Roles"
            // of the user card and the roles list), the list wins.
            var list = model.Pages
                .Where(p => p.Kind is PageKind.List or PageKind.ListPart or PageKind.Diagram or PageKind.Calendar or PageKind.Kanban or PageKind.Gantt or PageKind.Worksheet or PageKind.Wizard && Slug(model, p) == slug)
                .OrderBy(p => p.Kind == PageKind.ListPart)
                .FirstOrDefault();
            if (list is not null)
            {
                if (rest.Length == 0) return new Match(list, []);
                if (CardFor(model, list) is { } card) return new Match(card, rest) { List = list };
                return null;
            }
            var page = model.Pages.FirstOrDefault(p => p.Kind == PageKind.Card && Slug(model, p) == slug);
            // A setup page has no key: its address is that of its only row (empty key).
            if (page is not null && page.Table.IsSetup && rest.Length == 0)
                return new Match(page, [string.Empty]);
            if (page is not null && rest.Length > 0)
                return new Match(page, rest);
        }
        return null;
    }

    /// <summary>
    /// Equality filters for a row's key, to find it by its address; null if the key does not fit the table.
    /// </summary>
    public static IReadOnlyList<ListFilter>? KeyFilters(TableMetadata table, IReadOnlyList<string> key)
    {
        var fields = table.BusinessKey.ToList();
        if (fields.Count == 0 || key.Count != fields.Count)
            return null;
        try
        {
            return [.. fields.Select((f, i) => new ListFilter(f.Key, ListOperator.Equals, TableQuery.Convert(key[i], FieldDisplay.Underlying(f), f.Enum)))];
        }
        catch (Exception ex) when (ex is ListQueryException or FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    // ---- Filters in the query ----

    /// <summary>
    /// One query parameter per field, using the filter syntax when the filter can be expressed in it.
    /// </summary>
    public static Dictionary<string, string?> FilterQuery(TableMetadata table, IReadOnlyList<ListFilter> filters)
    {
        // Culture-neutral: dates, numbers and enum captions do not depend on the writer's language or region.
        using var neutral = Globalization.Translations.Neutral();
        var query = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var filter in filters)
        {
            var field = table.FindField(filter.Property);
            if (field is null && filter.Operator == ListOperator.Matches && IsJsonPath(table, filter.Property))
            {
                query[filter.Property] = filter.Value?.ToString();
                continue;
            }
            if (field is null) continue;
            // A filter-syntax filter travels as is (with its relative dates unresolved).
            if (filter.Operator == ListOperator.Matches)
            {
                query[filter.Property] = filter.Value?.ToString();
                continue;
            }
            var text = ListFilterSyntax.Format(field, GridRequests.ToCondition(filter));
            // What the syntax cannot express (a relative period) travels raw: operator and values.
            if (ListFilterSyntax.Parse(field, text, out _) is not { } back || !ListFilterSyntax.Same(back, filter))
                text = $"~{filter.Operator}:{KeyText(filter.Value)}:{KeyText(filter.ValueEnd)}";
            query[filter.Property] = text;
        }
        return query;
    }

    /// <summary>
    /// The address filters the page accepts: the fields it shows (columns, groups, filter pane fields and totals
    /// filters), the key and the relations (the app's own links filter by them). A filter on a hidden field would let
    /// a user guess its value row by row, so it is ignored.
    /// </summary>
    public static IReadOnlyList<ListFilter> FiltersFrom(PageMetadata page, string uri)
    {
        var allowed = FilterableKeys(page);
        return [.. FiltersFrom(page.Table, uri).Where(f => allowed.Contains(f.Property) || allowed.Contains(f.Property.Split('/')[0]))];
    }

    /// <summary>The keys of the fields the page's address can filter by.</summary>
    public static HashSet<string> FilterableKeys(PageMetadata page)
    {
        var table = page.Table;
        var layouts = page.Layout.Columns.Concat(page.Layout.FilterFields).Concat(page.Layout.Groups.SelectMany(g => g.Fields));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layout in layouts)
            if (table.FindField(layout.Property) is { } field) keys.Add(field.Key);
        foreach (var field in table.PrimaryKey.Concat(table.Relations).Concat(table.FlowFilterFields))
            keys.Add(field.Key);
        return keys;
    }

    /// <summary>The filters in an address's query; keys that are not fields of the table are ignored.</summary>
    public static IReadOnlyList<ListFilter> FiltersFrom(TableMetadata table, string uri)
    {
        var at = uri.IndexOf('?');
        if (at < 0) return [];
        using var neutral = Globalization.Translations.Neutral();
        var filters = new List<ListFilter>();
        foreach (var (name, values) in QueryHelpers.ParseQuery(uri[at..]))
        {
            var field = table.FindField(name);
            var text = values.ToString();
            // A JSON field key (?Values/department=SALES): a filter on its text, as is.
            if (field is null && text.Length > 0 && IsJsonPath(table, name))
            {
                filters.Add(ListFilter.Of(name, text));
                continue;
            }
            if (field is null || text.Length == 0) continue;
            if (text.StartsWith('~'))
            {
                var parts = text[1..].Split(':', 3);
                if (parts.Length == 3 && Enum.TryParse<ListOperator>(parts[0], out var op))
                    filters.Add(new ListFilter(field.Key, op, Raw(field, parts[1]), Raw(field, parts[2])));
                continue;
            }
            if (ListFilterSyntax.Parse(field, text, out _) is { } filter)
                filters.Add(filter);
        }
        return filters;
    }

    /// <summary>Whether the name is a valid JSON field path (<c>Field/key</c>).</summary>
    private static bool IsJsonPath(TableMetadata table, string name)
    {
        try { return TableQuery.JsonPath(table, name) is not null; }
        catch (ListQueryException) { return false; }
    }

    private static object? Raw(FieldMetadata field, string text)
    {
        if (text.Length == 0) return null;
        try { return TableQuery.Convert(text, FieldDisplay.Underlying(field), field.Enum); }
        catch (Exception ex) when (ex is ListQueryException or FormatException or InvalidCastException or OverflowException or ArgumentException) { return text; }
    }

    /// <summary>A list's fixed filters (<c>SourceTableView</c>) as query filters.</summary>
    public static IReadOnlyList<ListFilter> TableView(PageMetadata page)
        => [.. page.Layout.TableView.Select(f => ListFilter.Of(page.Table.Field(f.Property).Key, (string)f.Value!))];

    // ---- List and card ----

    /// <summary>
    /// The list a card opens from when nothing else says it: the one declaring it as its card or, failing that, the first
    /// on its table. Of several, one that shows every row goes before one that opens filtered (<c>IOnOpenPage</c> or a
    /// fixed table view), which may not contain the row.
    /// </summary>
    public static PageMetadata? ListFor(MetadataModel model, PageMetadata card)
        => First(model.Pages.Where(p => p.Kind == PageKind.List && p.Layout.CardPageType == card.ClrType))
           ?? First(model.Pages.Where(p => p.Kind == PageKind.List && p.Table == card.Table));

    private static PageMetadata? First(IEnumerable<PageMetadata> lists)
        => lists.OrderBy(p => typeof(IOnOpenPage).IsAssignableFrom(p.ClrType) || p.Layout.TableView.Count > 0).FirstOrDefault();

    /// <summary>
    /// The list <paramref name="path"/> is on (itself, or a card opened under it) if it declares <paramref name="card"/> as
    /// its card; null otherwise. Several lists can share a card: a record stays under the one it was opened from.
    /// </summary>
    public static PageMetadata? ListAt(MetadataModel model, string path, PageMetadata card)
        => Resolve(model, path) is { } match && (match.List ?? match.Page) is { Kind: PageKind.List } list && list.Layout.CardPageType == card.ClrType
            ? list
            : null;

    /// <summary>The card a list opens: the declared one or, failing that, the first card on its table.</summary>
    public static PageMetadata? CardFor(MetadataModel model, PageMetadata list)
        => (list.Layout.CardPageType is { } type ? model.Pages.FirstOrDefault(p => p.ClrType == type) : null)
           ?? model.Pages.FirstOrDefault(p => p.Kind == PageKind.Card && p.Table == list.Table);
}
