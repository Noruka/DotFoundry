using DotFoundry.Tables;

namespace DotFoundry.Security;

/// <summary>
/// Permissions on a table (Read, Insert, Modify, Delete).
/// They combine as flags: <c>TablePermission.Read | TablePermission.Modify</c>.
/// </summary>
[Flags]
public enum TablePermission
{
    None = 0,
    Read = 1,
    Insert = 2,
    Modify = 4,
    Delete = 8,
    All = Read | Insert | Modify | Delete,
}

/// <summary>
/// What an extension's code can ask about the acting user: whether they can read or write a table and whether they can
/// run a page. It is the extension point for page actions: an action that deletes or changes data calls
/// <see cref="Require(Type, TablePermission)"/> first and the framework shows the error to the user.
/// The platform evaluates it with the permission sets assigned to the roles of the user or the M2M client; an
/// administrator (SUPER set) can do everything. Resolved through dependency injection in any scope.
/// </summary>
public interface IPermissions
{
    /// <summary>Does the user have all the requested permissions on the table? <paramref name="entityType"/> is the table class.</summary>
    bool Can(Type entityType, TablePermission permission);

    /// <summary>Can the user run (open) the page? <paramref name="pageType"/> is the page class.</summary>
    bool CanRun(Type pageType);

    /// <summary>
    /// Can the user run the report? <paramref name="reportType"/> is the report class. By default, the same as for a page;
    /// the platform security evaluates it with the report entries of the permission sets.
    /// </summary>
    bool CanRunReport(Type reportType) => CanRun(reportType);

    /// <summary>
    /// The <b>indirect</b> permissions on the table: those the user's permission sets grant only to code that declares
    /// them with <see cref="IndirectPermissionAttribute"/>. Without security, none.
    /// </summary>
    TablePermission Indirect(Type entityType) => TablePermission.None;

    /// <summary>
    /// What the currently running code can do on the table: the direct permissions plus the indirect ones declared by the
    /// current entry point (the action, the subscriber, the job…). Outside extension code, only the direct ones.
    /// </summary>
    TablePermission Effective(Type entityType)
    {
        var direct = TablePermission.None;
        foreach (var permission in new[] { TablePermission.Read, TablePermission.Insert, TablePermission.Modify, TablePermission.Delete })
            if (Can(entityType, permission)) direct |= permission;
        return direct | (Indirect(entityType) & CodeContext.Declared(entityType));
    }

    /// <summary>Does the user have every permission on everything? (SUPER set or administrator role).</summary>
    bool IsSuper { get; }

    /// <summary>Like <see cref="Can(Type, TablePermission)"/>, but throws <see cref="PermissionDeniedException"/> if any is missing.</summary>
    void Require(Type entityType, TablePermission permission);

    /// <summary>Like <see cref="CanRun"/>, but throws <see cref="PermissionDeniedException"/> if not allowed.</summary>
    void RequireRun(Type pageType);
}

/// <summary>Generic extensions of <see cref="IPermissions"/> to write <c>permissions.Can&lt;Customer&gt;(TablePermission.Delete)</c>.</summary>
public static class PermissionsExtensions
{
    public static bool Can<TEntity>(this IPermissions permissions, TablePermission permission) where TEntity : TableEntity
        => permissions.Can(typeof(TEntity), permission);

    public static void Require<TEntity>(this IPermissions permissions, TablePermission permission) where TEntity : TableEntity
        => permissions.Require(typeof(TEntity), permission);
}

/// <summary>
/// The indirect permissions declared by the currently running code. The platform maintains it when entering and leaving
/// extension code; an extension only reads it through <see cref="IPermissions.Effective"/>.
/// </summary>
public static class CodeContext
{
    private static readonly AsyncLocal<IReadOnlyDictionary<Type, TablePermission>?> Current = new();

    /// <summary>What the current entry point declares on the table.</summary>
    public static TablePermission Declared(Type entityType) => Current.Value?.GetValueOrDefault(entityType) ?? TablePermission.None;

    /// <summary>What the current entry point declares, or null outside extension code.</summary>
    public static IReadOnlyDictionary<Type, TablePermission>? Declarations => Current.Value;

    /// <summary>Replaces the declarations and returns the previous ones so they can be restored (platform use).</summary>
    internal static IReadOnlyDictionary<Type, TablePermission>? Swap(IReadOnlyDictionary<Type, TablePermission>? declared)
    {
        var previous = Current.Value;
        Current.Value = declared;
        return previous;
    }
}

/// <summary>The acting user lacks permission for what they attempt. The UI shows it as a business error, without a stack trace.</summary>
public sealed class PermissionDeniedException(string message) : PlatformException(message);
