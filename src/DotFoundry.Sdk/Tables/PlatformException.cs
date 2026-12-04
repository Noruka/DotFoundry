namespace DotFoundry.Tables;

/// <summary>Business error that the UI shows to the user without logging an exception.</summary>
public class PlatformException(string message) : Exception(message);

/// <summary>Value rejected by <see cref="TableEntity.OnValidate"/>; the UI shows it next to the field.</summary>
public sealed class FieldValidationException(string fieldName, string message) : PlatformException(message)
{
    public string FieldName { get; } = fieldName;
}
