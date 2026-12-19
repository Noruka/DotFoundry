namespace DotFoundry.Runtime;

/// <summary>
/// Codes of transactional resilience errors (range <c>DF0530</c>–<c>DF0539</c>): transient database failures, job retries
/// and idempotent API requests. The code goes at the end of the message; the catalog is in <c>docs/errors.md</c>.
/// </summary>
public static class ResilienceErrors
{
    /// <summary>A transient database failure (lock timeout, deadlock, serialization failure, timeout): retrying may succeed.</summary>
    public const string Transient = "DF0530";

    /// <summary>A job run failed on a transient database error and was retried without using one of its attempts.</summary>
    public const string JobRetried = "DF0531";

    /// <summary>An <c>Idempotency-Key</c> was reused with a different request.</summary>
    public const string IdempotencyMismatch = "DF0532";

    /// <summary>The first response of a repeated <c>Idempotency-Key</c> was too large to keep, so it cannot be replayed.</summary>
    public const string IdempotencyTooLarge = "DF0533";

    /// <summary>An <c>Idempotency-Key</c> header that is empty, too long or has characters outside printable ASCII.</summary>
    public const string IdempotencyInvalid = "DF0534";
}
