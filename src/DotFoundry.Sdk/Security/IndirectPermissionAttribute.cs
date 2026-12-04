using DotFoundry.Tables;

namespace DotFoundry.Security;

/// <summary>
/// Declara que el código marcado necesita tocar una tabla que el usuario quizá no puede tocar directamente (03/12/2026).
/// Va en una acción de página, un suscriptor, un job, un paso de instalación o su clase (vale para todos sus métodos), y en
/// una tabla (vale para sus ganchos <c>OnInsert</c>, <c>OnModify</c>, <c>OnDelete</c> y <c>OnValidate</c>). Mientras corre ese
/// código, quien actúa tiene sus permisos directos más los <b>indirectos</b> que le dan sus conjuntos de permisos
/// (<see cref="PermissionSetBuilder.Indirect{TEntity}"/>) sobre las tablas declaradas aquí. Hacen falta las dos cosas: la
/// declaración sola no da nada y el permiso indirecto solo, tampoco. Se puede repetir. <c>DF0124</c> si el tipo no es una
/// tabla instalada.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IndirectPermissionAttribute(Type table, TablePermission permission) : Attribute
{
    /// <summary>La clase de la tabla.</summary>
    public Type Table { get; } = table;

    /// <summary>Lo que el código hace en ella.</summary>
    public TablePermission Permission { get; } = permission;
}
