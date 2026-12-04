using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// Deletes the attachments of deleted rows in the same save. The runtime implements it with the environment's file
/// table (<c>dotfoundry.stored_file</c>) and the factory sets it in <see cref="PlatformDbContext.Attachments"/>.
/// Without it, orphaned attachments are collected by the daily storage cleanup.
/// </summary>
public interface IRecordAttachments
{
    /// <summary>Marks the attachments of <paramref name="deleted"/> for deletion in <paramref name="context"/>.</summary>
    Task OnDeletingAsync(PlatformDbContext context, IReadOnlyList<TableEntity> deleted, CancellationToken cancellationToken);
}
