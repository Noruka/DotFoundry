using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Security;
using DotFoundry.Testing;

namespace DotFoundry.Tests.Support;

/// <summary>
/// The platform services as <c>AddDotFoundryPlatform</c> registers them, without Hangfire or a host (those of the test
/// kit, <c>AddDotFoundryTestPlatform</c>): the control plane is the test database and environments are created as
/// databases prefixed with its name (the test drops them at the end). Jobs are not enqueued: the test calls the
/// provisioner or the validation job directly.
/// </summary>
public static class PlatformServices
{
    public static ServiceProvider Build(PostgresFixture pg, TimeProvider clock, params Assembly[] extensions) => Build(pg, clock, null, extensions);

    /// <summary>
    /// Like <see cref="Build(PostgresFixture, TimeProvider, Assembly[])"/>, with test-specific registrations at the end
    /// (permissions, for example).
    /// </summary>
    public static ServiceProvider Build(PostgresFixture pg, TimeProvider clock, Action<IServiceCollection>? configure, params Assembly[] extensions)
    {
        var services = new ServiceCollection();
        var options = new PlatformOptions { EnvironmentDatabasePrefix = pg.DatabaseName + "_", BackupBeforeUpgrade = false };
        options.Extensions.AddRange(extensions);
        // The same registrations as the extension test kit (DotFoundry.Testing), with the development user.
        services.AddDotFoundryTestPlatform(options, pg.ConnectionString, clock, Path.Combine(Path.GetTempPath(), "dotfoundry-tests", pg.DatabaseName));
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// What host startup does: control plane, active environments and the default environment if there is none.
    /// </summary>
    public static async Task<EnvironmentRegistry> StartAsync(ServiceProvider provider)
    {
        var registry = provider.GetRequiredService<EnvironmentRegistry>();
        await registry.StartAsync();
        await provider.GetRequiredService<EnvironmentProvisioner>().EnsureDefaultEnvironmentAsync();
        return registry;
    }

    /// <summary>A scope whose session is the given environment and company (null: no company filter).</summary>
    public static AsyncServiceScope Session(ServiceProvider provider, EnvironmentRuntime environment, string? company)
    {
        var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(environment, company);
        return scope;
    }
}
