using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotFoundry.Testing;

/// <summary>
/// What a <see cref="DotFoundryTestEnvironment"/> sets up: the extensions under test (with their dependencies), the
/// companies, the clock, the database and the services the test replaces. Filled in
/// <see cref="DotFoundryTestEnvironment.Configure"/>.
/// </summary>
public sealed class DotFoundryTestOptions
{
    /// <summary>The environment variable with the PostgreSQL admin connection (creates and drops databases).</summary>
    public const string ConnectionStringVariable = "DOTFOUNDRY_TEST_PG";

    internal List<Assembly> Extensions { get; } = [];
    internal List<string> Companies { get; } = [];
    internal List<Action<IServiceCollection>> ExtensionServices { get; } = [];
    internal List<Action<IServiceCollection>> PlatformServices { get; } = [];

    /// <summary>
    /// PostgreSQL admin connection. Defaults to <c>DOTFOUNDRY_TEST_PG</c>; without one, tests that use the environment are
    /// skipped (DF0300).
    /// </summary>
    public string? ConnectionString { get; set; } = Environment.GetEnvironmentVariable(ConnectionStringVariable);

    /// <summary>The clock of the platform and the extensions (for example a <c>FakeTimeProvider</c>).</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// The extension under test and its dependencies, if any: they are installed in the environment as on the host.
    /// </summary>
    public DotFoundryTestOptions AddExtension(Assembly extension)
    {
        if (!Extensions.Contains(extension))
            Extensions.Add(extension);
        return this;
    }

    /// <summary>
    /// The extension that declares <typeparamref name="TMarker"/> (any of its types, for example a table).
    /// </summary>
    public DotFoundryTestOptions AddExtension<TMarker>() => AddExtension(typeof(TMarker).Assembly);

    /// <summary>
    /// One more company in the environment (the first is the one sessions use by default). Without any, the environment
    /// has the usual one, <c>Main</c>. Each new company goes through the extensions' per-company install.
    /// </summary>
    public DotFoundryTestOptions AddCompany(string name)
    {
        if (!Companies.Contains(name, StringComparer.OrdinalIgnoreCase))
            Companies.Add(name);
        return this;
    }

    public DotFoundryTestOptions UseClock(TimeProvider clock)
    {
        Clock = clock;
        return this;
    }

    public DotFoundryTestOptions UseConnectionString(string connectionString)
    {
        ConnectionString = connectionString;
        return this;
    }

    /// <summary>
    /// Replaces a service registered by an extension (<c>IExtensionStartup</c>) with a test double, with the same
    /// lifetime. A service that was not registered is added as scoped.
    /// </summary>
    public DotFoundryTestOptions ReplaceService<TService, TImplementation>() where TService : class where TImplementation : class, TService
    {
        ExtensionServices.Add(services =>
        {
            var lifetime = services.LastOrDefault(s => s.ServiceType == typeof(TService))?.Lifetime ?? ServiceLifetime.Scoped;
            services.Replace(new ServiceDescriptor(typeof(TService), typeof(TImplementation), lifetime));
        });
        return this;
    }

    /// <summary>Replaces an extension service with a specific instance (singleton).</summary>
    public DotFoundryTestOptions ReplaceService<TService>(TService instance) where TService : class
    {
        ExtensionServices.Add(services => services.Replace(ServiceDescriptor.Singleton(instance)));
        return this;
    }

    /// <summary>
    /// Custom registrations in the platform container, after the kit's (for cases the kit does not cover).
    /// </summary>
    public DotFoundryTestOptions ConfigurePlatform(Action<IServiceCollection> configure)
    {
        PlatformServices.Add(configure);
        return this;
    }
}
