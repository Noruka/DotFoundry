namespace DotFoundry.Data;

/// <summary>
/// Encryption of <c>[Secret]</c> fields in the database: the column stores
/// <c>dfs1:</c> followed by the text protected with the instance's Data Protection keys (the same as the cookies,
/// in <c>DOTFOUNDRY_KEYS_PATH</c>). The runtime supplies the functions at startup (<see cref="Use"/>); a value without the
/// prefix (one saved before the field was marked) is read as is and encrypted when saved again.
/// </summary>
public static class SecretValues
{
    public const string Prefix = "dfs1:";

    private static readonly List<(Func<string, string> Protect, Func<string, string> Unprotect)> Registered = [];

    /// <summary>
    /// The instance's encryption functions (Data Protection, fixed purpose). The last registered one still alive wins:
    /// disposing the returned object removes it (tests run several hosts in the same process, and a closed one has its
    /// Data Protection disposed).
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
