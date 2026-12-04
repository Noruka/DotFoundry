namespace DotFoundry.Tables;

/// <summary>
/// Field that stores a file from the environment's storage: the column is a <c>Guid?</c> with the file identifier
/// (<see cref="Files.IFileStorage"/>) and the bytes live in storage (local disk or S3), not in the row. The card edits it
/// with the <c>File</c> control (default) or <c>Image</c>; lists and FactBoxes link to the download. A file no longer
/// referenced by any field is deleted by the daily cleanup. On another type it is error <c>DF0085</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MediaAttribute : Attribute;
