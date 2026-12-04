using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime;

/// <summary>Otra sesión cambió el registro mientras se trabajaba con él (<c>DF0382</c>); la API lo devuelve como 412.</summary>
public sealed class ConcurrentChangeException(string message, Exception inner) : PlatformException(message)
{
    public Exception Cause { get; } = inner;
}

/// <summary>
/// Un error no previsto en el código de una extensión o de la plataforma (<c>DF0381</c>): el usuario ve un mensaje con
/// <see cref="ErrorId"/> y el detalle queda en el registro con ese id. La API lo devuelve como 500.
/// </summary>
public sealed class UnexpectedErrorException(string message, string errorId, Exception inner) : PlatformException(message)
{
    public string ErrorId { get; } = errorId;
    public Exception Cause { get; } = inner;
}

/// <summary>
/// Convierte cualquier excepción del código que corre por una acción del usuario (03/12/2026, hallazgo 4 y 16 del informe
/// de solidez) en un error de negocio que la interfaz sabe pintar: los de negocio pasan tal cual; un conflicto de
/// concurrencia y los errores de PostgreSQL se traducen a un texto para el usuario, sin nombres internos; el resto se
/// registra con un id corto y el usuario ve ese id. Así un fallo del código de una extensión no cierra la sesión.
/// </summary>
public static class UserErrors
{
    /// <summary>
    /// La excepción como <see cref="PlatformException"/>, o null si debe seguir su camino (una cancelación). <paramref name="what"/>
    /// nombra lo que se estaba haciendo (la acción, la página) para el registro y el mensaje.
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
                // Bloqueo agotado (lock_timeout o NOWAIT) e interbloqueo (03/12/2026).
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
    /// Un bloqueo agotado (<c>lock_timeout</c> o <c>NOWAIT</c>) o un interbloqueo al guardar <paramref name="table"/>
    /// (03/12/2026), como error de negocio que nombra la tabla; null si no es eso.
    /// </summary>
    public static PlatformException? Locked(Exception exception, Metadata.TableMetadata table)
        => Postgres(exception) is { SqlState: PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected }
            ? new PlatformException(T("We can't save your changes right now, because a record in table '{0}' is being updated in a transaction done by another session.", table.Caption))
            : null;

    /// <summary>Un id corto para buscar el error en el registro.</summary>
    public static string ErrorId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    private static PostgresException? Postgres(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is PostgresException postgres) return postgres;
        return null;
    }
}
