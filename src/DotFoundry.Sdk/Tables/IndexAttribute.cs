namespace DotFoundry.Tables;

/// <summary>
/// Clave secundaria de la tabla: un índice de PostgreSQL sobre esos campos (por
/// nombre de propiedad, <c>nameof</c>), en ese orden. Con <see cref="Unique"/> la combinación no se puede repetir y el
/// guardado lo rechaza en el primer campo con un mensaje claro. En una tabla por empresa el índice empieza por la empresa,
/// así que la unicidad es dentro de cada empresa. Una fila con un campo de texto vacío o sin valor no cuenta para la
/// unicidad: los campos de texto empiezan en vacío y no deben chocar entre sí. Lo crea <c>SchemaSynchronizer</c>;
/// quitar la declaración quita el índice. Errores en <c>DF0110</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IndexAttribute(params string[] fields) : Attribute
{
    /// <summary>Los campos del índice, por nombre de propiedad.</summary>
    public IReadOnlyList<string> Fields { get; } = fields;

    /// <summary>Si la combinación de valores no se puede repetir.</summary>
    public bool Unique { get; init; }
}

/// <summary>
/// El campo no se puede repetir: atajo de <c>[Index(nameof(Campo), Unique = true)]</c>. Dentro de cada empresa en una tabla por
/// empresa, y sin contar los valores vacíos (ver <see cref="IndexAttribute"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UniqueAttribute : Attribute;
