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
/// Los servicios de la plataforma tal como los registra <c>AddDotFoundryPlatform</c>, sin Hangfire ni host (los del kit de pruebas, <c>AddDotFoundryTestPlatform</c>): el plano de control
/// es la base de datos de la prueba y los entornos se crean como bases de datos con su nombre como prefijo (la prueba las
/// borra al terminar). Los jobs no se encolan: la prueba llama al aprovisionador o al job de validación directamente.
/// </summary>
public static class PlatformServices
{
    public static ServiceProvider Build(PostgresFixture pg, TimeProvider clock, params Assembly[] extensions) => Build(pg, clock, null, extensions);

    /// <summary>Como <see cref="Build(PostgresFixture, TimeProvider, Assembly[])"/>, con registros propios de la prueba al final (permisos, por ejemplo).</summary>
    public static ServiceProvider Build(PostgresFixture pg, TimeProvider clock, Action<IServiceCollection>? configure, params Assembly[] extensions)
    {
        var services = new ServiceCollection();
        var options = new PlatformOptions { EnvironmentDatabasePrefix = pg.DatabaseName + "_", BackupBeforeUpgrade = false };
        options.Extensions.AddRange(extensions);
        // Los mismos registros que el kit de pruebas para extensiones (DotFoundry.Testing), con el usuario de desarrollo.
        services.AddDotFoundryTestPlatform(options, pg.ConnectionString, clock, Path.Combine(Path.GetTempPath(), "dotfoundry-tests", pg.DatabaseName));
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>Lo que hace el arranque del host: plano de control, entornos activos y el entorno por defecto si no hay ninguno.</summary>
    public static async Task<EnvironmentRegistry> StartAsync(ServiceProvider provider)
    {
        var registry = provider.GetRequiredService<EnvironmentRegistry>();
        await registry.StartAsync();
        await provider.GetRequiredService<EnvironmentProvisioner>().EnsureDefaultEnvironmentAsync();
        return registry;
    }

    /// <summary>Un ámbito cuya sesión es el entorno y la empresa dados (null: sin filtro de empresa).</summary>
    public static AsyncServiceScope Session(ServiceProvider provider, EnvironmentRuntime environment, string? company)
    {
        var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(environment, company);
        return scope;
    }
}
