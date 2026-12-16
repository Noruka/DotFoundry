namespace DotFoundry.Metadata;

/// <summary>
/// Compiles the tables declared in the SDK (the metadata tables) as tables of the extension whose assembly carries it. Only
/// the platform's system extension does, so the tables belong to its schema while extensions can reference their classes.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
internal sealed class IncludeSdkTablesAttribute : Attribute;
