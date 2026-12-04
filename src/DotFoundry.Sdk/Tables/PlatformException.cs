namespace DotFoundry.Tables;

/// <summary>Error de negocio que la UI muestra al usuario sin registro de excepción.</summary>
public class PlatformException(string message) : Exception(message);

/// <summary>Valor rechazado por <see cref="TableEntity.OnValidate"/>; la UI lo pinta junto al campo.</summary>
public sealed class FieldValidationException(string fieldName, string message) : PlatformException(message)
{
    public string FieldName { get; } = fieldName;
}
