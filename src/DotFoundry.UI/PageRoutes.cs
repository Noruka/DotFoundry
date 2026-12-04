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
/// Direcciones legibles de las páginas (Shiruka, 10/10/2026): cada página se abre navegando a su propia URL, para que el
/// botón atrás del navegador vuelva a la anterior y un enlace se pueda compartir o recargar. Una lista es
/// <c>/customers</c> (su caption en minúsculas y con guiones); la ficha de una fila es la lista más la clave del registro,
/// <c>/customers/C0001</c> (una clave compuesta, un tramo por campo); una fila nueva, <c>/customers/new</c>. Una ficha
/// que no es la ficha declarada de una lista usa su propio caption (<c>/customer-tabs/C0001</c>). Si dos páginas se
/// llamaran igual, las dos se distinguen por el nombre de su extensión delante (<c>/acme-customers/customers</c>). Los
/// filtros con los que se abre una lista van en la query con la sintaxis de filtros
/// (<c>?Status=Active&amp;CreditLimit=..5000</c>), y la ficha nueva abierta desde una subpágina recibe así el enlace.
/// Las direcciones antiguas (<c>/page/{tipo}</c>, <c>/page/{tipo}/{systemId}</c>) siguen funcionando: PageHost redirige.
/// Una página de configuración (<c>SetupPage</c>) no lleva clave ni «new»: <c>/crm-setup</c> es su única fila.
/// Todo va bajo el prefijo del entorno (<c>/default/production/customers</c>, ver <see cref="EnvironmentAddress"/>): las
/// direcciones que devuelve esta clase son relativas a la base de la aplicación (<c>customers/C0001</c>, sin barra
/// inicial), que es ese prefijo; el inicio del entorno es <see cref="Home"/>.
/// </summary>
public static class PageRoutes
{
    public const string New = "new";

    /// <summary>El inicio del entorno (su Role Center), relativo a la base.</summary>
    public const string Home = "./";

    /// <summary>Prefijo de las direcciones antiguas, por el nombre completo del tipo de la página.</summary>
    public const string LegacyPrefix = "/page/";

    /// <summary>
    /// Las direcciones de las pantallas de sistema hechas a mano, que desde el 15/10/2026 son páginas normales: un enlace
    /// guardado (<c>/system/users</c>, <c>/admin</c>) lleva a la página que las sustituye.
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
        // Centro de administración (26/11/2026): lo que vivía en el entorno con otro nombre.
        ["platform-customers"] = typeof(Runtime.Platform.PlatformCustomerList),
        ["platform-background-jobs"] = typeof(Runtime.Platform.PlatformBackgroundJobList),
        ["my-settings"] = typeof(Security.Platform.UserSettingsCard),
        // Cola de trabajos (03/12/2026): la vista de Hangfire del entorno es ahora la cola con sus entradas.
        ["background-jobs"] = typeof(Runtime.JobQueue.JobQueueEntryList),
    };

    /// <summary>La dirección nueva de una pantalla de sistema antigua, o null si <paramref name="path"/> no es una de ellas.</summary>
    public static string? MovedTo(MetadataModel model, string? path)
        => path is not null && Moved.TryGetValue(path.Trim('/'), out var type) && model.Pages.FirstOrDefault(p => p.ClrType == type) is { } page
            && For(model, page) is var moved && !string.Equals(moved, path.Trim('/'), StringComparison.OrdinalIgnoreCase)
            ? moved
            : null;

    // ---- Direcciones ----

    /// <summary>
    /// Prefijo de la petición de un informe (13/11/2026): <c>reports/{nombre}</c>. Lo sirve <c>Pages/ReportRequestPage</c>, una
    /// ruta más concreta que la comodín de las páginas, así que una lista llamada «Reports» no puede tener fichas debajo.
    /// </summary>
    public const string ReportsPrefix = "reports";

    /// <summary>La petición de un informe, relativa a la base del entorno.</summary>
    public static string ForReport(Metadata.ReportMetadata report) => $"{ReportsPrefix}/{report.Name}";

    /// <summary>La petición de un informe para una fila del primer nivel (la ficha desde la que se abre): se puede compartir.</summary>
    public static string ForReport(Metadata.ReportMetadata report, Guid record) => $"{ForReport(report)}?record={record}";

    /// <summary>La dirección de una lista, o de una ficha nueva si es una ficha.</summary>
    public static string For(MetadataModel model, PageMetadata page) => page.Kind == PageKind.Card && !page.Table.IsSetup ? $"{Slug(model, page)}/{New}" : Slug(model, page);

    /// <summary>La dirección de una lista abierta con filtros (un indicador del inicio); sin filtros, la de la lista.</summary>
    public static string For(MetadataModel model, PageMetadata page, IReadOnlyList<ListFilter>? filters)
        => filters is { Count: > 0 } ? QueryHelpers.AddQueryString(For(model, page), FilterQuery(page.Table, filters)) : For(model, page);

    /// <summary>La ficha de una fila: la lista (o la ficha) y la clave del registro, un tramo por campo de la clave.</summary>
    public static string For(MetadataModel model, PageMetadata page, TableEntity entity)
        => page.Table.IsSetup ? Slug(model, page) : $"{Slug(model, page)}/{string.Join('/', KeySegments(page.Table, entity))}";

    /// <summary>Una ficha por su SystemId (cuando no se tiene la fila cargada); PageHost la redirige a su clave legible.</summary>
    public static string For(MetadataModel model, PageMetadata page, Guid systemId) => $"{Slug(model, page)}/{systemId}";

    /// <summary>La ficha de la fila con esa clave: el valor de su clave de un campo, o su SystemId (PageHost lo redirige a la legible).</summary>
    public static string ForKey(MetadataModel model, PageMetadata page, object key)
        => key is Guid id ? For(model, page, id) : $"{Slug(model, page)}/{Uri.EscapeDataString(KeyText(key))}";

    /// <summary>Los tramos de la clave de una fila: los campos de la clave primaria sin la empresa, o el SystemId si la tabla no tiene clave propia.</summary>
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

    /// <summary>Los valores de una ficha nueva (<c>ActionContext.OpenNew</c>) como filtros de igualdad, que la ficha nueva hereda.</summary>
    public static IReadOnlyList<ListFilter> Defaults(TableMetadata table, IReadOnlyDictionary<string, object?> values)
        => [.. values.Where(v => v.Value is not null && table.FindField(v.Key) is not null).Select(v => new ListFilter(table.Field(v.Key).Key, ListOperator.Equals, v.Value))];

    // ---- Nombres en la dirección ----

    /// <summary>
    /// El tramo de la dirección de una página: su caption como slug. La ficha declarada de una lista comparte el slug de
    /// la lista (la ficha es «la fila de esa lista»). Si otra página de otra extensión da el mismo slug, el de las dos se
    /// precede con el de su extensión.
    /// </summary>
    public static string Slug(MetadataModel model, PageMetadata page)
    {
        var own = OwnSlug(model, page);
        // Las páginas API no tienen dirección en la aplicación: no cuentan.
        var collides = model.Pages.Any(other => other.Kind != PageKind.Api && other.Extension.Id != page.Extension.Id && OwnSlug(model, other) == own);
        return collides ? $"{Slugify(page.Extension.Name)}/{own}" : own;
    }

    private static string OwnSlug(MetadataModel model, PageMetadata page)
    {
        if (page.Kind == PageKind.Card && ListFor(model, page) is { } list && list.Layout.CardPageType == page.ClrType)
            return Slugify(list.SourceCaption);
        return Slugify(page.SourceCaption);
    }

    /// <summary>Minúsculas, sin acentos, solo letras y números separados por guiones («Customers (scroll)» → «customers-scroll»).</summary>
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

    // ---- Resolución ----

    /// <summary>Qué página y qué fila nombra una ruta: la lista, su ficha con la clave (o «new»), o nada.</summary>
    public sealed record Match(PageMetadata Page, IReadOnlyList<string> Key)
    {
        public bool IsNew => Key.Count == 1 && Key[0] == New;
        public bool IsRecord => Key.Count > 0 && !IsNew;
    }

    /// <summary>
    /// Resuelve una ruta (sin query) contra el modelo: el slug más largo que coincide (uno o dos tramos) nombra la lista o la
    /// ficha; lo que queda es la clave. Con tramos de clave tras una lista se abre su ficha.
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
            // Una lista (o un diagrama, calendario, kanban, Gantt, diario o asistente) y su ficha declarada comparten el slug: sin clave es la lista; con clave, la ficha.
            // Si una subpágina se llama como una lista (los «Roles» de la ficha del usuario y la lista de roles), gana la lista.
            var list = model.Pages
                .Where(p => p.Kind is PageKind.List or PageKind.ListPart or PageKind.Diagram or PageKind.Calendar or PageKind.Kanban or PageKind.Gantt or PageKind.Worksheet or PageKind.Wizard && Slug(model, p) == slug)
                .OrderBy(p => p.Kind == PageKind.ListPart)
                .FirstOrDefault();
            if (list is not null)
            {
                if (rest.Length == 0) return new Match(list, []);
                if (CardFor(model, list) is { } card) return new Match(card, rest);
                return null;
            }
            var page = model.Pages.FirstOrDefault(p => p.Kind == PageKind.Card && Slug(model, p) == slug);
            // Una página de configuración no lleva clave: su dirección es la de su única fila (clave vacía).
            if (page is not null && page.Table.IsSetup && rest.Length == 0)
                return new Match(page, [string.Empty]);
            if (page is not null && rest.Length > 0)
                return new Match(page, rest);
        }
        return null;
    }

    /// <summary>Los filtros de igualdad con la clave de una fila, para encontrarla por su dirección; null si la clave no encaja con la tabla.</summary>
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

    // ---- Filtros en la query ----

    /// <summary>Un filtro por campo en la query, con la sintaxis de filtros cuando el filtro cabe en ella.</summary>
    public static Dictionary<string, string?> FilterQuery(TableMetadata table, IReadOnlyList<ListFilter> filters)
    {
        // Igual para todos: fechas, números y captions de enumerados sin el idioma ni la región de quien la escribe.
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
            // Un filtro con la sintaxis de filtros viaja tal cual (con sus fechas relativas sin resolver).
            if (filter.Operator == ListOperator.Matches)
            {
                query[filter.Property] = filter.Value?.ToString();
                continue;
            }
            var text = ListFilterSyntax.Format(field, GridRequests.ToCondition(filter));
            // Lo que la sintaxis no sabe expresar (un periodo relativo) viaja en bruto: operador y valores.
            if (ListFilterSyntax.Parse(field, text, out _) is not { } back || !ListFilterSyntax.Same(back, filter))
                text = $"~{filter.Operator}:{KeyText(filter.Value)}:{KeyText(filter.ValueEnd)}";
            query[filter.Property] = text;
        }
        return query;
    }

    /// <summary>
    /// Los filtros de la dirección que la página admite (03/12/2026, auditoría S-06): los campos que muestra (columnas,
    /// grupos, campos del panel de filtros y filtros de totales), la clave y las relaciones (los enlaces de la propia
    /// aplicación filtran por ellas). Un filtro por un campo oculto permitiría adivinar su valor fila a fila, así que se ignora.
    /// </summary>
    public static IReadOnlyList<ListFilter> FiltersFrom(PageMetadata page, string uri)
    {
        var allowed = FilterableKeys(page);
        return [.. FiltersFrom(page.Table, uri).Where(f => allowed.Contains(f.Property) || allowed.Contains(f.Property.Split('/')[0]))];
    }

    /// <summary>Las claves de los campos por los que la dirección de la página puede filtrar.</summary>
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

    /// <summary>Los filtros que llegan en la query de una dirección; las claves que no son campos de la tabla se ignoran.</summary>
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
            // Una clave de un campo JSON (?Values/department=SALES): el filtro sobre su texto, tal cual.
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

    /// <summary>Si el nombre es una ruta válida de un campo JSON (<c>Campo/clave</c>).</summary>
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

    /// <summary>Los filtros fijos de una lista (<c>SourceTableView</c>) como filtros de consulta.</summary>
    public static IReadOnlyList<ListFilter> TableView(PageMetadata page)
        => [.. page.Layout.TableView.Select(f => ListFilter.Of(page.Table.Field(f.Property).Key, (string)f.Value!))];

    // ---- Lista y ficha ----

    /// <summary>La lista desde la que se abre una ficha: la que la declara como su ficha o, si no, la primera de su tabla.</summary>
    public static PageMetadata? ListFor(MetadataModel model, PageMetadata card)
        => model.Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Layout.CardPageType == card.ClrType)
           ?? model.Pages.FirstOrDefault(p => p.Kind == PageKind.List && p.Table == card.Table);

    /// <summary>La ficha a la que abre una lista: la declarada o, si no, la primera ficha de su tabla.</summary>
    public static PageMetadata? CardFor(MetadataModel model, PageMetadata list)
        => (list.Layout.CardPageType is { } type ? model.Pages.FirstOrDefault(p => p.ClrType == type) : null)
           ?? model.Pages.FirstOrDefault(p => p.Kind == PageKind.Card && p.Table == list.Table);
}
