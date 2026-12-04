using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime;

/// <summary>Another session changed the record while it was being worked on (<c>DF0382</c>); the API returns it as 412.</summary>
public sealed class ConcurrentChangeException(string message, Exception inner) : PlatformException(message)
{
    public Exception Cause { get; } = inner;
}

/// <summary>
/// An unforeseen error in extension or platform code (<c>DF0381</c>): the user sees a message with
/// <see cref="ErrorId"/> and the details are logged under that id. The API returns it as 500.
/// </summary>
public sealed class UnexpectedErrorException(string message, string errorId, Exception inner) : PlatformException(message)
{
    public string ErrorId { get; } = errorId;
    public Exception Cause { get; } = inner;
}

/// <summary>
/// Turns any exception from code run by a user action into a business error the UI can display: business errors pass
/// through unchanged; a concurrency conflict and PostgreSQL errors become user-facing text without internal names; the
/// rest are logged with a short id that the user sees. This way a failure in extension code does not end the session.
/// </summary>
public static class UserErrors
{
    /// <summary>
    /// The exception as a <see cref="PlatformException"/>, or null if it should propagate (a cancellation).
    /// <paramref name="what"/> names what was being done (the action, the page) for the log and the message.
    /// </summary>
    public static PlatformException? Translate(Exception exception, ILogger logger, string what)
    {
        switch (exception)
        {
            case OperationCanceledException:
                return null;
            case PlatformException platform:
                return platform;
            case DbUpdateConcurrencyException concurrency:
                return new ConcurrentChangeException(
                    T("Someone else changed this record while you were working with it. Reload it and try again.") + $" ({HardeningErrors.ConcurrentChange})", concurrency);
        }
        if (Postgres(exception) is { } postgres)
        {
            var message = postgres.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation => T("A record with the same values already exists."),
                PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation => T("The record is related to another one that does not exist or that still uses it."),
                PostgresErrorCodes.StringDataRightTruncation => T("A text is longer than its field allows."),
                PostgresErrorCodes.NotNullViolation => T("A required value is missing."),
                PostgresErrorCodes.CheckViolation => T("A value is not allowed."),
                PostgresErrorCodes.SerializationFailure => T("Another process was working with the same records. Try again."),
                // Lock timeout (lock_timeout or NOWAIT) and deadlock.
                PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected => T("We can't save your changes right now, because a record is being updated in a transaction done by another session. Try again in a moment."),
                PostgresErrorCodes.QueryCanceled => T("The database took too long to answer. Try again in a moment."),
                _ => null,
            };
            var id = ErrorId();
            logger.LogWarning(exception, "Database error {ErrorId} in {What}: {SqlState} {Constraint}.", id, what, postgres.SqlState, postgres.ConstraintName);
            return new PlatformException((message ?? T("The database rejected the change.")) + $" ({HardeningErrors.DatabaseError} · {id})");
        }
        var errorId = ErrorId();
        logger.LogError(exception, "Unexpected error {ErrorId} in {What}.", errorId, what);
        return new UnexpectedErrorException(T("Something went wrong in {0}. Error id {1}: give it to your administrator to find the details.", what, errorId)
            + $" ({HardeningErrors.UnexpectedError})", errorId, exception);
    }

    /// <summary>
    /// A lock timeout (<c>lock_timeout</c> or <c>NOWAIT</c>) or deadlock while saving <paramref name="table"/>, as a
    /// business error that names the table; null otherwise.
    /// </summary>
    public static PlatformException? Locked(Exception exception, Metadata.TableMetadata table)
        => Postgres(exception) is { SqlState: PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected }
            ? new PlatformException(T("We can't save your changes right now, because a record in table '{0}' is being updated in a transaction done by another session.", table.Caption))
            : null;

    /// <summary>A short id for finding the error in the log.</summary>
    public static string ErrorId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    private static PostgresException? Postgres(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is PostgresException postgres) return postgres;
        return null;
    }
}
