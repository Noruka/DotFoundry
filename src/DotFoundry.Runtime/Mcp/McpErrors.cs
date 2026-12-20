namespace DotFoundry.Runtime.Mcp;

/// <summary>Codes of the environment's MCP server (range <c>DF0620</c>–<c>DF0629</c>).</summary>
public static class McpErrors
{
    /// <summary>A tool call names a tool the server does not have (a JSON-RPC error, not a tool result).</summary>
    public const string UnknownTool = "DF0620";

    /// <summary>A tool call has a missing, unknown or wrongly typed argument.</summary>
    public const string InvalidArguments = "DF0621";

    /// <summary>The environment has several companies and the call does not say which one.</summary>
    public const string CompanyRequired = "DF0622";

    /// <summary>The <c>company</c> argument is neither the name nor the id of a company of the environment.</summary>
    public const string UnknownCompany = "DF0623";
}
