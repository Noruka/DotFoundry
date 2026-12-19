using DotFoundry.Tables;

namespace DotFoundry.Security;

/// <summary>
/// Declares that the marked code needs to touch a table the user may not be able to touch directly. It goes on a page
/// action, a subscriber, a job, an install step or their class (applies to all its methods), and on a table (applies to
/// its <c>OnInsert</c>, <c>OnModify</c>, <c>OnDelete</c> and <c>OnValidate</c> hooks). While that code runs, the acting
/// user has their direct permissions plus the <b>indirect</b> ones their permission sets grant
/// (<see cref="PermissionSetBuilder.Indirect{TEntity}"/>) on the tables declared here. Both are needed: the declaration
/// alone grants nothing, and neither does the indirect permission alone. Can be repeated. <c>DF0124</c> if the type is
/// not an installed table.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public abstract class IndirectPermissionAttribute : Attribute
{
    private protected IndirectPermissionAttribute(Type table, TablePermission permission)
    {
        Table = table;
        Permission = permission;
    }

    /// <summary>The table class.</summary>
    public Type Table { get; }

    /// <summary>What the code does on it.</summary>
    public TablePermission Permission { get; }
}

/// <summary>Declares an indirect permission on <typeparamref name="TTable"/>: <c>[IndirectPermission&lt;Customer&gt;(TablePermission.Modify)]</c>.</summary>
public sealed class IndirectPermissionAttribute<TTable>(TablePermission permission) : IndirectPermissionAttribute(typeof(TTable), permission)
    where TTable : TableEntity;
