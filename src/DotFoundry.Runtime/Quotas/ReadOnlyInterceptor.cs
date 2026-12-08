using System.Reflection;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Quotas;

/// <summary>
/// Read-only organizations (over their storage after the grace period): saving new or changed records of extension
/// tables, and new files, fails with DF0421. Deleting is allowed, so the organization can free space, and so are the
/// platform's other tables (settings, job and email logs), so people can still sign in and work with what they have.
/// </summary>
public sealed class ReadOnlyInterceptor(QuotaState quotas, string customerCode, IReadOnlyCollection<Assembly> platformAssemblies) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Check(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Check(DbContext? context)
    {
        if (context is null || !quotas.IsReadOnly(customerCode)) return;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            if (platformAssemblies.Contains(entry.Metadata.ClrType.Assembly) && !(entry.Entity is Storage.StoredFile && entry.State == EntityState.Added)) continue;
            throw new PlatformException(T("This organization is over its storage limit, so its environments are read-only: delete data or files, or ask for a larger plan. ({0})", QuotaErrors.ReadOnly));
        }
    }
}
