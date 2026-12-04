using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotFoundry.Testing;

/// <summary>
/// Lo que monta un <see cref="DotFoundryTestEnvironment"/>: las extensiones bajo prueba (con sus dependencias), las empresas,
/// el reloj, la base de datos y los servicios que la prueba sustituye. Se rellena en
/// <see cref="DotFoundryTestEnvironment.Configure"/>.
/// </summary>
public sealed class DotFoundryTestOptions
{
    /// <summary>La variable de entorno con la conexión de administrador de PostgreSQL (crea y borra bases).</summary>
    public const string ConnectionStringVariable = "DOTFOUNDRY_TEST_PG";

    internal List<Assembly> Extensions { get; } = [];
    internal List<string> Companies { get; } = [];
    internal List<Action<IServiceCollection>> ExtensionServices { get; } = [];
    internal List<Action<IServiceCollection>> PlatformServices { get; } = [];

    /// <summary>
    /// Conexión de administrador de PostgreSQL. Por defecto, la de <c>DOTFOUNDRY_TEST_PG</c>; sin ninguna, las pruebas que
    /// usan el entorno se saltan (DF0300).
    /// </summary>
    public string? ConnectionString { get; set; } = Environment.GetEnvironmentVariable(ConnectionStringVariable);

    /// <summary>El reloj de la plataforma y de las extensiones (por ejemplo un <c>FakeTimeProvider</c>).</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>La extensión bajo prueba y, si las tiene, sus dependencias: se instalan en el entorno como en el host.</summary>
    public DotFoundryTestOptions AddExtension(Assembly extension)
    {
        if (!Extensions.Contains(extension))
            Extensions.Add(extension);
        return this;
    }

    /// <summary>La extensión que declara <typeparamref name="TMarker"/> (cualquier tipo suyo, por ejemplo una tabla).</summary>
    public DotFoundryTestOptions AddExtension<TMarker>() => AddExtension(typeof(TMarker).Assembly);

    /// <summary>
    /// Una empresa más del entorno (la primera es la de las sesiones por defecto). Sin ninguna, el entorno tiene la de
    /// siempre, <c>Main</c>. Cada empresa nueva pasa por la instalación por empresa de las extensiones.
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
    /// Sustituye un servicio que registra una extensión (<c>IExtensionStartup</c>) por un doble de la prueba, con el mismo
    /// tiempo de vida. Lo que no se registró se añade como scoped.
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

    /// <summary>Sustituye un servicio de una extensión por una instancia concreta (singleton).</summary>
    public DotFoundryTestOptions ReplaceService<TService>(TService instance) where TService : class
    {
        ExtensionServices.Add(services => services.Replace(ServiceDescriptor.Singleton(instance)));
        return this;
    }

    /// <summary>Registros propios en el contenedor de la plataforma, después de los del kit (para casos que el kit no cubre).</summary>
    public DotFoundryTestOptions ConfigurePlatform(Action<IServiceCollection> configure)
    {
        PlatformServices.Add(configure);
        return this;
    }
}
