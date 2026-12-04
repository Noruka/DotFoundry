using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// El estado de autenticación de un circuito de Blazor, contrastado cada minuto con la base de datos (03/12/2026, auditoría
/// S-03): si la persona se borró, se bloqueó o cambió su sello de seguridad (contraseña, roles, código), el circuito pasa a
/// anónimo y la página la manda a iniciar sesión. Antes un circuito abierto conservaba la identidad y los permisos de
/// cuando se abrió.
/// </summary>
public sealed class RevalidatingIdentityStateProvider(ILoggerFactory loggers, IServiceScopeFactory scopes)
    : RevalidatingServerAuthenticationStateProvider(loggers)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        var principal = authenticationState.User;
        if (principal.Identity?.IsAuthenticated != true)
            return true;
        await using var scope = scopes.CreateAsyncScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>();
        var user = await signIn.ValidateSecurityStampAsync(principal);
        return user is not null && !await signIn.UserManager.IsLockedOutAsync(user);
    }
}
