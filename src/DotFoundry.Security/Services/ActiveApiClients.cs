using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;

namespace DotFoundry.Security.Services;

/// <summary>
/// M2M client tokens last ten minutes and, while valid, are checked against the client: the token carries the client's
/// concurrency stamp (<see cref="StampClaim"/>), which changes when the secret is regenerated or its roles or
/// environments change, and disappears when the client is deleted. A different stamp invalidates the token with
/// <c>DF0394</c>. The check is cached for 30 seconds per client and <see cref="ApiClientService"/> clears it on change.
/// </summary>
public sealed class ActiveApiClients(IServiceScopeFactory scopes)
{
    public const string StampClaim = "dotfoundry:client_stamp";
    private static readonly TimeSpan Remember = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, (string? Stamp, DateTime CheckedAt)> _stamps = new(StringComparer.Ordinal);

    /// <summary>A client's current stamp.</summary>
    public static string? StampOf(object application) => (application as OpenIddictEntityFrameworkCoreApplication<Guid>)?.ConcurrencyToken;

    /// <summary>Whether the token of this client (by application id) with this stamp is still valid.</summary>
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

    /// <summary>Clears the cached check of a client that was just changed or deleted.</summary>
    public void Forget(Guid applicationId) => _stamps.TryRemove(applicationId.ToString(), out _);
}

/// <summary>API policy requirement: the token's client exists and has not changed since the token was issued.</summary>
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
