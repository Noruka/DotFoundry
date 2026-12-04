using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// Assigns values to key fields numbered with a number series (<see cref="NumberSeriesAttribute"/>) on insert. The
/// runtime implements it with the environment's number series and the factory sets it in <see cref="PlatformDbContext.Numbering"/>.
/// Without it, those fields are filled in by hand.
/// </summary>
public interface IKeyNumbering
{
    /// <summary>When the row is added with <c>IDataContext.Add</c>: numbers the empty fields now (so two new rows do not collide in the change tracker).</summary>
    void Assign(PlatformDbContext context, TableEntity entity, TableMetadata table);

    /// <summary>When a new row is saved, before <c>OnInsert</c>: numbers the empty fields and checks the manually entered ones.</summary>
    Task BeforeInsertAsync(PlatformDbContext context, TableEntity entity, TableMetadata table, CancellationToken cancellationToken);
}
