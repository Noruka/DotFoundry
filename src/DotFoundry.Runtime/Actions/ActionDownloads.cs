using System.Collections.Concurrent;
using System.Security.Cryptography;
using DotFoundry.Pages;

namespace DotFoundry.Runtime.Actions;

/// <summary>
/// Los archivos que una acción entrega al navegador (<see cref="ActionContext.Download"/>, 19/10/2026): quedan en memoria
/// unos minutos bajo un vale aleatorio, para una sola descarga del mismo usuario. La UI navega a la descarga con el vale
/// (<c>/{tenant}/{entorno}/downloads/{vale}</c>); nada se escribe en el almacenamiento ni en la base de datos.
/// </summary>
public sealed class ActionDownloads(TimeProvider time)
{
    /// <summary>Cuánto espera un archivo a que el navegador lo pida.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>La ruta de la descarga, relativa al entorno.</summary>
    public const string Path = "/downloads";

    private sealed record Entry(ActionFile File, Guid UserId, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Guarda el archivo para <paramref name="userId"/> y devuelve su dirección, relativa a la base del entorno.</summary>
    public string Issue(ActionFile file, Guid userId)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _entries.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
            _entries.TryRemove(expired, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _entries[token] = new Entry(file, userId, now + Lifetime);
        return $"{Path.TrimStart('/')}/{token}";
    }

    /// <summary>El archivo del vale, una sola vez y solo para quien lo pidió; null si no existe, caducó o es de otro.</summary>
    public ActionFile? Redeem(string token, Guid userId)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.UserId != userId) return null;
        if (!_entries.TryRemove(token, out _) || entry.Expires <= time.GetUtcNow()) return null;
        return entry.File;
    }
}
