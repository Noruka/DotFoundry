using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotFoundry.Runtime.Extensibility;

namespace DotFoundry.Runtime.Debugging;

/// <summary>Session debugging settings of the instance (<c>DotFoundry:Debugging</c>).</summary>
public sealed class DebuggingOptions
{
    public const string Section = "DotFoundry:Debugging";

    /// <summary>Whether debug sessions can be opened and packages are instrumented at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The longest a debug session stays open.</summary>
    public int MaxSessionMinutes { get; set; } = 30;

    /// <summary>Open debug sessions per environment.</summary>
    public int MaxSessionsPerEnvironment { get; set; } = 5;

    /// <summary>How long a production environment stays in debug mode once turned on.</summary>
    public int DebugModeHours { get; set; } = 24;

    /// <summary>Days a snapshot is kept.</summary>
    public int SnapshotRetentionDays { get; set; } = 7;

    /// <summary>Events (lines, exceptions, SQL) a snapshot records before it is truncated.</summary>
    public int MaxEvents { get; set; } = 20_000;

    /// <summary>Size of the recorded events before the snapshot is truncated.</summary>
    public long MaxSnapshotBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>How deep objects are expanded.</summary>
    public int ValueDepth { get; set; } = 3;

    /// <summary>Items recorded per collection.</summary>
    public int ValueItems { get; set; } = 64;

    /// <summary>Characters recorded per value.</summary>
    public int ValueTextLength { get; set; } = 4096;

    /// <summary>Executions stopped at a breakpoint at the same time in one environment; further breakpoints are passed.</summary>
    public int LiveStopsPerEnvironment { get; set; } = 2;

    /// <summary>Executions stopped at a breakpoint at the same time in the whole instance.</summary>
    public int LiveStopsPerInstance { get; set; } = 10;

    /// <summary>A stopped execution goes on by itself after this long without an answer from the debugger.</summary>
    public int LiveAutoContinueMinutes { get; set; } = 10;
}

/// <summary>Error codes of session debugging (range <c>DF0430</c>–<c>DF0439</c>, shared with the symbol feed).</summary>
public static class DebugErrors
{
    /// <summary>Debugging is turned off on the instance, or the debug session is not active.</summary>
    public const string NotAvailable = "DF0432";

    /// <summary>Not allowed: another user's session without permission, or platform staff without the owner's consent.</summary>
    public const string NotAllowed = "DF0433";

    /// <summary>A production environment records nothing until debug mode is on.</summary>
    public const string DebugModeOff = "DF0434";

    /// <summary>A package assembly could not be instrumented: it runs, but cannot be debugged.</summary>
    public const string NotInstrumented = "DF0435";

    /// <summary>Only whoever opened a debug session downloads its snapshot.</summary>
    public const string SnapshotNotYours = "DF0436";

    /// <summary>A <c>DotFoundry-Debug</c> header that does not belong to the caller was ignored.</summary>
    public const string HeaderIgnored = "DF0437";

    /// <summary>The environment already has the maximum of open debug sessions.</summary>
    public const string TooManySessions = "DF0438";
}

/// <summary>Error codes of live debugging (range <c>DF0450</c>–<c>DF0459</c>).</summary>
public static class LiveDebugErrors
{
    /// <summary>A live debug session in an environment that is not a sandbox.</summary>
    public const string NotSandbox = "DF0450";

    /// <summary>A breakpoint was passed because the environment or the instance already has its maximum of stopped executions.</summary>
    public const string TooManyStops = "DF0451";

    /// <summary>The debugger could not attach: the session does not exist here, is not live or closed, or the token is wrong.</summary>
    public const string AttachRejected = "DF0452";
}

/// <summary>Records the SQL commands of executions being debugged when their session asks for it.</summary>
public sealed class DebugSqlInterceptor : DbCommandInterceptor
{
    public static readonly DebugSqlInterceptor Instance = new();

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Record(command, eventData);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Record(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Record(command, eventData);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Record(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Record(command, eventData);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Record(command, eventData);
        return ValueTask.FromResult(result);
    }

    private static void Record(DbCommand command, CommandExecutedEventData data)
    {
        if (!DebugProbe.Armed || DebugProbe.Current is not { Capture.Options.CaptureSql: true } trace)
            return;
        trace.Sql(command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => p.ParameterName), data.Duration.TotalMilliseconds);
    }
}
