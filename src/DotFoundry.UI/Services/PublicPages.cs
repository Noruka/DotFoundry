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
/// Public pages (<c>[Page(Access = PageAccess.Public)]</c>): their address <c>/{tenant}/{environment}/public/{page}</c>
/// (the page caption as a slug) and per-IP usage limits so an open form cannot be used to flood the database
/// (<see cref="PublicPageOptions"/>): <see cref="RatePolicy"/> limits page opens (ASP.NET Core middleware) and
/// <see cref="TryAcquire"/> limits form submissions inside the circuit.
/// </summary>
public sealed class PublicPages(IOptions<PublicPageOptions> options)
{
    /// <summary>
    /// Rate limit policy for public pages (<see cref="PublicPageOptions.OpensPerMinute"/> per IP address).
    /// </summary>
    public const string RatePolicy = "dotfoundry-public";

    private readonly PartitionedRateLimiter<string> _submissions = PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.Value.SubmissionsPerWindow,
            Window = TimeSpan.FromMinutes(options.Value.SubmissionWindowMinutes),
            QueueLimit = 0,
        }));

    /// <summary>
    /// Whether the IP address may submit another public form now (every attempt counts, including rejected ones).
    /// </summary>
    public bool TryAcquire(string? address)
    {
        using var lease = _submissions.AttemptAcquire(address ?? "unknown");
        return lease.IsAcquired;
    }

    /// <summary>
    /// A public page's address segment: its caption as a slug (<c>Open a ticket</c> → <c>open-a-ticket</c>).
    /// </summary>
    public static string Slug(PageMetadata page) => PageRoutes.Slugify(page.SourceCaption);

    /// <summary>A public page's address, relative to the environment base.</summary>
    public static string For(PageMetadata page) => $"public/{Slug(page)}";

    /// <summary>The public page for a slug, or null (also if it is not public).</summary>
    public static PageMetadata? Find(MetadataModel model, string slug)
        => model.Pages.FirstOrDefault(p => p.IsPublic && string.Equals(Slug(p), slug, StringComparison.OrdinalIgnoreCase));

    /// <summary>Registers the service and the rate limit policy.</summary>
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
/// Per-IP limits for public pages (section <c>DotFoundry:PublicPages</c>; in a deployment,
/// <c>DotFoundry__PublicPages__SubmissionsPerWindow</c>…). The address is the browser's if the proxy forwards it
/// (<c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>, see docs/despliegue.md).
/// </summary>
public sealed class PublicPageOptions
{
    public const string Section = "DotFoundry:PublicPages";

    /// <summary>Public page opens per minute (429 response when exceeded).</summary>
    public int OpensPerMinute { get; set; } = 60;

    /// <summary>Public form submissions per window.</summary>
    public int SubmissionsPerWindow { get; set; } = 5;

    /// <summary>Length of the submission window, in minutes.</summary>
    public int SubmissionWindowMinutes { get; set; } = 10;
}

/// <summary>
/// The circuit browser's IP address, which the root receives from the request that opened it (a circuit has no
/// HttpContext).
/// </summary>
public sealed class VisitorAddress
{
    public string? Address { get; set; }
}
