using System.Text.Json;

namespace DotFoundry.Cli.Debugging;

/// <summary>
/// <c>dotnet dotfoundry debug &lt;file.dfsnap&gt;</c>: prints what a snapshot recorded (executions, lines, exceptions, SQL).
/// With <c>--dap</c> it is the debug adapter that VS Code starts to replay a snapshot or attach to a live sandbox session
/// (<see cref="ReplayAdapter"/>), talking over standard input and output.
/// </summary>
public static class DebugCommand
{
    public static void Usage(TextWriter output)
    {
        output.WriteLine("Usage: dotnet dotfoundry debug <file.dfsnap>   Prints what the snapshot recorded.");
        output.WriteLine("       dotnet dotfoundry debug --dap           Debug adapter for VS Code (the DotFoundry extension starts it).");
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        if (args is ["--dap"])
        {
            await new ReplayAdapter(Console.OpenStandardInput(), Console.OpenStandardOutput()).RunAsync(cancellationToken);
            return 0;
        }
        if (args is not [var path] || path.StartsWith('-'))
            throw new CliException(CliErrors.InvalidArguments, Texts.T("Say which .dfsnap file to read: dotnet dotfoundry debug <file.dfsnap>."));
        if (!File.Exists(path))
            throw new CliException(CliErrors.DebugFailed, Texts.T("The file '{0}' does not exist.", path));
        Summary(Snapshot.Read(path), output);
        return 0;
    }

    /// <summary>One block per execution: where it came from, how many lines it recorded, its exceptions and SQL commands.</summary>
    public static void Summary(Snapshot snapshot, TextWriter output)
    {
        var session = snapshot.Manifest.TryGetProperty("session", out var value) ? value : default;
        output.WriteLine(Texts.T("Environment {0}, DotFoundry {1}.", snapshot.Environment, Snapshot.Text(snapshot.Manifest, "platformVersion") ?? "?"));
        if (session.ValueKind == JsonValueKind.Object)
            output.WriteLine(Texts.T("Session {0} by {1}: {2}.", Snapshot.Text(session, "description") ?? "", Snapshot.Text(session, "owner") ?? "", Snapshot.Text(session, "status") ?? ""));
        output.WriteLine(Texts.T("{0} execution(s), {1} event(s).", snapshot.Executions, snapshot.Events.Count));
        if (snapshot.Truncated)
            output.WriteLine(Texts.T("The recording was truncated: it reached its limit of events before the session closed."));
        if (Snapshot.Text(snapshot.Manifest, "failure") is { Length: > 0 } failure)
            output.WriteLine(Texts.T("The recording failed: {0}", failure));

        foreach (var execution in snapshot.Events.GroupBy(Snapshot.Execution).OrderBy(g => g.Key))
        {
            var start = execution.FirstOrDefault(e => Snapshot.Kind(e) == "start");
            output.WriteLine();
            output.WriteLine($"#{execution.Key} {Snapshot.Text(start, "origin") ?? "?"} {Snapshot.Text(start, "entry") ?? ""} ({Snapshot.Text(start, "user") ?? ""})".TrimEnd());
            var hits = execution.Where(e => Snapshot.Kind(e) == "hit").ToList();
            output.WriteLine("  " + Texts.T("{0} line(s) in {1} method(s).", hits.Count, hits.Select(h => h.GetProperty("method").GetInt32()).Distinct().Count()));
            foreach (var e in execution)
            {
                switch (Snapshot.Kind(e))
                {
                    case "exception":
                        var where = e.TryGetProperty("frames", out var frames) && frames.GetArrayLength() > 0 ? Frame(frames[0]) : "";
                        output.WriteLine($"  ! {Snapshot.Text(e, "type")}: {Snapshot.Text(e, "message")} {where}".TrimEnd());
                        break;
                    case "sql":
                        output.WriteLine($"  SQL {OneLine(Snapshot.Text(e, "command") ?? "")}");
                        break;
                }
            }
            if (!execution.Any(e => Snapshot.Kind(e) == "end"))
                output.WriteLine("  " + Texts.T("(did not finish while the session was open)"));
        }
    }

    private static string Frame(JsonElement frame)
    {
        var file = Snapshot.Text(frame, "file");
        var line = frame.TryGetProperty("line", out var l) ? l.GetInt32() : 0;
        return file is null ? $"at {Snapshot.Text(frame, "method")}" : $"at {Path.GetFileName(file)}:{line}";
    }

    private static string OneLine(string text)
    {
        var line = string.Join(' ', text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
        return line.Length > 160 ? line[..157] + "…" : line;
    }
}
