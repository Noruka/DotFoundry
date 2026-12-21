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
/// What an embedded link carries, signed: environment (database), company, page, record or filters, the API client
/// that requested it with its roles, the client's application id and concurrency stamp when the link was made (a change
/// to the client ends the embedded page), a unique id (a link opens once), and its expiry (set by the time-limited
/// protector).
/// </summary>
public sealed record EmbedTicket(string Environment, string? Company, string Page, Guid? Record, IReadOnlyDictionary<string, string> Filters, string ClientId, IReadOnlyList<string> Roles,
    Guid Id = default, string? Application = null, string? Stamp = null);

/// <summary>Whether the API client behind an embedded page still exists unchanged (same stamp).</summary>
public interface IEmbedClientCheck
{
    Task<bool> IsActiveAsync(EmbedTicket ticket, CancellationToken cancellationToken = default);
}

/// <summary><see cref="IEmbedClientCheck"/> against the instance's API clients.</summary>
public sealed class ActiveEmbedClients(DotFoundry.Security.Services.ActiveApiClients clients) : IEmbedClientCheck
{
    public Task<bool> IsActiveAsync(EmbedTicket ticket, CancellationToken cancellationToken = default)
        => ticket.Application is { } application ? clients.IsActiveAsync(application, ticket.Stamp, cancellationToken) : Task.FromResult(false);
}

/// <summary>
/// The embedded links already opened, until they expire: a link opens one page, once, so one copied from a browser's
/// history or a log opens nothing. Singleton, per process.
/// </summary>
public sealed class EmbedRedemptions(TimeProvider time)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTimeOffset> _used = new();

    /// <summary>Marks the ticket as used; false if it already was.</summary>
    public bool TryUse(Guid id)
    {
        var now = time.GetUtcNow();
        foreach (var (key, until) in _used)
            if (until < now)
                _used.TryRemove(key, out _);
        return _used.TryAdd(id, now + EmbedLinkDefaults.MaxLifetime);
    }
}

/// <summary>
/// <see cref="IEmbedLinks"/> with Data Protection: the token is the <see cref="EmbedTicket"/> as JSON, encrypted and
/// signed with a dedicated time-limited protector, so it cannot be read, changed or extended. The keys are the app's
/// (<c>DOTFOUNDRY_KEYS_PATH</c>): a link works on any replica and stops working if they are rotated.
/// </summary>
public sealed class EmbedLinks(IDataProtectionProvider protection, EnvironmentAccessor session, ICurrentUser user, IMetadataModelProvider models, IHttpContextAccessor http,
    EmbedRedemptions? redemptions = null, IEmbedClientCheck? clients = null, Microsoft.Extensions.Logging.ILogger<EmbedLinks>? logger = null) : IEmbedLinks
{
    private const string Purpose = "DotFoundry.Embed.v1";

    /// <summary>
    /// The origins allowed to embed pages (<c>DotFoundry:Embedding:AllowedOrigins</c>), for <c>frame-ancestors</c>.
    /// </summary>
    public static IReadOnlyList<string> AllowedOrigins(IConfiguration configuration)
        => configuration.GetSection("DotFoundry:Embedding:AllowedOrigins").Get<string[]>() ?? [];

    /// <summary>
    /// An embedded page's address segment: <c>embed/{caption slug}</c>, relative to the environment base.
    /// </summary>
    public static string For(PageMetadata page) => $"embed/{PageRoutes.Slugify(page.SourceCaption)}";

    /// <summary>The embeddable page for a slug, or null.</summary>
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

    /// <summary>
    /// Reads a token: the ticket if it is authentic, unexpired and from this environment; otherwise null.
    /// </summary>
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

    /// <summary>
    /// Opens a link: its ticket if it is valid (<see cref="Read"/>), not opened before and its API client is unchanged;
    /// otherwise null. A second use is logged with <c>DF0635</c>.
    /// </summary>
    public async Task<EmbedTicket?> RedeemAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (Read(token) is not { } ticket || ticket.Id == Guid.Empty || redemptions is null)
            return null;
        if (!redemptions.TryUse(ticket.Id))
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<EmbedLinks>.Instance,
                "Embedded link {Link} of API client {Client} was opened again from {Address}. ({Code})", ticket.Id, ticket.ClientId, http.HttpContext?.Connection.RemoteIpAddress,
                DotFoundry.Runtime.Security.SecurityHardeningErrors.EmbedLinkUsed);
            return null;
        }
        return await IsActiveAsync(ticket, cancellationToken) ? ticket : null;
    }

    /// <summary>Whether the API client behind the ticket still exists unchanged; without a way to check, no.</summary>
    public Task<bool> IsActiveAsync(EmbedTicket ticket, CancellationToken cancellationToken = default)
        => clients is null ? Task.FromResult(false) : clients.IsActiveAsync(ticket, cancellationToken);

    /// <summary>The ticket's filters as list filters, by each field's key.</summary>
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
        // Only an API client: the embedded page sees what its roles allow.
        var clientId = user.Principal.FindFirstValue(SecurityDefaults.ClientIdClaim)
            ?? throw new PlatformException(T("Only an API client can create a link to an embedded page."));
        var span = lifetime ?? EmbedLinkDefaults.Lifetime;
        if (span <= TimeSpan.Zero || span > EmbedLinkDefaults.MaxLifetime)
            throw new PlatformException(T("An embedded link lasts between a moment and {0} minutes.", (int)EmbedLinkDefaults.MaxLifetime.TotalMinutes));
        var ticket = new EmbedTicket(session.Current.DatabaseName, session.CompanyName, page.Name, record, filters, clientId, [.. user.Roles],
            Guid.NewGuid(), user.Principal.FindFirstValue("sub"), user.Principal.FindFirstValue(DotFoundry.Security.Services.ActiveApiClients.StampClaim));
        var token = Protector().Protect(JsonSerializer.Serialize(ticket), span);
        var request = http.HttpContext?.Request;
        var origin = request is null ? string.Empty : $"{request.Scheme}://{request.Host}{request.PathBase}";
        return $"{origin}{EnvironmentAddress.Prefix(session.Current)}/{For(page)}?t={Uri.EscapeDataString(token)}";
    }

    private ITimeLimitedDataProtector Protector() => protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}
