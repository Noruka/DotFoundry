namespace DotFoundry.Tables;

/// <summary>
/// Campo que guarda un archivo del almacenamiento del entorno (15/10/2026): la
/// columna es un <c>Guid?</c> con el identificador del archivo (<see cref="Files.IFileStorage"/>) y los bytes viven en el
/// almacenamiento (disco local o S3), no en la fila. La ficha lo edita con el control <c>File</c> (por defecto) o
/// <c>Image</c>; la lista y los FactBoxes enlazan la descarga. Un archivo que ya no referencia ningún campo lo borra la
/// limpieza diaria. En otro tipo es el error <c>DF0085</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MediaAttribute : Attribute;
