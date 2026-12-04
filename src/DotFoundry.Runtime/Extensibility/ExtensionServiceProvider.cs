using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// El contenedor de servicios de las extensiones de un entorno: lo que cada <see cref="IExtensionStartup"/> registró, en
/// orden de dependencias, más los servicios de la plataforma que una extensión puede pedir (<see cref="IDataContext"/>, <see cref="INumberSeries"/>,
/// <see cref="IEnumValues"/>, <see cref="IEnumImplementations"/>, <see cref="ICurrentUser"/>, <see cref="IPermissions"/>, <see cref="IEventPublisher"/>, <see cref="IJobScheduler"/>, <see cref="IJobQueue"/>, <c>IEmail</c>,
/// <c>ILogger&lt;T&gt;</c>, <c>TimeProvider</c>), que se reenvían a la ejecución en curso (<see cref="ExtensionExecution"/>).
/// Se construye con cada modelo (instalar o desinstalar lo sustituye y libera el anterior): los singletons viven lo que la
/// extensión esté instalada; lo scoped, lo que una unidad de trabajo.
/// </summary>
public sealed class ExtensionServiceProvider : IAsyncDisposable
{
    private readonly ServiceProvider _root;

    private ExtensionServiceProvider(ServiceProvider root, MetadataModel model)
    {
        _root = root;
        Model = model;
    }

    /// <summary>El modelo con el que se registraron los servicios.</summary>
    public MetadataModel Model { get; }

    /// <summary>El contenedor del modelo; <paramref name="overrides"/> va después de los registros de las extensiones y los sustituye (el kit de pruebas lo usa para dobles).</summary>
    public static ExtensionServiceProvider Build(MetadataModel model, ILoggerFactory loggers, TimeProvider time, Action<IServiceCollection>? overrides = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(loggers);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(time);
        // Lo de la plataforma, reenviado a la unidad de trabajo que esté ejecutando código de la extensión.
        services.AddScoped(_ => ExtensionExecution.Required.Data);
        services.AddScoped<INumberSeries>(_ => new NumberSeries.NumberSeriesService(ExtensionExecution.Required.Db));
        services.AddSingleton<IEnumValues>(new EnumValues(model));
        services.AddScoped<IEnumImplementations>(_ => new EnumImplementations(model, ExtensionExecution.Required));
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<ICurrentUser>());
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<IPermissions>());
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<ITenantContext>());
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<ICompanyContext>());
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<IEventPublisher>());
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<IJobScheduler>());
        services.AddScoped(_ => ExtensionExecution.Required.Host.GetRequiredService<DotFoundry.Http.IOutboundHttp>());
        services.AddScoped<DotFoundry.Email.IEmail>(_ => new Email.EmailService(ExtensionExecution.Required.Db, ExtensionExecution.Required.Host));
        services.AddScoped<IJobQueue>(_ => new JobQueue.JobQueueService(ExtensionExecution.Required.Db, ExtensionExecution.Required.Host));
        foreach (var startup in model.Startups)
        {
            var instance = (IExtensionStartup)Activator.CreateInstance(startup.ClrType)!;
            instance.ConfigureServices(services);
        }
        overrides?.Invoke(services);
        return new ExtensionServiceProvider(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }), model);
    }

    public AsyncServiceScope CreateScope() => _root.CreateAsyncScope();

    public ValueTask DisposeAsync() => _root.DisposeAsync();
}

/// <summary>
/// La ejecución de código de extensión en curso en este hilo (una acción de página, un suscriptor, un job, un paso de
/// instalación): su unidad de trabajo, el ámbito de servicios del host y el ámbito de servicios de las extensiones. Es lo que
/// resuelve los parámetros de los métodos y los constructores de las clases de extensión: primero los servicios de la
/// extensión, después los del host.
/// </summary>
public sealed class ExtensionExecution : IServiceProvider, IAsyncDisposable
{
    private static readonly AsyncLocal<ExtensionExecution?> Ambient = new();

    // Dialog (la clase estática del SDK) pregunta con la ejecución en curso; fuera de una, nadie contesta.
    static ExtensionExecution() => DotFoundry.Dialogs.Dialog.Resolver = () => Ambient.Value?.GetService(typeof(DotFoundry.Dialogs.IUserDialogs)) as DotFoundry.Dialogs.IUserDialogs;
    private readonly ExtensionExecution? _previous;
    private readonly AsyncServiceScope? _scope;

    private ExtensionExecution(Data.PlatformDbContext db, IServiceProvider host, ExtensionServiceProvider? extensions)
    {
        Db = db;
        Data = db.Data;
        Host = host;
        _previous = Ambient.Value;
        _scope = extensions?.CreateScope();
        Ambient.Value = this;
    }

    /// <summary>La ejecución en curso, o null fuera de una.</summary>
    public static ExtensionExecution? Current => Ambient.Value;

    /// <summary>La ejecución en curso; fuera de una, un error claro (publicar un evento desde donde no toca).</summary>
    public static ExtensionExecution Required => Ambient.Value
        ?? throw new InvalidOperationException("No extension code is running: platform services are only available inside a page action, an event subscriber, a job or an install/upgrade step.");

    public Data.PlatformDbContext Db { get; }
    public IDataContext Data { get; }
    public IServiceProvider Host { get; }

    /// <summary>Abre una ejecución sobre esa unidad de trabajo; se cierra con <c>await using</c>. Anidar una ejecución sobre el mismo contexto reutiliza la actual.</summary>
    public static ExtensionExecution Begin(Data.PlatformDbContext db, IServiceProvider host, ExtensionServiceProvider? extensions) => new(db, host, extensions);

    /// <summary>Un anfitrión sin servicios (pruebas sin contenedor): solo se resuelve lo propio de la ejecución.</summary>
    public static IServiceProvider EmptyHost { get; } = new ServiceCollection().BuildServiceProvider();

    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IDataContext)) return Data;
        if (serviceType == typeof(INumberSeries)) return new NumberSeries.NumberSeriesService(Db);
        if (serviceType == typeof(IEnumValues)) return new EnumValues(Db.Metadata);
        // El correo se encola en la unidad de trabajo de quien lo pide (03/12/2026).
        if (serviceType == typeof(DotFoundry.Email.IEmail)) return new Email.EmailService(Db, Host);
        // La cola de trabajos, también en la unidad de trabajo de quien llama (03/12/2026).
        if (serviceType == typeof(IJobQueue)) return new JobQueue.JobQueueService(Db, Host);
        if (serviceType == typeof(IEnumImplementations)) return new EnumImplementations(Db.Metadata, this);
        // Las preguntas al usuario (03/12/2026): con la superficie del circuito si la hay, y las reglas sobre esta unidad de trabajo.
        if (serviceType == typeof(DotFoundry.Dialogs.IUserDialogs))
            return new Dialogs.RuntimeUserDialogs(Db, Host.GetService(typeof(Dialogs.DialogPresenter)) as Dialogs.DialogPresenter,
                (Host.GetService(typeof(PlatformOptions)) as PlatformOptions)?.DialogTimeout ?? TimeSpan.FromMinutes(10));
        if (serviceType == typeof(ExtensionExecution) || serviceType == typeof(IServiceProvider)) return this;
        if (_scope?.ServiceProvider.GetService(serviceType) is { } own) return own;
        // El código de un paquete solo recibe del host lo que el SDK le da (03/12/2026, auditoría S-01): un servicio interno
        // de la plataforma (la configuración, los usuarios, el registro de entornos…) no le llega aunque lo pida (DF0123).
        if (_untrusted > 0 && !AllowedForPackages(serviceType))
            throw new InvalidOperationException($"An extension cannot use the platform service {serviceType.FullName}; it only gets what DotFoundry.Sdk offers. ({Extensions.ExtensionSecurityErrors.HostServiceNotAllowed})");
        return Host.GetService(serviceType);
    }

    private int _untrusted;

    /// <summary>Si el tipo viene de un paquete instalado (cargado en un <see cref="Extensions.ExtensionLoadContext"/>), no del host.</summary>
    public static bool IsPackageCode(Type type) => System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(type.Assembly) is Extensions.ExtensionLoadContext;

    /// <summary>
    /// Lo que un paquete puede pedir al host: los servicios declarados en <c>DotFoundry.Sdk</c> y los genéricos de .NET
    /// (registro, reloj); nada de la plataforma por dentro. Las llamadas salientes, por <c>IOutboundHttp</c> del SDK.
    /// </summary>
    public static bool AllowedForPackages(Type serviceType)
    {
        var assembly = (serviceType.IsGenericType ? serviceType.GetGenericTypeDefinition() : serviceType).Assembly.GetName().Name ?? string.Empty;
        return assembly == typeof(ExtensionAttribute).Assembly.GetName().Name
            || assembly.StartsWith("System.", StringComparison.Ordinal) && serviceType != typeof(IServiceProvider) || assembly == "System" || assembly == "mscorlib" || assembly == "netstandard"
            || assembly is "Microsoft.Extensions.Logging.Abstractions" || serviceType == typeof(TimeProvider);
    }

    /// <summary>Resuelve <paramref name="serviceType"/> para el código de <paramref name="caller"/>: con las reglas de paquete si es de un paquete.</summary>
    public object GetRequiredServiceFor(Type serviceType, Type caller)
    {
        var untrusted = IsPackageCode(caller);
        if (untrusted) _untrusted++;
        try { return GetRequiredService(serviceType); }
        finally { if (untrusted) _untrusted--; }
    }

    /// <summary>
    /// Abre el marco de permisos del código de <paramref name="entry"/> (el método y su clase; 03/12/2026): lo que haga corre con
    /// los permisos de quien actúa más los indirectos que declara. Se cierra con <see cref="DotFoundry.Data.CodeFrame.Check"/> y
    /// <c>Dispose</c>; sin seguridad registrada no hay marco. Sin <c>async</c>, para que sea el actual en quien llama.
    /// </summary>
    public DotFoundry.Data.CodeFrame? EnterCode(params System.Reflection.MemberInfo?[] entry)
        => DotFoundry.Data.CodeFrame.Enter(Db, DotFoundry.Data.CodeFrame.Current is { } outer && outer.Db == Db ? outer.Permissions : Host.GetService(typeof(IPermissions)) as IPermissions, entry);

    /// <summary>Un marco del sistema (pasos de instalación y actualización): lo que llame dentro, también los suscriptores, lo puede todo.</summary>
    public DotFoundry.Data.CodeFrame? EnterSystem() => DotFoundry.Data.CodeFrame.Enter(Db, Security.AllowAllPermissions.Instance);

    /// <summary>Un servicio obligatorio, con un error que dice qué falta y dónde registrarlo.</summary>
    public object GetRequiredService(Type serviceType) => GetService(serviceType)
        ?? throw new InvalidOperationException($"No service of type {serviceType.Name} is registered; register it in an IExtensionStartup of the extension.");

    /// <summary>Crea una clase de extensión (suscriptor, job, paso de ciclo de vida) resolviendo su constructor por inyección.</summary>
    public object CreateInstance(Type type)
    {
        var untrusted = IsPackageCode(type);
        if (untrusted) _untrusted++;
        try { return ActivatorUtilities.CreateInstance(this, type); }
        finally { if (untrusted) _untrusted--; }
    }

    // Sin async: un AsyncLocal asignado dentro de un método async se pierde al volver, y la ejecución anterior no se
    // restauraba en quien cierra; la siguiente veía como actual una ejecución ya cerrada, con su contexto desechado.
    public ValueTask DisposeAsync()
    {
        Ambient.Value = _previous;
        return _scope is { } scope ? scope.DisposeAsync() : ValueTask.CompletedTask;
    }
}
