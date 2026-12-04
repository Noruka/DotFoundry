using System.Security.Cryptography;

namespace DotFoundry.UI.Services;

/// <summary>
/// The rows a report is opened with from a list (the selection), stored in the circuit under a short token so the
/// address does not carry hundreds of SystemIds: <c>reports/{name}?records={token}</c>. From a card the row goes in the
/// address (<c>?record={id}</c>), which can be shared. Scoped (the circuit); lost on reload.
/// </summary>
public sealed class ReportLaunches
{
    /// <summary>Maximum number of selected rows passed; beyond that, the report is filtered in its request.</summary>
    public const int MaxRecords = 1_000;

    private readonly Dictionary<string, IReadOnlyList<Guid>> _records = new(StringComparer.Ordinal);

    public string Put(IReadOnlyList<Guid> records)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        _records[token] = records;
        return token;
    }

    public IReadOnlyList<Guid>? Find(string? token) => token is not null && _records.TryGetValue(token, out var records) ? records : null;
}
