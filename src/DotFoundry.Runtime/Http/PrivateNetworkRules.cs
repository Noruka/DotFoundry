using System.Net;
using System.Net.Sockets;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Api.Webhooks;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Http;

/// <summary>One parsed entry of the private network allow-list: a host name (or <c>*.</c> suffix), an address or a CIDR range.</summary>
public sealed class PrivateNetworkEntry
{
    private PrivateNetworkEntry(string text) => Text = text;

    /// <summary>The entry as written, normalized (lower case, no spaces).</summary>
    public string Text { get; }

    private string? _host;
    private bool _wildcard;
    private IPAddress? _network;
    private int _prefix;

    /// <summary>Whether the entry names this host (<c>*.example.com</c> names its subdomains, not itself).</summary>
    public bool MatchesHost(string host)
    {
        if (_host is null) return false;
        host = host.TrimEnd('.').ToLowerInvariant();
        return _wildcard ? host.EndsWith("." + _host, StringComparison.Ordinal) : host == _host;
    }

    /// <summary>Whether the address is inside the entry's address or range.</summary>
    public bool Contains(IPAddress address) => _network is not null && InRange(_network, _prefix, Normalize(address));

    /// <summary>Reads an entry; null with the reason if it is not valid or would open an address that is never allowed.</summary>
    public static PrivateNetworkEntry? Parse(string? text, out string? error)
    {
        error = null;
        var value = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0)
        {
            error = T("Enter an IP address, a CIDR range or a host name.");
            return null;
        }
        var entry = new PrivateNetworkEntry(value);
        var slash = value.IndexOf('/');
        if (slash >= 0 || IPAddress.TryParse(value, out _))
        {
            var addressText = slash >= 0 ? value[..slash] : value;
            if (!IPAddress.TryParse(addressText, out var address))
            {
                error = T("{0} is not an IP address.", addressText);
                return null;
            }
            address = Normalize(address);
            var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            var prefix = bits;
            if (slash >= 0 && (!int.TryParse(value[(slash + 1)..], out prefix) || prefix < 0 || prefix > bits))
            {
                error = T("The range must end in /0 to /{0}.", bits);
                return null;
            }
            if (NeverAllowed.Any(n => n.Network.AddressFamily == address.AddressFamily
                && (InRange(n.Network, n.Prefix, address) || InRange(address, prefix, n.Network))))
            {
                error = T("{0} includes loopback or link-local addresses (such as the cloud metadata service), which are never allowed.", value);
                return null;
            }
            entry._network = address;
            entry._prefix = prefix;
            return entry;
        }
        var wildcard = value.StartsWith("*.", StringComparison.Ordinal);
        var host = (wildcard ? value[2..] : value).TrimEnd('.');
        if (Uri.CheckHostName(host) != UriHostNameType.Dns)
        {
            error = T("{0} is not a host name.", value);
            return null;
        }
        if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
        {
            error = T("{0} includes loopback or link-local addresses (such as the cloud metadata service), which are never allowed.", value);
            return null;
        }
        entry._host = host;
        entry._wildcard = wildcard;
        return entry;
    }

    /// <summary>
    /// Addresses no rule opens: the server itself and link-local ones, where cloud providers serve instance credentials.
    /// </summary>
    public static bool IsNeverAllowed(IPAddress address)
    {
        address = Normalize(address);
        return NeverAllowed.Any(n => n.Network.AddressFamily == address.AddressFamily && InRange(n.Network, n.Prefix, address));
    }

    private static readonly (IPAddress Network, int Prefix)[] NeverAllowed =
    [
        (IPAddress.Parse("0.0.0.0"), 8), (IPAddress.Parse("127.0.0.0"), 8), (IPAddress.Parse("169.254.0.0"), 16),
        (IPAddress.IPv6None, 128), (IPAddress.IPv6Loopback, 128), (IPAddress.Parse("fe80::"), 10),
    ];

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool InRange(IPAddress network, int prefix, IPAddress address)
    {
        if (network.AddressFamily != address.AddressFamily) return false;
        var a = network.GetAddressBytes();
        var b = address.GetAddressBytes();
        var whole = prefix / 8;
        for (var i = 0; i < whole; i++)
            if (a[i] != b[i]) return false;
        var rest = prefix % 8;
        if (rest == 0) return true;
        var mask = (byte)(0xFF << (8 - rest));
        return (a[whole] & mask) == (b[whole] & mask);
    }
}

/// <summary>
/// The private addresses one environment's extensions may call: the platform-wide entries plus the environment's own.
/// Without entries, every private address stays blocked.
/// </summary>
public sealed class PrivateNetworkPolicy(IReadOnlyList<PrivateNetworkEntry> entries)
{
    public static PrivateNetworkPolicy None { get; } = new([]);

    public IReadOnlyList<PrivateNetworkEntry> Entries => entries;

    public bool IsEmpty => entries.Count == 0;

    /// <summary>Identifies the entries, so a handler built for them is reused until they change.</summary>
    public string Fingerprint { get; } = string.Join(",", entries.Select(e => e.Text).Order(StringComparer.Ordinal));

    /// <summary>
    /// Whether a connection to <paramref name="host"/>, resolved to <paramref name="addresses"/>, may go ahead: public
    /// addresses always; private ones if the host name or every private address is listed; never loopback or link-local.
    /// </summary>
    public bool Allows(string host, IReadOnlyCollection<IPAddress> addresses)
    {
        var internalOnes = addresses.Where(WebhookAddresses.IsPrivate).ToList();
        if (internalOnes.Count == 0) return true;
        if (internalOnes.Any(PrivateNetworkEntry.IsNeverAllowed)) return false;
        return entries.Any(e => e.MatchesHost(host)) || internalOnes.All(a => entries.Any(e => e.Contains(a)));
    }
}

/// <summary>
/// The private network allow-list (<see cref="PrivateNetworkRule"/>), kept by platform staff in the Admin center: read
/// from the control plane and cached for a short while, so every process sees a change within half a minute. Singleton.
/// </summary>
public sealed class PrivateNetworkRules(EnvironmentRegistry registry, IServiceScopeFactory scopes, ILogger<PrivateNetworkRules> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private (IReadOnlyList<PrivateNetworkRule> Rules, DateTime ReadAt)? _snapshot;

    /// <summary>The entries that apply to an environment (null: only the platform-wide ones).</summary>
    public PrivateNetworkPolicy PolicyFor(string? environment)
    {
        var rules = Rules();
        if (rules.Count == 0) return PrivateNetworkPolicy.None;
        var entries = rules.Where(r => string.IsNullOrEmpty(r.Environment) || r.Environment == environment)
            .Select(r => PrivateNetworkEntry.Parse(r.Entry, out _)).OfType<PrivateNetworkEntry>().ToList();
        return entries.Count == 0 ? PrivateNetworkPolicy.None : new PrivateNetworkPolicy(entries);
    }

    /// <summary>All entries, platform-wide first.</summary>
    public async Task<IReadOnlyList<PrivateNetworkRule>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        return await context.Set<PrivateNetworkRule>().AsNoTracking()
            .OrderBy(r => r.Environment ?? "").ThenBy(r => r.Entry).ToListAsync(cancellationToken);
    }

    /// <summary>Adds or changes an entry; throws <see cref="FieldValidationException"/> (DF0516) if it is not valid.</summary>
    public async Task<PrivateNetworkRule> SaveAsync(PrivateNetworkRule values, CancellationToken cancellationToken = default)
    {
        var entry = PrivateNetworkEntry.Parse(values.Entry, out var error)
            ?? throw new FieldValidationException(nameof(PrivateNetworkRule.Entry), $"{error} ({Storage.FileStoreErrors.InvalidPrivateAddress})");
        var environment = string.IsNullOrWhiteSpace(values.Environment) ? null : values.Environment.Trim();
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        PrivateNetworkRule? saved = null;
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            if (environment is not null && !await db.Set<TenantEnvironment>().AnyAsync(e => e.Name == environment, cancellationToken))
                throw new FieldValidationException(nameof(PrivateNetworkRule.Environment), T("Environment '{0}' does not exist.", environment));
            if (await db.Set<PrivateNetworkRule>().AnyAsync(r => r.Id != values.Id && r.Entry == entry.Text && r.Environment == environment, cancellationToken))
                throw new FieldValidationException(nameof(PrivateNetworkRule.Entry), T("{0} is already in the list.", entry.Text));
            var row = values.Id == Guid.Empty ? null : await db.Set<PrivateNetworkRule>().FirstOrDefaultAsync(r => r.Id == values.Id, cancellationToken);
            if (row is null)
            {
                row = new PrivateNetworkRule { Id = values.Id == Guid.Empty ? Guid.CreateVersion7() : values.Id };
                db.Add(row);
            }
            row.Environment = environment;
            row.Entry = entry.Text;
            row.Description = string.IsNullOrWhiteSpace(values.Description) ? null : values.Description.Trim();
            saved = row;
        }, cancellationToken);
        Invalidate();
        logger.LogInformation("Private network entry {Entry} allowed for {Environment}.", entry.Text, environment ?? "every environment");
        return saved!;
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            if (await db.Set<PrivateNetworkRule>().FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } row)
                db.Remove(row);
        }, cancellationToken);
        Invalidate();
    }

    /// <summary>Forgets the cached entries, so this process applies a change at once.</summary>
    public void Invalidate() => _snapshot = null;

    private IReadOnlyList<PrivateNetworkRule> Rules()
    {
        var snapshot = _snapshot;
        if (snapshot is { } s && DateTime.UtcNow - s.ReadAt < Lifetime) return s.Rules;
        IReadOnlyList<PrivateNetworkRule> rules;
        try
        {
            rules = SyncOverAsync.Run(() => ListAsync());
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
        {
            logger.LogWarning(ex, "The private network allow-list could not be read; using the previous one.");
            rules = snapshot?.Rules ?? [];
        }
        _snapshot = (rules, DateTime.UtcNow);
        return rules;
    }

    private PlatformDbContext Control(AsyncServiceScope scope) => registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
}
