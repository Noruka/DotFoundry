using System.ComponentModel.DataAnnotations;
using System.Reflection;
using DotFoundry.Files;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>File storage providers declared by extensions (<see cref="FileStoreHandler"/>). Code <c>DF0515</c>.</summary>
public static partial class MetadataCompiler
{
    private static List<FileStoreMetadata> CompileFileStores(IEnumerable<ExtensionMetadata> extensions, Dictionary<string, Assembly> typeNames, List<MetadataError> errors)
    {
        var stores = new List<FileStoreMetadata>();
        foreach (var extension in extensions)
        {
            foreach (var type in SafeTypes(extension.Assembly).Where(t => t is { IsClass: true, IsAbstract: false } && t.IsSubclassOf(typeof(FileStoreHandler))))
            {
                if (!RegisterTypeName(type, extension.Assembly, typeNames, errors)) continue;
                var where = $"{extension.Id}: {type.FullName}";
                var settingsType = SettingsTypeOf(type);
                var settings = new List<FileStoreSettingMetadata>();
                if (settingsType is not null)
                {
                    if (settingsType.GetConstructor(Type.EmptyTypes) is null)
                    {
                        errors.Add(new(MetadataErrorCodes.InvalidFileStore, $"The settings of file store {type.Name}, {settingsType.Name}, need a public parameterless constructor.", where));
                        continue;
                    }
                    var order = 0;
                    var valid = true;
                    foreach (var property in settingsType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite).OrderBy(p => p.MetadataToken))
                    {
                        var kind = SettingType(property.PropertyType);
                        if (kind is null)
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidFileStore, $"Setting {settingsType.Name}.{property.Name} of file store {type.Name} is a {property.PropertyType.Name}; settings can only be string, bool, int, long or decimal.", where));
                            valid = false;
                            continue;
                        }
                        var caption = property.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(property.Name);
                        settings.Add(new FileStoreSettingMetadata(property, caption, kind.Value, property.GetCustomAttribute<SecretAttribute>() is not null,
                            property.GetCustomAttribute<RequiredAttribute>() is not null, order++));
                    }
                    if (!valid) continue;
                }
                var storeCaption = type.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(type.Name);
                stores.Add(new FileStoreMetadata(type, storeCaption, extension, settingsType, settings));
            }
        }
        return stores;
    }

    private static Type? SettingsTypeOf(Type handler)
    {
        for (var type = handler; type is not null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(FileStoreHandler<>))
                return type.GetGenericArguments()[0];
        return null;
    }

    private static FileStoreSettingType? SettingType(Type type) => type == typeof(string) ? FileStoreSettingType.Text
        : type == typeof(bool) ? FileStoreSettingType.Boolean
        : type == typeof(int) ? FileStoreSettingType.Integer
        : type == typeof(long) ? FileStoreSettingType.BigInteger
        : type == typeof(decimal) ? FileStoreSettingType.Decimal
        : null;
}
