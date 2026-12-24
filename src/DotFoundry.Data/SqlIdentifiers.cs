namespace DotFoundry.Data;

/// <summary>
/// Quoting for the names a hand-written statement carries: PostgreSQL takes values as parameters, but not identifiers, and
/// role and database statements take no parameters at all.
/// </summary>
public static class SqlIdentifiers
{
    /// <summary>A quoted identifier: <c>customer</c> becomes <c>"customer"</c>.</summary>
    public static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>A quoted name with its schema: <c>"acme"."customer"</c>.</summary>
    public static string Quote(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

    /// <summary>A quoted text, only for statements that take no parameters.</summary>
    public static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
}
