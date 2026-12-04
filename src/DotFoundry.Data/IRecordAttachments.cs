using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// Quien borra los adjuntos de las filas que se borran, en el mismo guardado: lo implementa el runtime con la tabla de
/// archivos del entorno (<c>dotfoundry.stored_file</c>) y lo fija la factoría en <see cref="PlatformDbContext.Attachments"/>.
/// Sin él, los adjuntos huérfanos los recoge la limpieza diaria del almacenamiento.
/// </summary>
public interface IRecordAttachments
{
    /// <summary>Marca para borrar en <paramref name="context"/> los adjuntos de <paramref name="deleted"/>.</summary>
    Task OnDeletingAsync(PlatformDbContext context, IReadOnlyList<TableEntity> deleted, CancellationToken cancellationToken);
}
