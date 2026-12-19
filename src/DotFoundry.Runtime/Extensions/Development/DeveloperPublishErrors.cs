namespace DotFoundry.Runtime.Extensions.Development;

/// <summary>Error codes for publishing extensions from the developer's machine (range <c>DF0520</c>–<c>DF0529</c>).</summary>
public static class DeveloperPublishErrors
{
    /// <summary>A developer token for, or a publish to, an environment that is not a sandbox.</summary>
    public const string NotSandbox = "DF0520";

    /// <summary>The developer token is missing, unknown, expired, for another environment, or its owner is no longer a super administrator.</summary>
    public const string TokenRejected = "DF0521";
}
