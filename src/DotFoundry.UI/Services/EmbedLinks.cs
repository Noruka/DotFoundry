using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// Lo que lleva firmado un enlace incrustado: entorno (base de datos), empresa, página, registro o filtros, el cliente de la
/// API que lo pidió con sus roles, y hasta cuándo vale (la caducidad la pone el protector de tiempo limitado).
/// </summary>
public sealed record EmbedTicket(string Environment, string? Company, string Page, Guid? Record, IReadOnlyDictionary<string, string> Filters, string ClientId, IReadOnlyList<string> Roles);

/// <summary>
/// <see cref="IEmbedLinks"/> con Data Protection (13/11/2026): el token es el <see cref="EmbedTicket"/> en JSON, cifrado y
/// firmado con un protector de tiempo limitado propio, así que no se puede leer, cambiar ni alargar. Las claves son las de
/// la aplicación (<c>DOTFOUNDRY_KEYS_PATH</c>): un enlace vale en cualquier réplica y deja de valer si se rotan.
/// </summary>
public sealed class EmbedLinks(IDataProtectionProvider protection, EnvironmentAccessor session, ICurrentUser user, IMetadataModelProvider models, IHttpContextAccessor http) : IEmbedLinks
{
    private const string Purpose = "DotFoundry.Embed.v1";

    /// <summary>Los orígenes que pueden incrustar las páginas (<c>DotFoundry:Embedding:AllowedOrigins</c>), para <c>frame-ancestors</c>.</summary>
    public static IReadOnlyList<string> AllowedOrigins(IConfiguration configuration)
        => configuration.GetSection("DotFoundry:Embedding:AllowedOrigins").Get<string[]>() ?? [];

    /// <summary>El tramo de la dirección de una página incrustada: <c>embed/{slug del caption}</c>, relativa a la base del entorno.</summary>
    public static string For(PageMetadata page) => $"embed/{PageRoutes.Slugify(page.SourceCaption)}";

    /// <summary>La página incrustable de un slug, o null.</summary>
    public static PageMetadata? Find(MetadataModel model, string slug)
        => model.Pages.FirstOrDefault(p => p.IsEmbeddable && string.Equals(PageRoutes.Slugify(p.SourceCaption), slug, StringComparison.OrdinalIgnoreCase));

    public string Create<TPage>(TableEntity record, TimeSpan? lifetime = null) where TPage : PageDefinition
    {
        ArgumentNullException.ThrowIfNull(record);
        var page = Page(typeof(TPage));
        if (page.Kind != PageKind.Card)
            throw new PlatformException(T("The page {0} shows filtered rows; create its link with filters.", page.Caption));
        if (!page.Table.ClrType.IsInstanceOfType(record))
            throw new PlatformException(T("The record is not a row of {0}.", page.Table.Caption));
        return Link(page, record.SystemId, new Dictionary<string, string>(), lifetime);
    }

    public string Create<TPage>(IReadOnlyDictionary<string, string> filters, TimeSpan? lifetime = null) where TPage : PageDefinition
    {
        ArgumentNullException.ThrowIfNull(filters);
        var page = Page(typeof(TPage));
        if (page.Kind != PageKind.Diagram)
            throw new PlatformException(T("The page {0} shows one record; create its link with the record.", page.Caption));
        foreach (var name in filters.Keys)
            if (page.Table.Fields.All(f => f.Property.Name != name))
                throw new PlatformException(T("{0} has no field {1}.", page.Table.Caption, name));
        return Link(page, null, filters, lifetime);
    }

    /// <summary>Lee un token: el ticket si es auténtico, no ha caducado y es de este entorno; si no, null.</summary>
    public EmbedTicket? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var json = Protector().Unprotect(token);
            var ticket = JsonSerializer.Deserialize<EmbedTicket>(json);
            return ticket is not null && ticket.Environment == session.Current.DatabaseName ? ticket : null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Los filtros del ticket como filtros de la lista, por la clave de cada campo.</summary>
    public static IReadOnlyList<ListFilter> Filters(PageMetadata page, EmbedTicket ticket)
        => [.. ticket.Filters.Select(f => ListFilter.Of(page.Table.Fields.First(x => x.Property.Name == f.Key).Key, f.Value))];

    private PageMetadata Page(Type type)
    {
        var page = models.Current.FindPage(type.FullName!) ?? throw new PlatformException(T("The page {0} is not installed.", type.Name));
        if (!page.IsEmbeddable)
            throw new PlatformException(T("The page {0} cannot be embedded.", page.Caption));
        return page;
    }

    private string Link(PageMetadata page, Guid? record, IReadOnlyDictionary<string, string> filters, TimeSpan? lifetime)
    {
        // Solo un cliente de la API (decisión de Shiruka, 13/11/2026): la página incrustada ve lo que dejan sus roles.
        var clientId = user.Principal.FindFirstValue(SecurityDefaults.ClientIdClaim)
            ?? throw new PlatformException(T("Only an API client can create a link to an embedded page."));
        var span = lifetime ?? EmbedLinkDefaults.Lifetime;
        if (span <= TimeSpan.Zero || span > EmbedLinkDefaults.MaxLifetime)
            throw new PlatformException(T("An embedded link lasts between a moment and {0} minutes.", (int)EmbedLinkDefaults.MaxLifetime.TotalMinutes));
        var ticket = new EmbedTicket(session.Current.DatabaseName, session.CompanyName, page.Name, record, filters, clientId, [.. user.Roles]);
        var token = Protector().Protect(JsonSerializer.Serialize(ticket), span);
        var request = http.HttpContext?.Request;
        var origin = request is null ? string.Empty : $"{request.Scheme}://{request.Host}{request.PathBase}";
        return $"{origin}{EnvironmentAddress.Prefix(session.Current)}/{For(page)}?t={Uri.EscapeDataString(token)}";
    }

    private ITimeLimitedDataProtector Protector() => protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}
