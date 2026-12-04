using System.Security.Cryptography;

namespace DotFoundry.UI.Services;

/// <summary>
/// Las filas con las que se abre un informe desde una lista (la selección), guardadas en el circuito bajo un vale corto
/// para no llevar cientos de SystemId en la dirección (13/11/2026): <c>reports/{nombre}?records={vale}</c>. Desde una ficha
/// la fila va en la dirección (<c>?record={id}</c>), que sí se puede compartir. Por ámbito (el circuito); se pierde al recargar.
/// </summary>
public sealed class ReportLaunches
{
    /// <summary>Cuántas filas seleccionadas se pasan como mucho; más, y el informe se filtra en su petición.</summary>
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
