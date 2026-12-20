using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// <see cref="IDataContext.TryRunAsync"/>: work that can fail without failing its caller. Undoing it takes two halves:
/// PostgreSQL goes back to a savepoint taken before the work, and the context gets back what it tracked then (each row's
/// state and values, the rows the work deleted and saved, without the rows it added), plus the change log entries,
/// commit callbacks, locked tables and permission checks the work left.
/// </summary>
internal static class ProtectedWork
{
    public static async Task<RunResult> RunAsync(PlatformDbContext context, Func<Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        // What was pending before belongs to the caller: written now, it stays out of what a failure undoes. Inside a save
        // (an isolated subscriber of an "after" event raised during it) nothing can be written, and the snapshot covers it.
        if (context.SavingDepth == 0 && context.ChangeTracker.HasChanges())
            await context.SaveChangesAsync(cancellationToken);

        // A context without a transaction (a hand-made one) gets one for the work.
        var own = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var transaction = context.Database.CurrentTransaction!;
        var savepoint = $"df_protected_{context.ProtectedDepth}";
        var snapshot = Snapshot.Take(context);
        await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        context.ProtectedDepth++;
        try
        {
            await work();
            // What the work changed is written inside the protected part, so a failure writing it is undone too.
            if (context.SavingDepth == 0 && context.ChangeTracker.HasChanges())
                await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            context.ProtectedDepth--;
            try
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            }
            catch
            {
                // The transaction itself is gone (a lost connection): nothing can be undone here, the caller fails.
                if (own is not null) await own.DisposeAsync();
                throw;
            }
            snapshot.Restore(context);
            if (own is not null) await own.DisposeAsync();
            if (ex is OperationCanceledException || context.ProtectedErrors?.IsTransient(ex) == true)
                throw;
            return new RunResult(ex as PlatformException ?? context.ProtectedErrors?.Translate(ex)
                ?? new PlatformException(T("Something went wrong in protected work: {0}", ex.GetType().Name)));
        }
        context.ProtectedDepth--;
        await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
        if (own is not null)
        {
            await own.CommitAsync(cancellationToken);
            await own.DisposeAsync();
        }
        return RunResult.Success;
    }

    /// <summary>What the context tracked before the work, to put it back if the work fails.</summary>
    private sealed class Snapshot
    {
        private readonly List<Entry> _entries = [];
        private int _staged;
        private int _pending;
        private int _afterCommit;
        private bool _wrote;
        private Type[] _locked = [];
        private KeyValuePair<TableEntity, Security.TablePermission>[] _approved = [];

        private sealed record Entry(object Entity, EntityState State, PropertyValues Current, PropertyValues? Original, string[] Modified, bool? Persisted);

        public static Snapshot Take(PlatformDbContext context)
        {
            var snapshot = new Snapshot
            {
                _staged = context.ChangeLogBuffer.Staged.Count,
                _pending = context.ChangeLogBuffer.Pending.Count,
                _afterCommit = context.AfterCommitCount,
                _wrote = context.WroteInTransaction,
                _locked = [.. context.LockedTables],
                _approved = [.. context.Approved],
            };
            foreach (var entry in context.ChangeTracker.Entries())
            {
                snapshot._entries.Add(new Entry(entry.Entity, entry.State, entry.CurrentValues.Clone(),
                    entry.State == EntityState.Added ? null : entry.OriginalValues.Clone(),
                    entry.State == EntityState.Modified ? [.. entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name)] : [],
                    (entry.Entity as TableExtension)?.IsPersisted));
            }
            return snapshot;
        }

        public void Restore(PlatformDbContext context)
        {
            var tracker = context.ChangeTracker;
            var detect = tracker.AutoDetectChangesEnabled;
            tracker.AutoDetectChangesEnabled = false;
            try
            {
                // Everything is detached and attached again as it was: the work may have added rows, deleted and saved others
                // (EF detaches them) or changed a key, which a tracked row cannot take back in place.
                var known = _entries.Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
                foreach (var entry in tracker.Entries().ToList())
                {
                    if (entry.Entity is TableExtension { IsPersisted: true } companion && !known.Contains(companion))
                        companion.IsPersisted = false;
                    entry.State = EntityState.Detached;
                }
                foreach (var saved in _entries)
                {
                    var entry = context.Entry(saved.Entity);
                    entry.CurrentValues.SetValues(saved.Current);
                    entry.State = saved.State == EntityState.Modified ? EntityState.Unchanged : saved.State;
                    if (saved.Original is not null) entry.OriginalValues.SetValues(saved.Original);
                    foreach (var name in saved.Modified) entry.Property(name).IsModified = true;
                    if (saved.Persisted is { } persisted) ((TableExtension)saved.Entity).IsPersisted = persisted;
                }
            }
            finally
            {
                tracker.AutoDetectChangesEnabled = detect;
            }
            var buffer = context.ChangeLogBuffer;
            if (buffer.Staged.Count > _staged) buffer.Staged.RemoveRange(_staged, buffer.Staged.Count - _staged);
            if (buffer.Pending.Count > _pending) buffer.Pending.RemoveRange(_pending, buffer.Pending.Count - _pending);
            context.TruncateAfterCommit(_afterCommit);
            context.WroteInTransaction = _wrote;
            context.LockedTables.Clear();
            context.LockedTables.UnionWith(_locked);
            context.Approved.Clear();
            foreach (var (entity, permission) in _approved) context.Approved[entity] = permission;
        }
    }
}
