using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using DotFoundry.Metadata;
using DotFoundry.Pages;

namespace DotFoundry.Runtime.Api;

/// <summary>Una página API dentro del modelo EDM de su ruta: su tipo de entidad y su conjunto.</summary>
public sealed record ApiEntity(PageMetadata Page, ApiMetadata Api, EdmEntityType Type, EdmEntitySet Set);

/// <summary>
/// El modelo EDM de una ruta de API (<c>{publisher}/{group}/{version}</c>) de un entorno: el conjunto <c>companies</c> y uno
/// por página API, con sus propiedades, navegaciones a las partes y acciones enlazadas, en el espacio de nombres
/// <c>DotFoundry</c>. Se construye de los metadatos del entorno y se guarda por modelo: al
/// instalar una extensión el modelo es otro y se construye de nuevo.
/// </summary>
public sealed class ApiModel
{
    public const string Namespace = "DotFoundry";

    /// <summary>El tipo de los campos JSON: complejo y abierto (sus claves son propiedades dinámicas).</summary>
    public const string JsonType = "jsonObject";
    public const string CompaniesSet = "companies";

    private static readonly ConditionalWeakTable<MetadataModel, ConcurrentDictionary<string, ApiModel?>> Cache = new();

    private readonly Dictionary<string, ApiEntity> _sets = new(StringComparer.Ordinal);
    private string? _csdl;

    private ApiModel(string route) => Route = route;

    public string Route { get; }
    public EdmModel Edm { get; } = new();
    public EdmEntityType CompanyType { get; private set; } = null!;
    public EdmEntitySet Companies { get; private set; } = null!;
    public IReadOnlyDictionary<string, ApiEntity> Sets => _sets;

    /// <summary>El modelo de la ruta en ese modelo de metadatos, o null si ninguna página API la publica.</summary>
    public static ApiModel? For(MetadataModel model, string publisher, string group, string version)
    {
        var route = $"{publisher}/{group}/{version}";
        return Cache.GetOrCreateValue(model).GetOrAdd(route, _ =>
        {
            var pages = model.Pages.Where(p => p.Api is { } api && api.Route == route).ToList();
            return pages.Count == 0 ? null : Build(route, pages);
        });
    }

    /// <summary>Las rutas publicadas en el modelo (para la lista de APIs).</summary>
    public static IReadOnlyList<string> Routes(MetadataModel model)
        => model.Pages.Where(p => p.Api is not null).Select(p => p.Api!.Route).Distinct().Order(StringComparer.Ordinal).ToList();

    public ApiEntity? FindSet(string name) => _sets.GetValueOrDefault(name);

    public ApiEntity? Find(PageMetadata page) => _sets.Values.FirstOrDefault(e => e.Page.ClrType == page.ClrType);

    /// <summary>El documento <c>$metadata</c> (CSDL en XML).</summary>
    public string Csdl()
    {
        if (_csdl is not null) return _csdl;
        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { Indent = true, Encoding = Encoding.UTF8 }))
        {
            if (!CsdlWriter.TryWriteCsdl(Edm, writer, CsdlTarget.OData, out var errors))
                throw new InvalidOperationException("The API model is not valid: " + string.Join("; ", errors.Select(e => e.ErrorMessage)));
        }
        // StringBuilder escribe utf-16 en la declaración XML; el documento se sirve en UTF-8.
        return _csdl = builder.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
    }

    private static ApiModel Build(string route, IReadOnlyList<PageMetadata> pages)
    {
        var result = new ApiModel(route);
        var edm = result.Edm;
        var container = new EdmEntityContainer(Namespace, "Default");
        edm.AddElement(container);

        var company = new EdmEntityType(Namespace, "company");
        company.AddKeys(company.AddStructuralProperty("id", EdmPrimitiveTypeKind.Guid, isNullable: false));
        company.AddStructuralProperty("name", EdmPrimitiveTypeKind.String, isNullable: false);
        company.AddStructuralProperty("displayName", EdmPrimitiveTypeKind.String, isNullable: true);
        edm.AddElement(company);
        result.CompanyType = company;
        result.Companies = container.AddEntitySet(CompaniesSet, company);

        var enums = new Dictionary<Type, EdmEnumType>();
        foreach (var page in pages)
        {
            var api = page.Api!;
            var type = new EdmEntityType(Namespace, api.EntityName);
            foreach (var field in api.Fields)
            {
                var property = type.AddStructuralProperty(field.Name, TypeReference(field.Field, enums, edm));
                if (field.Name == "id") type.AddKeys(property);
            }
            edm.AddElement(type);
            var set = container.AddEntitySet(api.EntitySetName, type);
            result._sets[api.EntitySetName] = new ApiEntity(page, api, type, set);
        }

        // Navegaciones a las partes y acciones enlazadas, cuando ya existen todos los tipos.
        foreach (var entity in result._sets.Values.ToList())
        {
            foreach (var part in entity.Api.Parts)
            {
                var target = result._sets[part.Page.Api!.EntitySetName];
                var navigation = entity.Type.AddUnidirectionalNavigation(new EdmNavigationPropertyInfo
                {
                    Name = part.Name,
                    Target = target.Type,
                    TargetMultiplicity = EdmMultiplicity.Many,
                });
                entity.Set.AddNavigationTarget(navigation, target.Set);
            }
            foreach (var (name, metadata) in entity.Api.Actions)
            {
                var action = new EdmAction(Namespace, name, returnType: null, isBound: true, entitySetPathExpression: null);
                action.AddParameter("bindingParameter", new EdmEntityTypeReference(entity.Type, isNullable: false));
                // Las opciones de la acción son sus parámetros, todos opcionales: los que no llegan quedan con su valor por defecto.
                foreach (var parameter in ApiMetadata.Parameters(metadata))
                    action.AddOptionalParameter(parameter.Name, TypeReference(parameter.Field, enums, edm, nullable: true));
                edm.AddElement(action);
            }
        }
        return result;
    }

    private static IEdmTypeReference TypeReference(FieldMetadata field, Dictionary<Type, EdmEnumType> enums, EdmModel edm, bool nullable = false)
    {
        var type = FieldControls.Underlying(field.ClrType);
        nullable |= !field.IsRequired || field.IsCalculated || Nullable.GetUnderlyingType(field.ClrType) is not null;
        // Un enumerado viaja por nombre; un ExtensibleEnum lleva los valores que añaden las extensiones instaladas en el entorno.
        if (field.Enum is { } values)
        {
            if (!enums.TryGetValue(type, out var enumType))
            {
                enumType = new EdmEnumType(Namespace, type.Name, values.IsFlags);
                foreach (var value in values.Values)
                    enumType.AddMember(value.Name, new EdmEnumMemberValue(value.Ordinal));
                edm.AddElement(enumType);
                enums[type] = enumType;
            }
            return new EdmEnumTypeReference(enumType, nullable);
        }
        // Un documento JSON va tal cual: un tipo complejo abierto sin propiedades, para que $filter llegue a sus claves (values/department).
        if (type == typeof(System.Text.Json.JsonDocument))
        {
            if (edm.FindDeclaredType($"{Namespace}.{JsonType}") is not EdmComplexType json)
            {
                json = new EdmComplexType(Namespace, JsonType, baseType: null, isAbstract: false, isOpen: true);
                edm.AddElement(json);
            }
            return new EdmComplexTypeReference(json, isNullable: true);
        }
        var kind = Kind(type);
        // La longitud de un texto con [MaxLength] va en el $metadata (MaxLength="50"; 12/11/2026).
        if (kind == EdmPrimitiveTypeKind.String && field.MaxLength is { } maxLength)
            return EdmCoreModel.Instance.GetString(isUnbounded: false, maxLength, isUnicode: true, nullable);
        return EdmCoreModel.Instance.GetPrimitive(kind, nullable);
    }

    /// <summary>El tipo primitivo de OData de un tipo .NET de campo.</summary>
    public static EdmPrimitiveTypeKind Kind(Type type) => type switch
    {
        _ when type == typeof(string) => EdmPrimitiveTypeKind.String,
        _ when type == typeof(bool) => EdmPrimitiveTypeKind.Boolean,
        _ when type == typeof(int) => EdmPrimitiveTypeKind.Int32,
        _ when type == typeof(long) => EdmPrimitiveTypeKind.Int64,
        _ when type == typeof(short) => EdmPrimitiveTypeKind.Int16,
        _ when type == typeof(decimal) => EdmPrimitiveTypeKind.Decimal,
        _ when type == typeof(double) => EdmPrimitiveTypeKind.Double,
        _ when type == typeof(float) => EdmPrimitiveTypeKind.Single,
        _ when type == typeof(Guid) => EdmPrimitiveTypeKind.Guid,
        _ when type == typeof(DateOnly) => EdmPrimitiveTypeKind.Date,
        _ when type == typeof(TimeOnly) => EdmPrimitiveTypeKind.TimeOfDay,
        _ when type == typeof(DateTimeOffset) || type == typeof(DateTime) => EdmPrimitiveTypeKind.DateTimeOffset,
        _ when type == typeof(byte[]) => EdmPrimitiveTypeKind.Binary,
        _ => EdmPrimitiveTypeKind.String,
    };
}
