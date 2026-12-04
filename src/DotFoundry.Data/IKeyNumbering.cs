using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// Quien da valor a los campos de la clave numerados con una serie (<see cref="NumberSeriesAttribute"/>) al insertar: lo
/// implementa el runtime con las series numéricas del entorno y lo fija la factoría en <see cref="PlatformDbContext.Numbering"/>.
/// Sin él, esos campos se escriben a mano.
/// </summary>
public interface IKeyNumbering
{
    /// <summary>Al añadir la fila con <c>IDataContext.Add</c>: numera ya los campos vacíos (dos filas nuevas no chocan en el rastreo).</summary>
    void Assign(PlatformDbContext context, TableEntity entity, TableMetadata table);

    /// <summary>Al guardar una fila nueva, antes de <c>OnInsert</c>: numera los campos vacíos y comprueba los escritos a mano.</summary>
    Task BeforeInsertAsync(PlatformDbContext context, TableEntity entity, TableMetadata table, CancellationToken cancellationToken);
}
