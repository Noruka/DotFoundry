using System.Diagnostics;

namespace DotFoundry.Cli;

/// <summary>Runs the <c>dotnet</c> CLI and captures its output.</summary>
internal static class DotnetProcess
{
    public sealed record Result(int ExitCode, string Output, string Error)
    {
        public string Combined => (Output + Error).Trim();
    }

    /// <summary>Runs <c>dotnet</c> with the arguments; <paramref name="failureCode"/> is the error when it cannot start.</summary>
    public static async Task<Result> RunAsync(IReadOnlyList<string> arguments, string failureCode, CancellationToken cancellationToken,
        string? workingDirectory = null)
    {
        // When running as a dotnet tool, DOTNET_HOST_PATH is the dotnet executable running it.
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host : "dotnet";
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (workingDirectory is not null)
            start.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new CliException(failureCode, Texts.T("Could not run dotnet: {0}", dotnet));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new CliException(failureCode, Texts.T("Could not run dotnet: {0}", ex.Message));
        }
        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return new Result(process.ExitCode, await stdout, await stderr);
        }
    }
}
