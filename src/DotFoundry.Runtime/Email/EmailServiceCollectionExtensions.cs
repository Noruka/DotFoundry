using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Email;

/// <summary>Outgoing email services.</summary>
public static class EmailServiceCollectionExtensions
{
    /// <summary>
    /// Connectors, outbox sending and cleanup. With <paramref name="dispatch"/>, sending runs as a background service (the
    /// host); without it (tests), it is called by hand with <see cref="EmailDispatcher.RunOnceAsync"/>. <c>IEmail</c> is
    /// provided by each action, subscriber or job execution, on its unit of work.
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
