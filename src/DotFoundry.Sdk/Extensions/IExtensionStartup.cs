using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Extensions;

/// <summary>
/// An extension's services: a class implementing this registers the extension's services
/// (<c>services.AddScoped&lt;IPostingService, PostingService&gt;()</c>), which are then injected into page actions (as a
/// method parameter), event subscribers, jobs, install steps and each other. Platform services can be requested too:
/// <see cref="Tables.IDataContext"/>, <see cref="ICurrentUser"/>, <see cref="Security.IPermissions"/>,
/// <see cref="Events.IEventPublisher"/>, <see cref="Jobs.IJobScheduler"/>, <c>ILogger&lt;T&gt;</c>, <see cref="Telemetry.ITelemetry{T}"/>, <c>TimeProvider</c>.
/// <c>Scoped</c> services live as long as a unit of work (an action, an event, a job); <c>Singleton</c> ones, as long as
/// the extension is installed in the environment. Another extension can replace a service by registering it later
/// (extensions register in dependency order). To pick an implementation per enum value, register a keyed service
/// (<c>AddKeyedScoped</c>) with the enum value as the key.
/// </summary>
public interface IExtensionStartup
{
    void ConfigureServices(IServiceCollection services);
}
