using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using DotFoundry.Metadata;
using DotFoundry.Pages;

namespace DotFoundry.UI.Services;

/// <summary>
/// Las páginas públicas (<c>[Page(Access = PageAccess.Public)]</c>, punto 2): su dirección
/// <c>/{tenant}/{entorno}/public/{página}</c> (el caption de la página como slug) y los límites de uso por dirección IP
/// para que un formulario abierto no sirva para llenar la base de datos (<see cref="PublicPageOptions"/>): <see cref="RatePolicy"/> limita las aperturas de
/// la página (middleware de ASP.NET Core) y <see cref="TryAcquire"/> los envíos de un formulario dentro del circuito.
/// </summary>
public sealed class PublicPages(IOptions<PublicPageOptions> options)
{
    /// <summary>Política de límite de peticiones de las páginas públicas (<see cref="PublicPageOptions.OpensPerMinute"/> por dirección IP).</summary>
    public const string RatePolicy = "dotfoundry-public";

    private readonly PartitionedRateLimiter<string> _submissions = PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.Value.SubmissionsPerWindow,
            Window = TimeSpan.FromMinutes(options.Value.SubmissionWindowMinutes),
            QueueLimit = 0,
        }));

    /// <summary>Si la dirección IP puede enviar otro formulario público ahora (cada intento cuenta, también uno rechazado).</summary>
    public bool TryAcquire(string? address)
    {
        using var lease = _submissions.AttemptAcquire(address ?? "unknown");
        return lease.IsAcquired;
    }

    /// <summary>El tramo de la dirección de una página pública: su caption como slug (<c>Open a ticket</c> → <c>open-a-ticket</c>).</summary>
    public static string Slug(PageMetadata page) => PageRoutes.Slugify(page.SourceCaption);

    /// <summary>La dirección de una página pública, relativa a la base del entorno.</summary>
    public static string For(PageMetadata page) => $"public/{Slug(page)}";

    /// <summary>La página pública de un slug, o null (también si no es pública).</summary>
    public static PageMetadata? Find(MetadataModel model, string slug)
        => model.Pages.FirstOrDefault(p => p.IsPublic && string.Equals(Slug(p), slug, StringComparison.OrdinalIgnoreCase));

    /// <summary>Registra el servicio y la política de límite de peticiones.</summary>
    public static IServiceCollection AddTo(IServiceCollection services)
    {
        services.AddOptions<PublicPageOptions>().BindConfiguration(PublicPageOptions.Section);
        services.AddSingleton<PublicPages>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RatePolicy, http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = http.RequestServices.GetRequiredService<IOptions<PublicPageOptions>>().Value.OpensPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });
        return services;
    }
}

/// <summary>
/// Límites de las páginas públicas por dirección IP (sección <c>DotFoundry:PublicPages</c>; en un despliegue,
/// <c>DotFoundry__PublicPages__SubmissionsPerWindow</c>…). La dirección es la del navegador si el proxy la reenvía
/// (<c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>, ver docs/despliegue.md).
/// </summary>
public sealed class PublicPageOptions
{
    public const string Section = "DotFoundry:PublicPages";

    /// <summary>Aperturas de páginas públicas por minuto (respuesta 429 al pasarse).</summary>
    public int OpensPerMinute { get; set; } = 60;

    /// <summary>Envíos de formularios públicos por ventana.</summary>
    public int SubmissionsPerWindow { get; set; } = 5;

    /// <summary>Duración de la ventana de envíos, en minutos.</summary>
    public int SubmissionWindowMinutes { get; set; } = 10;
}

/// <summary>La dirección IP del navegador del circuito, que la raíz recibe de la petición que lo abrió (un circuito no tiene HttpContext).</summary>
public sealed class VisitorAddress
{
    public string? Address { get; set; }
}
