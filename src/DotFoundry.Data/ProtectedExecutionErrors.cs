namespace DotFoundry.Data;

/// <summary>
/// Codes of protected execution (range <c>DF0600</c>–<c>DF0609</c>): <see cref="DotFoundry.Tables.IDataContext.TryRunAsync"/>,
/// actions that refuse commits and isolated subscribers. <c>DF0600</c> is the compiler's
/// (<c>MetadataErrorCodes.InvalidIsolatedSubscriber</c>); the catalog is in <c>docs/errors.md</c>.
/// </summary>
public static class ProtectedExecutionErrors
{
    /// <summary><c>CommitAsync</c> inside protected work: committing would make the work impossible to undo.</summary>
    public const string CommitInProtectedWork = "DF0601";

    /// <summary><c>CommitAsync</c> inside an action declared with <c>NoCommit</c>.</summary>
    public const string CommitNotAllowed = "DF0602";

    /// <summary>In the server log: an isolated subscriber failed; what it did was undone and the caller went on.</summary>
    public const string IsolatedSubscriberFailed = "DF0603";
}
