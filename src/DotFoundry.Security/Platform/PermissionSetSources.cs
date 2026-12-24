using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

/// <summary>The shared permission sets and the organization's (system sets are read-only).</summary>
public sealed class PlatformPermissionSetSource(PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformPermissionSet>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformPermissionSet>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await sets.ListAsync(cancellationToken)).Where(s => Here.Sees(s.CustomerCode))
            .Select(s => new PlatformPermissionSet { Code = s.Code, Name = s.Name, IsSystem = s.IsSystem, CustomerCode = s.CustomerCode, Entries = s.Entries.Count })];

    public override async Task<PlatformPermissionSet> InsertAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var owner = Here.OwnerForNew(row.CustomerCode);
        var saved = await sets.SaveAsync(null, row.Code, string.IsNullOrWhiteSpace(row.Name) ? row.Code : row.Name, [], cancellationToken, owner);
        return new PlatformPermissionSet { Code = saved.Code, Name = saved.Name, CustomerCode = saved.CustomerCode };
    }

    public override async Task<PlatformPermissionSet> ModifyAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.Code, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.SaveAsync(set.Id, set.Code, row.Name, PermissionEntries.Inputs(set.Entries), cancellationToken);
        row.CustomerCode = set.CustomerCode;
        return row;
    }

    public override async Task DeleteAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.Code, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.DeleteAsync(set.Id, cancellationToken);
    }
}

/// <summary>The permission set lines; every change saves all of the set's lines again.</summary>
public sealed class PlatformPermissionEntrySource(PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformPermissionEntry>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformPermissionEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await sets.ListAsync(cancellationToken)).Where(s => Here.Sees(s.CustomerCode)).ToList();
        if (query.TryGet<string>(nameof(PlatformPermissionEntry.SetCode), out var code))
            list = [.. list.Where(s => s.Code == code)];
        return [.. list.SelectMany(s => s.Entries.Select(e => new PlatformPermissionEntry
        {
            SetCode = s.Code, ObjectType = e.ObjectType, ObjectName = e.ObjectName, SystemSet = s.IsSystem,
            Read = e.Read, Insert = e.Insert, Modify = e.Modify, Delete = e.Delete, Execute = e.Execute, Indirect = e.Indirect,
        }))];
    }

    public override Task<PlatformPermissionEntry> InsertAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
        => SaveAsync(row, replace: false, cancellationToken);

    public override Task<PlatformPermissionEntry> ModifyAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
        => SaveAsync(row, replace: true, cancellationToken);

    public override async Task DeleteAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.SetCode, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.SaveAsync(set.Id, set.Code, set.Name, PermissionEntries.Inputs(set.Entries.Where(e => !Same(e, row))), cancellationToken);
    }

    private async Task<PlatformPermissionEntry> SaveAsync(PlatformPermissionEntry row, bool replace, CancellationToken cancellationToken)
    {
        row.ObjectName = row.ObjectName.Trim();
        if (row.ObjectName.Length == 0)
            throw new FieldValidationException(nameof(PlatformPermissionEntry.ObjectName), T("{0} must have a value.", T("Object")));
        var set = await PermissionEntries.FindAsync(sets, row.SetCode, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        if (!replace && set.Entries.Any(e => Same(e, row)))
            throw new PlatformException(T("The permission set already has a line for {0}.", row.ObjectName));
        var entries = PermissionEntries.Inputs(set.Entries.Where(e => !Same(e, row))).ToList();
        entries.Add(new PermissionEntryInput(row.ObjectType, row.ObjectName, row.Read, row.Insert, row.Modify, row.Delete, row.Execute) { Indirect = row.Indirect });
        await sets.SaveAsync(set.Id, set.Code, set.Name, entries, cancellationToken);
        // What the service stores: a table has no "execute" and a page has only "execute".
        var table = row.ObjectType == PermissionObjectType.Table;
        row.Read &= table; row.Insert &= table; row.Modify &= table; row.Delete &= table; row.Execute &= !table;
        if (!table) row.Indirect = TablePermission.None;
        return row;
    }

    private static bool Same(PermissionSetEntry entry, PlatformPermissionEntry row)
        => entry.ObjectType == row.ObjectType && string.Equals(entry.ObjectName, row.ObjectName, StringComparison.Ordinal);
}

internal static class PermissionEntries
{
    public static async Task<PermissionSet> FindAsync(PermissionSetService sets, string code, CancellationToken cancellationToken)
        => (await sets.ListAsync(cancellationToken)).FirstOrDefault(s => s.Code == code) ?? throw new PlatformException(T("The permission set no longer exists."));

    public static IReadOnlyList<PermissionEntryInput> Inputs(IEnumerable<PermissionSetEntry> entries)
        => [.. entries.Select(e => new PermissionEntryInput(e.ObjectType, e.ObjectName, e.Read, e.Insert, e.Modify, e.Delete, e.Execute) { Indirect = e.Indirect })];
}

/// <summary>
/// The tables, pages and reports of the environment's model, with the name permissions use, plus the <c>*</c> wildcard of each type.
/// </summary>
public sealed class PlatformObjectSource(IMetadataModelProvider models, SecurityHere here) : AdministratorSource<PlatformObject>(here)
{
    public override Task<IReadOnlyList<PlatformObject>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var model = models.Current;
        IReadOnlyList<PlatformObject> rows =
        [
            .. Enum.GetValues<PermissionObjectType>().Select(type => new PlatformObject { ObjectName = SecurityDefaults.AnyObject, ObjectType = type, Caption = T("All objects of the line's type") }),
            .. model.Tables.Select(t => new PlatformObject { ObjectName = PrincipalPermissions.TableName(t), ObjectType = PermissionObjectType.Table, Caption = t.Caption, ExtensionName = t.Extension.Name }),
            .. model.Pages.Select(p => new PlatformObject { ObjectName = PrincipalPermissions.PageName(p), ObjectType = PermissionObjectType.Page, Caption = p.Caption, ExtensionName = p.Extension.Name }),
            .. model.Reports.Select(r => new PlatformObject { ObjectName = r.ClrType.FullName!, ObjectType = PermissionObjectType.Report, Caption = r.Caption, ExtensionName = r.Extension.Name }),
        ];
        return Task.FromResult<IReadOnlyList<PlatformObject>>([.. rows.DistinctBy(r => (r.ObjectType, r.ObjectName))]);
    }
}
