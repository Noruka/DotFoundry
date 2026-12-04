using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Email;

/// <summary>Los servicios del correo saliente (03/12/2026).</summary>
public static class EmailServiceCollectionExtensions
{
    /// <summary>
    /// Conectores, envío de la bandeja y limpieza. Con <paramref name="dispatch"/>, el envío corre como servicio de fondo (el
    /// host); sin él (pruebas), se llama a mano con <see cref="EmailDispatcher.RunOnceAsync"/>. <c>IEmail</c> lo da la
    /// ejecución de cada acción, suscriptor o job, sobre su unidad de trabajo.
    /// </summary>
    public static IServiceCollection AddDotFoundryEmail(this IServiceCollection services, EmailOptions options, bool dispatch)
    {
        services.AddSingleton(options);
        services.AddHttpClient(EmailOptions.GraphHttpClient);
        services.AddSingleton<IEmailConnector, SmtpEmailConnector>();
        services.AddSingleton<IEmailConnector, GraphEmailConnector>();
        services.AddSingleton<EmailDispatcher>();
        services.AddSingleton<EmailRetention>();
        if (dispatch) services.AddHostedService(provider => provider.GetRequiredService<EmailDispatcher>());
        return services;
    }
}
