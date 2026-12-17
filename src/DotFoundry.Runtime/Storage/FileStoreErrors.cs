namespace DotFoundry.Runtime.Storage;

/// <summary>File storage provider and migration error codes (<c>DF0510</c>–<c>DF0519</c>; <c>DF0515</c> is the compiler's).</summary>
public static class FileStoreErrors
{
    /// <summary>A store that is not available: its extension is not installed or not loaded in this process.</summary>
    public const string Unavailable = "DF0510";
    /// <summary>A store's settings are missing a required value or do not work (the connection test failed).</summary>
    public const string InvalidSettings = "DF0511";
    /// <summary>Uninstalling an extension whose store an environment uses or that still holds files.</summary>
    public const string InUse = "DF0512";
    /// <summary>Changing the store while a file migration of the environment is pending or running.</summary>
    public const string MigrationRunning = "DF0513";
    /// <summary>A moved file did not arrive intact (size or SHA-256 differ); it stays in its old store.</summary>
    public const string VerificationFailed = "DF0514";
    /// <summary>An entry of the private address allow-list is not an IP address, a CIDR range or a host name.</summary>
    public const string InvalidPrivateAddress = "DF0516";
    /// <summary>Copying or deleting an environment whose files are in an extension's store that does not run in this process.</summary>
    public const string NotHere = "DF0517";
}
