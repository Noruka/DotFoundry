namespace DotFoundry.Data;

/// <summary>
/// El cifrado de los campos <c>[Secret]</c> en la base de datos (03/12/2026, auditoría S-07): la columna guarda
/// <c>dfs1:</c> seguido del texto protegido con las claves de Data Protection de la instancia (las mismas que las cookies,
/// en <c>DOTFOUNDRY_KEYS_PATH</c>). El runtime le da las funciones al arrancar (<see cref="Use"/>); un valor sin el prefijo
/// (uno guardado antes de marcar el campo) se lee tal cual y se cifra al volver a guardarse.
/// </summary>
public static class SecretValues
{
    public const string Prefix = "dfs1:";

    private static readonly List<(Func<string, string> Protect, Func<string, string> Unprotect)> Registered = [];

    /// <summary>
    /// Las funciones de cifrado de la instancia (Data Protection, propósito fijo). Vale la última registrada que siga viva:
    /// al desechar lo devuelto se quita (en las pruebas hay varios hosts en el mismo proceso, y uno ya cerrado tenía su
    /// Data Protection desechado).
    /// </summary>
    public static IDisposable Use(Func<string, string> protect, Func<string, string> unprotect)
    {
        var entry = (protect, unprotect);
        lock (Registered) Registered.Add(entry);
        return new Registration(entry);
    }

    private static (Func<string, string> Protect, Func<string, string> Unprotect) Current
    {
        get
        {
            lock (Registered)
                return Registered.Count > 0 ? Registered[^1]
                    : throw new InvalidOperationException("Secret fields need Data Protection: the platform sets it up at startup.");
        }
    }

    private sealed class Registration((Func<string, string>, Func<string, string>) entry) : IDisposable
    {
        public void Dispose()
        {
            lock (Registered) Registered.Remove(entry);
        }
    }

    public static string Protect(string value)
        => string.IsNullOrEmpty(value) || value.StartsWith(Prefix, StringComparison.Ordinal) ? value
            : Prefix + Current.Protect(value);

    public static string Unprotect(string value)
        => value is null || !value.StartsWith(Prefix, StringComparison.Ordinal) ? value!
            : Current.Unprotect(value[Prefix.Length..]);
}
