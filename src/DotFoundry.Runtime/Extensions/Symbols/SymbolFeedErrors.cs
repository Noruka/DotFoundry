namespace DotFoundry.Runtime.Extensions.Symbols;

/// <summary>Error codes for debugging and an environment's symbol feed (range <c>DF0430</c>–<c>DF0439</c>).</summary>
public static class SymbolFeedErrors
{
    /// <summary>Warning on validation: an assembly of the package has no symbols (PDB), so it cannot be debugged.</summary>
    public const string MissingSymbols = "DF0430";

    /// <summary>The API client cannot use the environment's symbol feed: it may not open the Symbol packages page.</summary>
    public const string FeedNotAllowed = "DF0431";
}
