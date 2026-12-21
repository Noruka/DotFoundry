using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions.Development;

/// <summary>Who a valid developer token acts as, and where.</summary>
public sealed record DeveloperTokenIdentity(Guid TokenId, Guid UserId, string CustomerCode, string Environment, string? PublicKey = null);

/// <summary>
/// <c>DotFoundry:DeveloperPublish</c>: how long a developer token lasts and whether publishing needs a sandbox in its own
/// container. A sandbox inside the main instance runs the published code next to every other environment.
/// </summary>
public sealed class DeveloperPublishOptions
{
    public const string Section = "DotFoundry:DeveloperPublish";

    /// <summary>Hours a new token lasts (1 to <see cref="DeveloperTokens.MaxHours"/>).</summary>
    public int TokenHours { get; set; } = DeveloperTokens.DefaultHours;

    /// <summary>
    /// Refuse publishing to a sandbox that runs inside the main instance (<c>DF0633</c>). Null: required when this
    /// instance can start environment containers.
    /// </summary>
    public bool? RequireIsolatedSandbox { get; set; }
}

/// <summary>
/// The developer tokens of the control plane (<see cref="DeveloperToken"/>): <c>dotnet dotfoundry publish</c> gets one
/// by signing in through the browser (<see cref="AuthorizePath"/>, a one-time code with PKCE sent back to a loopback
/// address) and uses it to upload and install extensions in that sandbox. Only the SHA-256 of a token is stored. A token
/// stops working when it expires, when it is deleted, or when the environment is no longer a sandbox; the authentication
/// handler also checks that its owner is still a super administrator and that each request carries a proof signed by
/// the key the token was issued to (<see cref="DeveloperProof"/>).
/// </summary>
public sealed class DeveloperTokens(EnvironmentRegistry registry, IServiceScopeFactory scopes, TimeProvider time,
    DeveloperPublishOptions? options = null, Hosting.HostingOptions? hosting = null, IDeveloperTokenEvents? events = null)
{
    /// <summary>Every token starts with this, so it is recognized in a header or a leaked file.</summary>
    public const string Prefix = "dfdev_";

    /// <summary>The claim the authentication handler adds with the token id: the publish endpoints require it.</summary>
    public const string TokenClaim = "dotfoundry:developer_token";

    public const int DefaultHours = 8;
    public const int MaxHours = 7 * 24;

    /// <summary>How long tokens issued now last.</summary>
    public TimeSpan Lifetime => TimeSpan.FromHours(Math.Clamp(options?.TokenHours ?? DefaultHours, 1, MaxHours));

    /// <summary>The screen where a signed-in super administrator lets the command line publish to a sandbox.</summary>
    public const string AuthorizePath = "/account/developer-authorize";

    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<string, PendingAuthorization> _codes = new(StringComparer.Ordinal);

    private sealed record PendingAuthorization(Guid UserId, string UserName, string Environment, string RedirectUri, string CodeChallenge, DateTimeOffset ExpiresAt);

    /// <summary>
    /// Throws <c>DF0633</c> when publishing needs an isolated sandbox and this one runs inside the main instance.
    /// </summary>
    public void RequireIsolation(IEnvironmentDescriptor environment)
    {
        var required = options?.RequireIsolatedSandbox ?? hosting?.CanStartContainers == true;
        // In an environment's own container (a worker) the sandbox is isolated by definition.
        if (required && hosting?.IsWorker != true && environment is not RemoteEnvironment { Hosting: ControlPlane.EnvironmentHosting.Container })
            throw new PlatformException(T("{0} runs inside the main instance: on this instance extensions are only published from the command line to sandboxes in their own container. Move it to a container in the Admin center. ({1})",
                environment.Name, Security.SecurityHardeningErrors.SandboxNotIsolated));
    }

    /// <summary>
    /// Only a loopback <c>http</c> address on this machine receives the code: the command line listens there, and a page
    /// on the internet cannot.
    /// </summary>
    public static bool IsLoopback(string? redirectUri)
        => Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback
           && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    /// <summary>
    /// The one-time code that the signed-in user's approval sends to the command line; it is redeemed with the PKCE
    /// verifier at <c>/{tenant}/{environment}/_dev/token</c> within two minutes.
    /// </summary>
    public string Authorize(Guid userId, string userName, string environment, string redirectUri, string codeChallenge)
    {
        var runtime = registry.Describe(environment);
        if (runtime is null || runtime.IsControlPlane)
            throw new PlatformException(T("The environment '{0}' does not exist.", environment));
        RequireSandbox(runtime);
        RequireIsolation(runtime);
        if (!IsLoopback(redirectUri))
            throw new PlatformException(T("The command line must listen on a loopback address (http://127.0.0.1)."));
        if (string.IsNullOrWhiteSpace(codeChallenge) || codeChallenge.Length is < 43 or > 128)
            throw new PlatformException(T("The request has no valid PKCE challenge."));
        var now = time.GetUtcNow();
        foreach (var (key, stale) in _codes)
            if (stale.ExpiresAt <= now)
                _codes.TryRemove(key, out _);
        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _codes[code] = new PendingAuthorization(userId, userName, runtime.Name, redirectUri, codeChallenge, now + CodeLifetime);
        return code;
    }

    /// <summary>
    /// Exchanges a code from <see cref="Authorize"/> for a new token, once: the verifier must match the challenge, and
    /// the redirect address and the environment must be the ones approved. Null when anything does not match.
    /// </summary>
    public async Task<(DeveloperToken Row, string Token)?> RedeemAsync(string? code, string? verifier, string? redirectUri, string environment, string? description,
        string? publicKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(verifier) || !DeveloperProof.IsPublicKey(publicKey) || !_codes.TryRemove(code, out var pending))
            return null;
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (pending.ExpiresAt <= time.GetUtcNow()
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(pending.CodeChallenge))
            || !string.Equals(pending.RedirectUri, redirectUri, StringComparison.Ordinal)
            || !string.Equals(pending.Environment, environment, StringComparison.OrdinalIgnoreCase))
            return null;
        return await CreateAsync(pending.UserId, pending.UserName, pending.Environment, description, Lifetime, publicKey, cancellationToken);
    }

    /// <summary>
    /// Creates a token for the user and the sandbox, bound to <paramref name="publicKey"/> (null: a token without proof,
    /// which the authentication handler refuses); returns the row and the token, which is not stored.
    /// </summary>
    public async Task<(DeveloperToken Row, string Token)> CreateAsync(Guid userId, string userName, string environment, string? description, TimeSpan lifetime,
        string? publicKey = null, CancellationToken cancellationToken = default)
    {
        var runtime = registry.Describe(environment);
        if (runtime is null || runtime.IsControlPlane)
            throw new PlatformException(T("The environment '{0}' does not exist.", environment));
        RequireSandbox(runtime);
        var token = Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var row = new DeveloperToken
        {
            SystemId = Guid.NewGuid(),
            Description = string.IsNullOrWhiteSpace(description) ? runtime.Name : description.Trim(),
            UserId = userId,
            UserName = userName,
            CustomerCode = runtime.CustomerCode,
            Environment = runtime.Name,
            Prefix = token[..(Prefix.Length + 6)],
            TokenHash = Hash(token),
            ExpiresAt = time.GetUtcNow() + TimeSpan.FromTicks(Math.Clamp(lifetime.Ticks, TimeSpan.FromHours(1).Ticks, TimeSpan.FromHours(MaxHours).Ticks)),
            PublicKey = publicKey,
        };
        await WriteAsync(context =>
        {
            context.Add(row);
            return Task.CompletedTask;
        }, cancellationToken);
        if (events is not null)
            await events.IssuedAsync(row, cancellationToken);
        return (row, token);
    }

    public async Task<IReadOnlyList<DeveloperToken>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = registry.ControlPlane.CreateScope(scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        return await context.Set<DeveloperToken>().AsNoTracking().OrderBy(t => t.ExpiresAt).ToListAsync(cancellationToken);
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => DeleteWhereAsync(t => t.SystemId == id, cancellationToken);

    public Task DeleteWhereAsync(System.Linq.Expressions.Expression<Func<DeveloperToken, bool>> which, CancellationToken cancellationToken = default)
        => WriteAsync(async context => context.RemoveRange(await context.Set<DeveloperToken>().Where(which).ToListAsync(cancellationToken)), cancellationToken);

    /// <summary>
    /// The identity of a token sent to <c>/{tenant}/{environment}/…</c>, or null if it is unknown, expired, for another
    /// environment, or the environment is not a sandbox. Records when it was last used.
    /// </summary>
    public async Task<DeveloperTokenIdentity?> ValidateAsync(string? token, string? tenant, string? environment, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token) || !token.StartsWith(Prefix, StringComparison.Ordinal) || token.Length > 200
            || string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(environment))
            return null;
        var runtime = registry.Describe(environment);
        if (runtime is null || runtime.IsControlPlane || runtime.Type != EnvironmentType.Sandbox
            || !string.Equals(runtime.CustomerCode, tenant, StringComparison.OrdinalIgnoreCase))
            return null;
        var hash = Hash(token);
        var now = time.GetUtcNow();
        DeveloperTokenIdentity? identity = null;
        await WriteAsync(async context =>
        {
            var row = await context.Set<DeveloperToken>().FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
            if (row is null || row.ExpiresAt <= now || !string.Equals(row.Environment, runtime.Name, StringComparison.OrdinalIgnoreCase))
                return;
            identity = new DeveloperTokenIdentity(row.SystemId, row.UserId, row.CustomerCode, row.Environment, row.PublicKey);
            // A publish polls its package every second: one write a minute is enough to say the token is in use.
            if (row.LastUsedAt is not { } last || now - last > TimeSpan.FromMinutes(1))
                row.LastUsedAt = now;
        }, cancellationToken);
        return identity;
    }

    /// <summary>Throws <c>DF0520</c> unless the environment is a sandbox.</summary>
    public static void RequireSandbox(IEnvironmentDescriptor environment)
    {
        if (environment.Type != EnvironmentType.Sandbox)
            throw new PlatformException(T("Extensions are only published from the command line to sandbox environments; {0} is not one. ({1})",
                environment.Name, DeveloperPublishErrors.NotSandbox));
    }

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task WriteAsync(Func<PlatformDbContext, Task> change, CancellationToken cancellationToken)
    {
        await using var scope = registry.ControlPlane.CreateScope(scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        await change(context);
        await context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>What happens around developer tokens that other parts of the platform react to (security emails the administrators).</summary>
public interface IDeveloperTokenEvents
{
    /// <summary>A token was issued; it must not throw for a failure to tell anyone.</summary>
    Task IssuedAsync(DeveloperToken token, CancellationToken cancellationToken = default);
}

/// <summary>A deleted environment or organization takes its developer tokens with it, so a new one with the same name does not inherit them.</summary>
public sealed class DeveloperTokenLifecycle(DeveloperTokens tokens) : IEnvironmentLifecycleEvents
{
    public Task EnvironmentRegisteredAsync(string customerCode, string environmentName, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task EnvironmentDeletedAsync(string environmentName, CancellationToken cancellationToken = default)
        => tokens.DeleteWhereAsync(t => t.Environment == environmentName, cancellationToken);

    public Task OrganizationDeletedAsync(string customerCode, CancellationToken cancellationToken = default)
        => tokens.DeleteWhereAsync(t => t.CustomerCode == customerCode, cancellationToken);
}
