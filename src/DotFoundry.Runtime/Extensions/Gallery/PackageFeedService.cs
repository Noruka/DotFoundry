using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions.Gallery;

/// <summary>Lo que se escribe de una galería; <see cref="Password"/> null deja la guardada y vacía la quita.</summary>
public sealed record PackageFeedInput(string Name, string Url, string? CustomerCode, bool Enabled, string? UserName, string? Password, string? SearchQuery, bool IncludePrerelease);

/// <summary>
/// Las galerías de paquetes del plano de control (03/12/2026): alta, cambio, borrado y lectura con la contraseña descifrada
/// para quien va a llamar a la galería. La contraseña o el token se cifran con Data Protection (las claves de
/// <c>DOTFOUNDRY_KEYS_PATH</c>) y no salen de aquí más que hacia <see cref="NuGetFeedClient"/>.
/// </summary>
public sealed partial class PackageFeedService(EnvironmentRegistry registry, EntityHooksInterceptor interceptor, IDataProtectionProvider protection, PackageFeedOptions options,
    NuGetFeedClient client, GalleryCache cache)
{
    /// <summary>El nombre y la dirección de la galería pública de NuGet y la búsqueda con la que se listan extensiones en ella.</summary>
    public const string NuGetOrgName = "nuget.org";
    public const string NuGetOrgUrl = "https://api.nuget.org/v3/index.json";
    /// <summary>La etiqueta que lleva un paquete de extensión publicado (la pone la plantilla): en una galería pública se busca por ella.</summary>
    public const string ExtensionTag = "dotfoundry-extension";

    private readonly IDataProtector _protector = protection.CreateProtector("DotFoundry.PackageFeeds.v1");

    private PlatformDbContext Context() => registry.ControlPlane.CreateContext(interceptor);

    public async Task<IReadOnlyList<PackageFeed>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        return await context.Set<PackageFeed>().AsNoTracking().OrderBy(f => f.Name).ToListAsync(cancellationToken);
    }

    /// <summary>Las galerías activas que ve un entorno: las de todos y las de su organización.</summary>
    public async Task<IReadOnlyList<PackageFeed>> ForEnvironmentAsync(EnvironmentRuntime environment, CancellationToken cancellationToken = default)
        => [.. (await ListAsync(cancellationToken)).Where(f => f.Enabled && Visible(f, environment))];

    public static bool Visible(PackageFeed feed, EnvironmentRuntime environment)
        => string.IsNullOrEmpty(feed.CustomerCode) || !environment.IsControlPlane && string.Equals(feed.CustomerCode, environment.CustomerCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>La galería activa con ese nombre si el entorno la ve; si no, <see cref="PackageFeedErrors.FeedNotAvailable"/>.</summary>
    public async Task<PackageFeed> RequireAsync(EnvironmentRuntime environment, string name, CancellationToken cancellationToken = default)
        => (await ForEnvironmentAsync(environment, cancellationToken)).FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new PackageFeedException(PackageFeedErrors.FeedNotAvailable, T("The package feed '{0}' does not exist, is disabled or does not belong to this organization.", name));

    /// <summary>Cómo llamar a la galería, con la contraseña descifrada.</summary>
    public FeedConnection Connection(PackageFeed feed)
    {
        if (string.IsNullOrEmpty(feed.ProtectedSecret))
            return new FeedConnection(feed.Url, feed.UserName);
        try
        {
            return new FeedConnection(feed.Url, feed.UserName, _protector.Unprotect(feed.ProtectedSecret));
        }
        catch (CryptographicException)
        {
            throw new PackageFeedException(PackageFeedErrors.SecretUnreadable,
                T("The saved password of the package feed '{0}' cannot be read (the platform keys changed). Write it again in the feed.", feed.Name));
        }
    }

    /// <summary>Crea la galería o guarda sus cambios. Valida nombre, dirección y organización.</summary>
    public async Task<PackageFeed> SaveAsync(PackageFeedInput input, bool insert, CancellationToken cancellationToken = default)
    {
        var name = input.Name.Trim();
        if (!NamePattern().IsMatch(name))
            throw Invalid(nameof(PackageFeed.Name), T("The name must be 2 to 50 letters, digits, dots, hyphens or underscores, starting with a letter or a digit."));
        var url = input.Url.Trim();
        if (PackageFeedAddresses.Problem(url, options) is { } problem)
            throw Invalid(nameof(PackageFeed.Url), T(problem));
        var customer = string.IsNullOrWhiteSpace(input.CustomerCode) ? null : EnvironmentProvisioner.NormalizeCustomerCode(input.CustomerCode);
        await using var context = Context();
        if (customer is not null && !await context.Set<Customer>().AnyAsync(c => c.Code == customer, cancellationToken))
            throw Invalid(nameof(PackageFeed.CustomerCode), T("Organization '{0}' does not exist.", customer));
        PackageFeed? saved = null;
        string? previousUrl = null;
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var feed = await db.Set<PackageFeed>().FirstOrDefaultAsync(f => f.Name == name, cancellationToken);
            if (feed is null)
            {
                if (!insert) throw new PlatformException(T("The package feed '{0}' does not exist.", name));
                feed = new PackageFeed { Name = name };
                db.Add(feed);
            }
            else if (insert)
                throw Invalid(nameof(PackageFeed.Name), T("A package feed named '{0}' already exists.", name));
            previousUrl = feed.Url;
            // Con otra dirección, la contraseña guardada no se manda a un servidor distinto: hay que escribirla otra vez.
            if (feed.Url.Length > 0 && !string.Equals(feed.Url, url, StringComparison.OrdinalIgnoreCase) && input.Password is null
                && (!Uri.TryCreate(feed.Url, UriKind.Absolute, out var old) || !NuGetFeedClient.SameServer(url, old)))
                feed.ProtectedSecret = null;
            feed.Url = url;
            feed.CustomerCode = customer;
            feed.Enabled = input.Enabled;
            feed.UserName = Blank(input.UserName);
            feed.SearchQuery = Blank(input.SearchQuery);
            feed.IncludePrerelease = input.IncludePrerelease;
            if (input.Password is not null)
                feed.ProtectedSecret = input.Password.Length == 0 ? null : _protector.Protect(input.Password);
            saved = feed;
        }, cancellationToken);
        if (previousUrl is { Length: > 0 }) client.Forget(previousUrl);
        client.Forget(url);
        cache.Clear(name);
        return saved!;
    }

    public async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var feed = await db.Set<PackageFeed>().FirstOrDefaultAsync(f => f.Name == name, cancellationToken);
            if (feed is not null) db.Remove(feed);
        }, cancellationToken);
        cache.Clear(name);
    }

    /// <summary>
    /// Llama a la galería (índice y, si la tiene, una búsqueda de un resultado) para comprobar dirección y credenciales.
    /// Devuelve los servicios que ofrece; si algo falla lanza <see cref="PackageFeedException"/> con el motivo.
    /// </summary>
    public async Task<NuGetFeedClient.FeedEndpoints> TestAsync(string name, CancellationToken cancellationToken = default)
    {
        var feed = (await ListAsync(cancellationToken)).FirstOrDefault(f => f.Name == name)
            ?? throw new PackageFeedException(PackageFeedErrors.FeedNotAvailable, T("The package feed '{0}' does not exist.", name));
        var connection = Connection(feed);
        client.Forget(feed.Url);
        var endpoints = await client.EndpointsAsync(connection, cancellationToken);
        if (endpoints.Search is not null)
            await client.SearchAsync(connection, feed.SearchQuery, feed.IncludePrerelease, 0, 1, cancellationToken);
        return endpoints;
    }

    private static FieldValidationException Invalid(string field, string message) => new(field, $"{message} ({PackageFeedErrors.InvalidFeed})");

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{1,49}$")]
    private static partial Regex NamePattern();
}
