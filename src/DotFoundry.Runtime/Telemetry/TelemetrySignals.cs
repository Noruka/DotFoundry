namespace DotFoundry.Runtime.Telemetry;

/// <summary>
/// The ids of the signals the platform sends about extensions. They never change meaning: dashboards and alerts are built on
/// them. Extensions cannot use the <c>DFT</c> prefix for their own events.
/// </summary>
public static class TelemetrySignals
{
    /// <summary>The prefix reserved for the platform's signals.</summary>
    public const string Prefix = "DFT";

    /// <summary>A page action (from the UI or the API) took longer than the threshold.</summary>
    public const string LongRunningAction = "DFT0001";

    /// <summary>An unexpected error (<c>DF0381</c>) in extension code; only the extension's stack lines are sent.</summary>
    public const string UnexpectedError = "DFT0002";

    /// <summary>A lock that was not released in time, a deadlock or a serialization failure (<c>DF0530</c>).</summary>
    public const string DatabaseLock = "DFT0003";

    /// <summary>A database command took longer than the threshold while extension code was running.</summary>
    public const string LongRunningQuery = "DFT0004";

    /// <summary>A job queue entry of the extension finished.</summary>
    public const string JobFinished = "DFT0005";

    /// <summary>A job queue entry of the extension failed.</summary>
    public const string JobFailed = "DFT0006";

    /// <summary>An isolated event subscriber failed and was undone (<c>DF0603</c>).</summary>
    public const string IsolatedSubscriberFailed = "DFT0007";

    /// <summary>The extension was installed in an environment.</summary>
    public const string Installed = "DFT0008";

    /// <summary>The extension was updated to another version in an environment.</summary>
    public const string Updated = "DFT0009";

    /// <summary>The extension was uninstalled from an environment.</summary>
    public const string Uninstalled = "DFT0010";

    /// <summary>Installing or updating the extension failed; the environment kept what it had.</summary>
    public const string InstallFailed = "DFT0011";

    /// <summary>A report of the extension was generated.</summary>
    public const string ReportGenerated = "DFT0012";

    /// <summary>An API subscription on a table of the extension could not notify its receiver.</summary>
    public const string WebhookFailed = "DFT0013";

    /// <summary>An agent called a tool of the environment's MCP server on an API page of the extension.</summary>
    public const string McpToolCalled = "DFT0014";
}
