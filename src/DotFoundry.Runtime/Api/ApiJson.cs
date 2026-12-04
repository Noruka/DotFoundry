using System.Globalization;
using System.Text.Json;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Api;

/// <summary>
/// Valores de los campos en el JSON de OData v4: fechas <c>yyyy-MM-dd</c>, horas <c>HH:mm:ss</c>, instantes ISO 8601 en
/// UTC, enumerados por el nombre del miembro (los <c>[Flags]</c>, separados por comas), binarios en base64 y números como
/// números.
/// </summary>
public static class ApiJson
{
    public static void Write(Utf8JsonWriter writer, string name, object? value)
    {
        switch (value)
        {
            case null: writer.WriteNull(name); break;
            case string text: writer.WriteString(name, text); break;
            case bool flag: writer.WriteBoolean(name, flag); break;
            case int number: writer.WriteNumber(name, number); break;
            case long number: writer.WriteNumber(name, number); break;
            case short number: writer.WriteNumber(name, number); break;
            case decimal number: writer.WriteNumber(name, number); break;
            case double number: writer.WriteNumber(name, number); break;
            case float number: writer.WriteNumber(name, number); break;
            case Guid id: writer.WriteString(name, id); break;
            case DateOnly date: writer.WriteString(name, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); break;
            case TimeOnly time: writer.WriteString(name, time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)); break;
            case DateTimeOffset at: writer.WriteString(name, at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture)); break;
            case DateTime at: writer.WriteString(name, DateTime.SpecifyKind(at, at.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : at.Kind).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture)); break;
            case byte[] bytes: writer.WriteBase64String(name, bytes); break;
            case JsonDocument document:
                writer.WritePropertyName(name);
                document.WriteTo(writer);
                break;
            case Enum member: writer.WriteString(name, member.ToString().Replace(", ", ",")); break;
            case IExtensibleEnum member: writer.WriteString(name, member.Name); break;
            default: writer.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture)); break;
        }
    }

    /// <summary>El valor del JSON convertido al tipo del campo; <see cref="FieldValidationException"/> si no encaja.</summary>
    public static object? Read(JsonElement element, ApiFieldMetadata property)
    {
        var field = property.Field;
        var type = FieldControls.Underlying(field.ClrType);
        if (element.ValueKind == JsonValueKind.Null)
        {
            if (field.ClrType.IsValueType && Nullable.GetUnderlyingType(field.ClrType) is null)
                throw new FieldValidationException(field.Key, $"{property.Name} cannot be null.");
            return type == typeof(string) && field.IsRequired ? string.Empty : null;
        }
        try
        {
            if (type == typeof(string)) return element.ValueKind == JsonValueKind.String ? element.GetString() : throw new FormatException();
            if (type == typeof(bool)) return element.GetBoolean();
            if (type == typeof(int)) return element.GetInt32();
            if (type == typeof(long)) return element.GetInt64();
            if (type == typeof(short)) return element.GetInt16();
            if (type == typeof(decimal)) return element.ValueKind == JsonValueKind.String ? decimal.Parse(element.GetString()!, CultureInfo.InvariantCulture) : element.GetDecimal();
            if (type == typeof(double)) return element.GetDouble();
            if (type == typeof(float)) return element.GetSingle();
            if (type == typeof(Guid)) return element.GetGuid();
            if (type == typeof(DateOnly)) return DateOnly.ParseExact(element.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (type == typeof(TimeOnly)) return TimeOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture);
            if (type == typeof(DateTimeOffset)) return element.GetDateTimeOffset();
            if (type == typeof(DateTime)) return element.GetDateTimeOffset().UtcDateTime;
            if (type == typeof(byte[])) return element.GetBytesFromBase64();
            if (type == typeof(JsonDocument)) return JsonDocument.Parse(element.GetRawText());
            if (type.IsEnum)
            {
                var text = element.GetString() ?? throw new FormatException();
                return Enum.Parse(type, text.Replace(",", ", "), ignoreCase: false);
            }
            if (field.Enum is { IsExtensible: true } values)
            {
                // Por nombre, como un enum de OData; un ordinal sin nombre no se acepta al escribir.
                var text = element.GetString() ?? throw new FormatException();
                return values.Values.FirstOrDefault(v => v.Name == text && v.Obsolete is null)?.Value ?? throw new FormatException();
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
        }
        throw new FieldValidationException(field.Key, $"{element.GetRawText()} is not a valid value for {property.Name} ({ApiModel.Kind(type)}{(field.Enum is { } names ? ": " + string.Join(", ", names.Selectable.Select(v => v.Name)) : "")}).");
    }
}
