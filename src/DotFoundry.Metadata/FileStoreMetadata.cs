using DotFoundry.Globalization;

namespace DotFoundry.Metadata;

/// <summary>
/// A file storage provider declared by an extension (<see cref="DotFoundry.Files.FileStoreHandler"/>). Its identity
/// (<see cref="Code"/>) is the full type name.
/// </summary>
public sealed record FileStoreMetadata(Type ClrType, string SourceCaption, ExtensionMetadata Extension, Type? SettingsType, IReadOnlyList<FileStoreSettingMetadata> Settings)
{
    public string Code => ClrType.FullName!;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);
}

/// <summary>The type of a file storage provider setting.</summary>
public enum FileStoreSettingType
{
    Text,
    Boolean,
    Integer,
    BigInteger,
    Decimal,
}

/// <summary>One setting of a file storage provider: a public property of its settings type.</summary>
public sealed record FileStoreSettingMetadata(System.Reflection.PropertyInfo Property, string SourceCaption, FileStoreSettingType Type, bool Secret, bool Required, int Order)
{
    public string Name => Property.Name;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(Property.DeclaringType!.Assembly, SourceCaption);
}
