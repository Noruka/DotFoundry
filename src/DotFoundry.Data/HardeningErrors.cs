namespace DotFoundry.Data;

/// <summary>
/// Codes of runtime hardening errors (range <c>DF0380</c>–<c>DF0389</c>): they are not raised by the metadata
/// compiler but by the platform when extension code or an operation goes out of bounds. The code goes at the end of
/// the message; the catalog is in <c>docs/errores.md</c>.
/// </summary>
public static class HardeningErrors
{
    /// <summary>The "after" subscribers of a save keep feeding back into each other endlessly.</summary>
    public const string SaveCascade = "DF0380";

    /// <summary>An unexpected error in extension code (action, trigger, page variable); carries an id to find it in the log.</summary>
    public const string UnexpectedError = "DF0381";

    /// <summary>Another session changed the record while an action was modifying it.</summary>
    public const string ConcurrentChange = "DF0382";

    /// <summary>A database error in an action (constraint, type, timeout) that no rule translates.</summary>
    public const string DatabaseError = "DF0383";

    /// <summary>A bulk operation exceeds its maximum number of rows.</summary>
    public const string TooManyRows = "DF0384";

    /// <summary>No longer raised (the job queue does not pick up an in-process entry again). Reserved.</summary>
    public const string JobOverlap = "DF0385";

    /// <summary>An extension job exceeded its maximum run time and was cancelled.</summary>
    public const string JobTimeout = "DF0386";

    /// <summary>An API client exceeded its request limit (429).</summary>
    public const string RateLimited = "DF0387";

    /// <summary>The backup of a production environment before updating an extension failed: the update is not performed.</summary>
    public const string SnapshotFailed = "DF0388";
}
