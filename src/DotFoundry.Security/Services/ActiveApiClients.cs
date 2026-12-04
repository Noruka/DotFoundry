using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;

namespace DotFoundry.Security.Services;

/// <summary>
/// Los tokens de los clientes M2M duran diez minutos y, mientras valen, se contrastan con el cliente (auditoría S-13,
/// 03/12/2026): el token lleva la marca de concurrencia del cliente (<see cref="StampClaim"/>), que cambia al regenerar el
/// secreto, al cambiar sus roles o entornos, y desaparece al borrarlo. Una marca distinta deja el token sin valor con
/// <c>DF0394</c>. La comprobación se recuerda 30 segundos por cliente y <see cref="ApiClientService"/> la olvida al cambiarlo.
/// </summary>
public sealed class ActiveApiClients(IServiceScopeFactory scopes)
{
    public const string StampClaim = "dotfoundry:client_stamp";
    private static readonly TimeSpan Remember = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, (string? Stamp, DateTime CheckedAt)> _stamps = new(StringComparer.Ordinal);

    /// <summary>La marca de un cliente tal como está ahora.</summary>
    public static string? StampOf(object application) => (application as OpenIddictEntityFrameworkCoreApplication<Guid>)?.ConcurrencyToken;

    /// <summary>Si el token de este cliente (por su id de aplicación) con esta marca sigue valiendo.</summary>
    public async Task<bool> IsActiveAsync(string applicationId, string? stamp, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(stamp)) return false;
        if (!_stamps.TryGetValue(applicationId, out var known) || DateTime.UtcNow - known.CheckedAt > Remember)
        {
            await using var scope = scopes.CreateAsyncScope();
            var application = await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().FindByIdAsync(applicationId, cancellationToken);
            known = (application is null ? null : StampOf(application), DateTime.UtcNow);
            _stamps[applicationId] = known;
        }
        return string.Equals(known.Stamp, stamp, StringComparison.Ordinal);
    }

    /// <summary>Olvida lo comprobado de un cliente que acaba de cambiar o borrarse.</summary>
    public void Forget(Guid applicationId) => _stamps.TryRemove(applicationId.ToString(), out _);
}

/// <summary>Requisito de la política de la API: el cliente del token existe y no ha cambiado desde que se emitió.</summary>
public sealed class ActiveApiClientRequirement : IAuthorizationRequirement;

public sealed class ActiveApiClientHandler(ActiveApiClients clients, ILogger<ActiveApiClientHandler> logger) : AuthorizationHandler<ActiveApiClientRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ActiveApiClientRequirement requirement)
    {
        var subject = context.User.FindFirst(OpenIddictConstants.Claims.Subject)?.Value;
        if (subject is not null && await clients.IsActiveAsync(subject, context.User.FindFirst(ActiveApiClients.StampClaim)?.Value))
        {
            context.Succeed(requirement);
            return;
        }
        logger.LogWarning("{Code}: the token of API client {Client} belongs to a client that was deleted or changed.", AuthenticationErrors.ClientRevoked, subject);
        context.Fail(new AuthorizationFailureReason(this, $"The API client was deleted or changed after the token was issued. ({AuthenticationErrors.ClientRevoked})"));
    }
}
