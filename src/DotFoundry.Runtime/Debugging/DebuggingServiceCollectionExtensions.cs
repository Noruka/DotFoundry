using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotFoundry.Runtime.Debugging;

public static class DebuggingServiceCollectionExtensions
{
    /// <summary>Session debugging: execution origins, the active sessions, the open debug sessions and their pages' sources.</summary>
    public static IServiceCollection AddDotFoundryDebugging(this IServiceCollection services, DebuggingOptions? options = null)
    {
        services.TryAddSingleton(options ?? new DebuggingOptions());
        services.TryAddSingleton<SessionRegistry>();
        services.TryAddSingleton<DebugSessions>();
        services.TryAddScoped<ExecutionOrigin>();
        services.TryAddScoped<SessionControl>();
        services.TryAddScoped<DebugWatch>();
        services.TryAddScoped<DebugSessionService>();
        services.AddTableSource<ActiveSession, ActiveSessionSource>();
        services.AddTableSource<DebugSession, DebugSessionSource>();
        return services;
    }
}
