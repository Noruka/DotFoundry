namespace DotFoundry.Tables;

/// <summary>Estado de obsolescencia de una tabla o un campo.</summary>
public enum ObsoleteState
{
    /// <summary>Sigue existiendo pero no debe usarse; la UI lo oculta y un paso de actualización mueve sus datos.</summary>
    Pending,
    /// <summary>Ya no existe en la base de datos; la declaración se conserva una versión para documentar el cambio.</summary>
    Removed,
}

/// <summary>
/// Único camino para un cambio destructivo (borrar una tabla o un campo, cambiar su tipo o su id): primero
/// <see cref="ObsoleteState.Pending"/> con el dato viejo aún presente, después <see cref="ObsoleteState.Removed"/>.
/// </summary>
/// <remarks>En un valor de un enumerado extensible (un campo), <see cref="ObsoleteState.Pending"/> lo saca de los desplegables y
/// <see cref="ObsoleteState.Removed"/> lo deja solo como nombre de los ordinales que aún estén guardados.</remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, Inherited = false)]
public sealed class ObsoletedAttribute(ObsoleteState state, string? reason = null) : Attribute
{
    public ObsoleteState State { get; } = state;
    public string? Reason { get; } = reason;
}
