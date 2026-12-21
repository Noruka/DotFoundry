using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Security;

namespace DotFoundry.Security.Services;

/// <summary>
/// Stops the host at startup (<see cref="SecurityHardeningErrors.SecurityReplaced"/>) when a registration after
/// <c>AddDotFoundrySecurity</c> replaced who the user is, what they may do or who administers the instance. The runtime's
/// defaults for hosts without security allow everything, so such a replacement would otherwise go unnoticed.
/// </summary>
public sealed class SecurityRegistrationCheck(IServiceScopeFactory scopes) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        Require<ICurrentUser, PrincipalCurrentUser>(services);
        Require<IPermissions, PrincipalPermissions>(services);
        Require<IPageActionAuthorizer, PermissionActionAuthorizer>(services);
        Require<IAdminCenterAccess, PlatformAdminCenterAccess>(services);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static void Require<TService, TExpected>(IServiceProvider services) where TService : class
    {
        var actual = services.GetService<TService>();
        if (actual is not TExpected)
            throw new InvalidOperationException(
                $"{typeof(TService).Name} is {actual?.GetType().FullName ?? "not registered"} instead of {typeof(TExpected).FullName}: a registration after AddDotFoundrySecurity replaced it, so permissions would not be checked. ({SecurityHardeningErrors.SecurityReplaced})");
    }
}
