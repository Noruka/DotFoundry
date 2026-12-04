using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Extensions;

/// <summary>
/// Los servicios de una extensión: una clase que implementa esto registra los servicios de la extensión
/// (<c>services.AddScoped&lt;IPostingService, PostingService&gt;()</c>), y a partir de ahí se reciben por inyección en las
/// acciones de página (como parámetro del método), los suscriptores de eventos, los jobs, los pasos de instalación y
/// entre ellos mismos. También se pueden pedir los de la plataforma: <see cref="Tables.IDataContext"/>, <see cref="ICurrentUser"/>,
/// <see cref="Security.IPermissions"/>, <see cref="Events.IEventPublisher"/>, <see cref="Jobs.IJobScheduler"/>, <c>ILogger&lt;T&gt;</c>,
/// <c>TimeProvider</c>. Lo <c>Scoped</c> vive lo que una unidad de trabajo (una acción, un evento, un job); lo
/// <c>Singleton</c>, lo que la extensión esté instalada en el entorno. Otra extensión puede sustituir un servicio
/// registrándolo después (las extensiones se registran en orden de dependencias), como <c>enum implements interface</c>:
/// un servicio por clave (<c>AddKeyedScoped</c>) con el valor del enum como clave.
/// </summary>
public interface IExtensionStartup
{
    void ConfigureServices(IServiceCollection services);
}
