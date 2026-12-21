using System.Data.Common;
using DotFoundry.Telemetry;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DotFoundry.Runtime.Telemetry;

/// <summary>
/// Sends <see cref="TelemetrySignals.LongRunningQuery"/> when a database command takes longer than the threshold while
/// extension code runs (a <see cref="TelemetryContext"/> with an extension is open). The command text goes with it: EF Core
/// sends the values of variables as parameters, so it carries only what the code itself writes.
/// </summary>
public sealed class LongRunningQueryInterceptor : DbCommandInterceptor
{
    public static LongRunningQueryInterceptor Instance { get; } = new();

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    private static void Check(DbCommand command, CommandExecutedEventData eventData)
    {
        if (TelemetryContext.Current is not { Extension: { } extension } context || eventData.Duration < context.Hub.Options.LongRunningQuery) return;
        context.Hub.Emit(new TelemetryEvent(TelemetrySignals.LongRunningQuery,
            $"A database command took {eventData.Duration.TotalMilliseconds:0} ms in {context.Operation}.", TelemetrySeverity.Warning)
        {
            Extension = extension,
            Dimensions = new Dictionary<string, string>
            {
                ["operation"] = context.Operation,
                ["durationMs"] = ((long)eventData.Duration.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["sql"] = command.CommandText,
            },
        });
    }
}
