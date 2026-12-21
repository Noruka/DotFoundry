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
/// The service container for an environment's extensions: what each <see cref="IExtensionStartup"/> registered, in
/// dependency order, plus the platform services an extension can request (<see cref="IDataContext"/>, <see cref="INumberSeries"/>,
/// <see cref="IEnumValues"/>, <see cref="IEnumImplementations"/>, <see cref="ICurrentUser"/>, <see cref="IPermissions"/>, <see cref="IEventPublisher"/>, <see cref="IJobScheduler"/>, <see cref="IJobQueue"/>, <c>IEmail</c>, <c>INotifications</c>,
/// <c>ILogger&lt;T&gt;</c>, <c>ITelemetry&lt;T&gt;</c>, <c>TimeProvider</c>), which are forwarded to the current execution (<see cref="ExtensionExecution"/>).
/// Built for each model (install or uninstall replaces it and disposes the previous one): singletons live as long as the
/// extension is installed; scoped services, as long as a unit of work.
/// </summary>
public sealed class ExtensionServiceProvider : IAsyncDisposable
{
    private readonly ServiceProvider _root;

    private ExtensionServiceProvider(ServiceProvider root, MetadataModel model)
    {
        _root = root;
        Model = model;
    }

    /// <summary>The model the services were registered with.</summary>
    public MetadataModel Model { get; }

    /// <summary>The model's container; <paramref name="overrides"/> runs after the extension registrations and replaces them (the test kit uses it for test doubles).</summary>
    public static ExtensionServiceProvider Build(MetadataModel model, ILoggerFactory loggers, TimeProvider time, Action<IServiceCollection>? overrides = null,
        Func<Telemetry.ExtensionTelemetry?>? telemetry = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(loggers);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(time);
        // ITelemetry<T>: without the host's telemetry (tests that build the container alone) the events only go to the log.
        services.AddSingleton(_ => new Telemetry.TelemetryBinding(telemetry?.Invoke() ?? new Telemetry.ExtensionTelemetry(new Telemetry.TelemetryOptions(), loggers,
            Telemetry.NullTelemetryPublisher.Instance, time), model));
        services.AddSingleton(typeof(DotFoundry.Telemetry.ITelemetry<>), typeof(Telemetry.ExtensionTelemetryLogger<>));
        // Platform services, forwarded to the unit of work currently running extension code.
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
        services.AddScoped<DotFoundry.Notifications.INotifications>(_ => new Notifications.NotificationService(ExtensionExecution.Required.Db, ExtensionExecution.Required.Host));
        // IHttpClientFactory and typed clients (AddHttpClient) for extensions: whatever an extension configures, every client
        // sends through the platform's outbound channel (HTTPS, no private addresses, logging).
        services.AddHttpClient();
        foreach (var startup in model.Startups)
        {
            var instance = (IExtensionStartup)Activator.CreateInstance(startup.ClrType)!;
            instance.ConfigureServices(services);
        }
        // Last word on the handler chain: a builder filter or a post-configuration from an extension could otherwise put its
        // own primary handler back after ours.
        var platformHttp = typeof(Microsoft.Extensions.Http.HttpClientFactoryOptions).Assembly;
        foreach (var filter in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Http.IHttpMessageHandlerBuilderFilter)
                     && (d.ImplementationType ?? d.ImplementationInstance?.GetType() ?? d.ImplementationFactory?.Method.DeclaringType)?.Assembly != platformHttp).ToList())
            services.Remove(filter);
        services.PostConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(options =>
        {
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = new ExtensionOutboundHandler());
            options.HttpClientActions.Add(client =>
            {
                if (ExtensionExecution.Current?.Host.GetService(typeof(Http.OutboundOptions)) is Http.OutboundOptions outbound)
                {
                    client.Timeout = outbound.Timeout;
                    client.MaxResponseContentBufferSize = outbound.MaxResponseBytes;
                }
            });
        });
        overrides?.Invoke(services);
        return new ExtensionServiceProvider(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }), model);
    }

    public AsyncServiceScope CreateScope() => _root.CreateAsyncScope();

    public ValueTask DisposeAsync() => _root.DisposeAsync();
}

/// <summary>
/// The primary handler of every <see cref="HttpClient"/> an extension gets from <c>IHttpClientFactory</c>: it sends through
/// the platform's checking handler (<see cref="Http.OutboundHttpService.CreateHandler"/>), so a custom primary handler or
/// <c>DelegatingHandler</c> an extension registers can shape the request but never reach the network another way.
/// </summary>
internal sealed class ExtensionOutboundHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var host = ExtensionExecution.Required.Host;
        if (host.GetService(typeof(DotFoundry.Http.IOutboundHttp)) is not Http.OutboundHttpService outbound)
            throw new DotFoundry.Http.OutboundRequestDeniedException($"Outbound calls are not available here ({Http.OutboundErrors.Denied}).");
        // Not disposed: the checking handler owns the pooled handler of the platform's factory.
        var invoker = new HttpMessageInvoker(outbound.CreateHandler(), disposeHandler: false);
        return await invoker.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// The extension code execution running on this thread (a page action, a subscriber, a job, an install step): its unit of
/// work, the host service scope and the extension service scope. It resolves the parameters of methods and the
/// constructors of extension classes: extension services first, then host services.
/// </summary>
public sealed class ExtensionExecution : IServiceProvider, IAsyncDisposable
{
    private static readonly AsyncLocal<ExtensionExecution?> Ambient = new();

    // Dialog (the SDK's static class) asks through the current execution; outside one, nobody answers.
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
        // A nested execution (a subscriber, a table hook) belongs to the same debug session as the one that started it.
        if (_previous is not null)
            Debug = _previous.Debug;
        else if (Debugging.DebugProbe.Armed && Debugging.DebugProbe.Watching is { } watched)
            Debug = watched;
        else if (Debugging.DebugProbe.Armed && host.GetService(typeof(Debugging.DebugSessions)) is Debugging.DebugSessions sessions
            && host.GetService(typeof(Environments.EnvironmentAccessor)) is Environments.EnvironmentAccessor environment
            && host.GetService(typeof(ICurrentUser)) is ICurrentUser user)
        {
            Debug = sessions.Match(environment.Current, host.GetService(typeof(Debugging.ExecutionOrigin)) as Debugging.ExecutionOrigin, user);
            _ownsTrace = Debug is not null;
        }
        Ambient.Value = this;
    }

    private readonly bool _ownsTrace;

    /// <summary>The debug session recording this execution, if any (<see cref="Debugging.DebugSessions.Match"/>).</summary>
    public Debugging.DebugTrace? Debug { get; }

    /// <summary>The current execution, or null outside one.</summary>
    public static ExtensionExecution? Current => Ambient.Value;

    /// <summary>The current execution; outside one, a clear error (e.g. publishing an event from the wrong place).</summary>
    public static ExtensionExecution Required => Ambient.Value
        ?? throw new InvalidOperationException("No extension code is running: platform services are only available inside a page action, an event subscriber, a job or an install/upgrade step.");

    public Data.PlatformDbContext Db { get; }
    public IDataContext Data { get; }
    public IServiceProvider Host { get; }

    /// <summary>Opens an execution on that unit of work; close it with <c>await using</c>. Nesting an execution on the same context reuses the current one.</summary>
    public static ExtensionExecution Begin(Data.PlatformDbContext db, IServiceProvider host, ExtensionServiceProvider? extensions) => new(db, host, extensions);

    /// <summary>A host without services (tests without a container): only the execution's own services resolve.</summary>
    public static IServiceProvider EmptyHost { get; } = new ServiceCollection().BuildServiceProvider();

    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IDataContext)) return Data;
        if (serviceType == typeof(INumberSeries)) return new NumberSeries.NumberSeriesService(Db);
        if (serviceType == typeof(IEnumValues)) return new EnumValues(Db.Metadata);
        // Email is queued in the caller's unit of work.
        if (serviceType == typeof(DotFoundry.Email.IEmail)) return new Email.EmailService(Db, Host);
        // The job queue, also in the caller's unit of work.
        if (serviceType == typeof(IJobQueue)) return new JobQueue.JobQueueService(Db, Host);
        // User notifications, also in the caller's unit of work.
        if (serviceType == typeof(DotFoundry.Notifications.INotifications)) return new Notifications.NotificationService(Db, Host);
        if (serviceType == typeof(IEnumImplementations)) return new EnumImplementations(Db.Metadata, this);
        // User dialogs: with the circuit's surface if there is one, and the rules on this unit of work.
        if (serviceType == typeof(DotFoundry.Dialogs.IUserDialogs))
            return new Dialogs.RuntimeUserDialogs(Db, Host.GetService(typeof(Dialogs.DialogPresenter)) as Dialogs.DialogPresenter,
                (Host.GetService(typeof(PlatformOptions)) as PlatformOptions)?.DialogTimeout ?? TimeSpan.FromMinutes(10),
                canOpen: Host.GetService(typeof(TableService)) is TableService tables ? tables.CanOpen : null, track: Outermost.Track);
        if (serviceType == typeof(ExtensionExecution) || serviceType == typeof(IServiceProvider)) return this;
        if (_scope?.ServiceProvider.GetService(serviceType) is { } own) return own;
        // Package code only gets from the host what the SDK exposes: an internal platform service (configuration, users,
        // the environment registry…) is withheld even if requested (DF0123).
        if (_untrusted > 0 && !AllowedForPackages(serviceType))
            throw new InvalidOperationException($"An extension cannot use the platform service {serviceType.FullName}; it only gets what DotFoundry.Sdk offers. ({Extensions.ExtensionSecurityErrors.HostServiceNotAllowed})");
        return Host.GetService(serviceType);
    }

    private int _untrusted;

    private List<IDisposable>? _opened;

    private ExtensionExecution Outermost => _previous?.Outermost ?? this;

    // Progress windows the code forgot to close: the outermost execution closes them when it ends.
    private void Track(IDisposable window) => (_opened ??= []).Add(window);

    /// <summary>Whether the type comes from an installed package (loaded in an <see cref="Extensions.ExtensionLoadContext"/>), not the host.</summary>
    public static bool IsPackageCode(Type type) => System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(type.Assembly) is Extensions.ExtensionLoadContext;

    /// <summary>
    /// What a package may request from the host: services declared in <c>DotFoundry.Sdk</c> and generic .NET services
    /// (logging, clock); no platform internals. Outbound calls go through the SDK's <c>IOutboundHttp</c>.
    /// </summary>
    public static bool AllowedForPackages(Type serviceType)
    {
        var assembly = (serviceType.IsGenericType ? serviceType.GetGenericTypeDefinition() : serviceType).Assembly.GetName().Name ?? string.Empty;
        return assembly == typeof(ExtensionAttribute).Assembly.GetName().Name
            || assembly.StartsWith("System.", StringComparison.Ordinal) && serviceType != typeof(IServiceProvider) || assembly == "System" || assembly == "mscorlib" || assembly == "netstandard"
            || assembly is "Microsoft.Extensions.Logging.Abstractions" || serviceType == typeof(TimeProvider);
    }

    /// <summary>Resolves <paramref name="serviceType"/> for <paramref name="caller"/>'s code: with package rules if it comes from a package.</summary>
    public object GetRequiredServiceFor(Type serviceType, Type caller)
    {
        var untrusted = IsPackageCode(caller);
        if (untrusted) _untrusted++;
        try { return GetRequiredService(serviceType); }
        finally { if (untrusted) _untrusted--; }
    }

    /// <summary>
    /// Opens the permission frame for <paramref name="entry"/>'s code (the method and its class): whatever it does runs with
    /// the acting user's permissions plus the indirect ones it declares. Close it with
    /// <see cref="DotFoundry.Data.CodeFrame.Check"/> and <c>Dispose</c>; without registered security there is no frame. Not
    /// <c>async</c>, so it becomes the current frame in the caller.
    /// </summary>
    public DotFoundry.Data.CodeFrame? EnterCode(params System.Reflection.MemberInfo?[] entry)
        => DotFoundry.Data.CodeFrame.Enter(Db, DotFoundry.Data.CodeFrame.Current is { } outer && outer.Db == Db ? outer.Permissions : Host.GetService(typeof(IPermissions)) as IPermissions, entry);

    /// <summary>A system frame (install and upgrade steps): everything called inside, subscribers included, can do anything.</summary>
    public DotFoundry.Data.CodeFrame? EnterSystem() => DotFoundry.Data.CodeFrame.Enter(Db, Security.AllowAllPermissions.Instance);

    /// <summary>A required service, with an error stating what is missing and where to register it.</summary>
    public object GetRequiredService(Type serviceType) => GetService(serviceType)
        ?? throw new InvalidOperationException($"No service of type {serviceType.Name} is registered; register it in an IExtensionStartup of the extension.");

    /// <summary>Creates an extension class (subscriber, job, lifecycle step) resolving its constructor through injection.</summary>
    public object CreateInstance(Type type)
    {
        var untrusted = IsPackageCode(type);
        if (untrusted) _untrusted++;
        try { return ActivatorUtilities.CreateInstance(this, type); }
        finally { if (untrusted) _untrusted--; }
    }

    // Not async: an AsyncLocal assigned inside an async method is lost on return, so the previous execution would not be
    // restored in the caller and the next one would see an already disposed execution as current.
    public ValueTask DisposeAsync()
    {
        if (_ownsTrace)
            Debug!.End();
        if (_opened is not null)
            foreach (var window in _opened) window.Dispose();
        Ambient.Value = _previous;
        return _scope is { } scope ? scope.DisposeAsync() : ValueTask.CompletedTask;
    }
}
