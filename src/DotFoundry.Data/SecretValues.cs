namespace DotFoundry.Data;

/// <summary>
/// Encryption of <c>[Secret]</c> fields in the database: the column stores
/// <c>dfs1:</c> followed by the text protected with the instance's Data Protection keys (the same as the cookies,
/// in <c>DOTFOUNDRY_KEYS_PATH</c>). The environment registry creates one per host and every context receives it
/// (<see cref="PlatformDbContext.Secrets"/>); a value without the prefix (one saved before the field was marked) is read as
/// is and encrypted when saved again.
/// </summary>
public sealed class SecretValues(Func<string, string> protect, Func<string, string> unprotect)
{
    public const string Prefix = "dfs1:";

    /// <summary>For contexts without encryption (package validation): the model can be built, but no secret read or written.</summary>
    internal static SecretValues Unavailable { get; } = new(_ => throw Missing(), _ => throw Missing());

    public string Protect(string value)
        => string.IsNullOrEmpty(value) || value.StartsWith(Prefix, StringComparison.Ordinal) ? value : Prefix + protect(value);

    public string Unprotect(string value)
        => value is null || !value.StartsWith(Prefix, StringComparison.Ordinal) ? value! : unprotect(value[Prefix.Length..]);

    private static InvalidOperationException Missing() => new("Secret fields need Data Protection: the platform sets it up at startup.");
}
