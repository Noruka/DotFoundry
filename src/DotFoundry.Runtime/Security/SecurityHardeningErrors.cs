namespace DotFoundry.Runtime.Security;

/// <summary>Security hardening codes (range <c>DF0630</c>–<c>DF0639</c>). The compiler does not produce them.</summary>
public static class SecurityHardeningErrors
{
    /// <summary>A registration after <c>AddDotFoundrySecurity</c> replaced the user, permission or admin center services: the host does not start.</summary>
    public const string SecurityReplaced = "DF0630";

    /// <summary>Too many failed credentials (client secret, token, developer sign-in code) from one IP address: 429 until the window passes.</summary>
    public const string CredentialAttemptsExceeded = "DF0631";

    /// <summary>A developer token request without a valid proof signed by the key the token was issued to.</summary>
    public const string DeveloperProofRejected = "DF0632";

    /// <summary>Publishing from the command line to a sandbox that runs inside the main instance while isolated sandboxes are required.</summary>
    public const string SandboxNotIsolated = "DF0633";

    /// <summary>An environment container would join a network where the Docker API is reachable: it is not started.</summary>
    public const string WorkerNetworkUnsafe = "DF0634";

    /// <summary>An embedded page link that was already opened once.</summary>
    public const string EmbedLinkUsed = "DF0635";

    /// <summary>In the server log at startup: forwarded headers are accepted from every private network because <c>DotFoundry:Proxy:KnownNetworks</c> is not set.</summary>
    public const string DefaultProxyNetworks = "DF0636";
}
