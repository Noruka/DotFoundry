using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// The instance's rules for extension code, section <c>DotFoundry:Extensions</c> (in a deployment,
/// <c>DotFoundry__Extensions__*</c>).
/// </summary>
public sealed class ExtensionPolicyOptions
{
    public const string Section = "DotFoundry:Extensions";

    /// <summary>
    /// Whether packages may use any .NET API (default no). Validation still reports what falls outside the allow-list, as
    /// warnings; references to platform internals and broken references are still refused.
    /// </summary>
    public bool Unrestricted { get; set; }

    /// <summary>Additions to the allow-list: <c>namespace:System.Xml.Xsl</c>, <c>type:System.IO.File</c>, <c>member:System.Type.GetType</c>.</summary>
    public List<string> AllowedApis { get; set; } = [];

    /// <summary>The default time a regular expression may run before it throws (2 s), for every regular expression of the process.</summary>
    public TimeSpan RegexTimeout { get; set; } = TimeSpan.FromSeconds(2);
}

public static class ExtensionPolicyServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="ExtensionApiPolicy"/> built from <see cref="ExtensionPolicyOptions"/> and sets the
    /// process-wide regular expression timeout. An unreadable <c>AllowedApis</c> entry stops the startup (<c>DF0411</c>).
    /// </summary>
    public static void AddDotFoundryExtensionPolicy(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new ExtensionPolicyOptions();
        configuration.GetSection(ExtensionPolicyOptions.Section).Bind(options);
        var policy = new ExtensionApiPolicy(options.AllowedApis, options.Unrestricted);
        if (policy.InvalidEntries.Count > 0)
            throw new InvalidOperationException($"DotFoundry:Extensions:AllowedApis has entries that are not 'namespace:N', 'type:N.T' or 'member:N.T.M': {string.Join(", ", policy.InvalidEntries)} ({ExtensionSecurityErrors.InvalidAllowedApi}).");
        // Read once by the first regular expression of the process; extension code cannot change it (AppContext is denied).
        if (options.RegexTimeout > TimeSpan.Zero)
            AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", options.RegexTimeout);
        services.AddSingleton(options);
        services.AddSingleton(policy);
        services.AddHostedService<ExtensionPolicyStartupLog>();
    }
}

/// <summary>Logs at startup what the instance changes in the extension rules, so an unrestricted instance is never silent.</summary>
internal sealed class ExtensionPolicyStartupLog(ExtensionApiPolicy policy, ILogger<ExtensionPolicyStartupLog> logger) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (policy.Unrestricted)
            logger.LogWarning("Extensions are unrestricted (DotFoundry:Extensions:Unrestricted): packages may use any .NET API; validation only warns ({Code}).", ExtensionSecurityErrors.UnrestrictedMode);
        if (policy.AllowedApis.Count > 0)
            logger.LogInformation("Extension allow-list additions (DotFoundry:Extensions:AllowedApis): {Apis}", string.Join(", ", policy.AllowedApis));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
