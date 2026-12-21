using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// The field rules and change reactions of every table (<see cref="IValidations{TEntity}"/>): a table's own, then those
    /// of its table extensions in dependency order, all kept on the table itself.
    /// </summary>
    private static void ResolveValidations(List<TableMetadata> tables, List<MetadataError> errors)
    {
        foreach (var table in tables)
        {
            var type = table.ClrType;
            if (ValidationDefinitions(type, typeof(IValidations<>), type, errors) is not { } definitions) continue;
            var root = table.Extends ?? table;
            var compiled = new List<FieldValidation>();
            foreach (var definition in definitions)
            {
                if (definition.IsBase && (table.Extends is null || definition.Row != table.Extends.ClrType))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidValidations,
                        $"{type.Name}.Validations uses Base<{definition.Row.Name}>(); only a table extension can, and the type must be the table it extends.", type.FullName));
                    continue;
                }
                if (definition.Needs.HasFlag(ValidationNeeds.Page))
                {
                    errors.Add(new(MetadataErrorCodes.PageContextInTableValidations,
                        $"{type.Name}.Validations uses PageContext for '{definition.Property.Name}'; only page validations (IPageValidations<T>) have a page. Use the overload with IDataContext.", type.FullName));
                    continue;
                }
                if (CompileValidation(root, type, definition, errors) is { } validation) compiled.Add(validation);
            }
            root.Validations = [.. root.Validations, .. compiled];
        }
    }

    /// <summary>The page's rules and reactions (<see cref="IPageValidations{TEntity}"/>) and those of its page extensions.</summary>
    private static PageMetadata ResolvePageValidations(PageMetadata page, List<MetadataError> errors)
    {
        var compiled = new List<FieldValidation>();
        foreach (var type in new[] { page.ClrType }.Concat(page.ExtendedBy))
        {
            if (ValidationDefinitions(type, typeof(IPageValidations<>), page.Table.ClrType, errors) is not { } definitions) continue;
            if (page.Kind is not (PageKind.List or PageKind.ListPart or PageKind.Card or PageKind.Worksheet))
            {
                errors.Add(new(MetadataErrorCodes.PageValidationsNotEditable,
                    $"'{type.Name}' implements IPageValidations, but page '{page.ClrType.Name}' is a {page.Kind} page; only lists, list parts, cards and worksheets edit fields.", type.FullName));
                continue;
            }
            foreach (var definition in definitions)
            {
                if (definition.IsBase)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidValidations,
                        $"{type.Name}.Validations uses Base<T>(), which is for table extensions; a page declares rules for its own table.", type.FullName));
                    continue;
                }
                if (CompileValidation(page.Table, type, definition, errors) is { } validation) compiled.Add(validation);
            }
        }
        return compiled.Count == 0 ? page : page with { Validations = compiled };
    }

    private static FieldValidation? CompileValidation(TableMetadata table, Type declaredBy, ValidationDefinition definition, List<MetadataError> errors)
    {
        var where = $"{declaredBy.FullName}.{definition.Property.Name}";
        if (Field(definition.Property) is not { } field) return null;
        if (definition.Reaction is null && definition.Checks.Count == 0)
        {
            errors.Add(new(MetadataErrorCodes.EmptyValidationRule,
                $"{declaredBy.Name}.Validations has RuleFor(x => x.{definition.Property.Name}) without any check (NotEmpty, Must…).", where));
            return null;
        }
        var dependsOn = new List<FieldMetadata>();
        foreach (var property in definition.DependsOn)
            if (Field(property) is { } other) dependsOn.Add(other);
        return new FieldValidation(field, dependsOn, declaredBy, definition);

        FieldMetadata? Field(System.Reflection.PropertyInfo property)
        {
            var found = table.FindField(property);
            if (found is not null && !found.IsSystem && found.IsStored) return found;
            errors.Add(new(MetadataErrorCodes.InvalidValidations,
                $"{declaredBy.Name}.Validations names '{property.Name}', which is not a stored field of {table.ClrType.Name} (rules and reactions go on fields the user can change, not on system, calculated or FlowFilter fields).", where));
            return null;
        }
    }

    /// <summary>Runs the static <c>Validations</c> method of <paramref name="contractDefinition"/> once; null if the type does not implement it or it is not valid.</summary>
    private static List<ValidationDefinition>? ValidationDefinitions(Type type, Type contractDefinition, Type expected, List<MetadataError> errors)
    {
        var contract = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == contractDefinition);
        if (contract is null) return null;
        var name = contractDefinition.Name[..contractDefinition.Name.IndexOf('`')];
        if (contract.GetGenericArguments()[0] != expected)
        {
            errors.Add(new(MetadataErrorCodes.InvalidValidations,
                $"'{type.Name}' implements {name}<{contract.GetGenericArguments()[0].Name}>; it must be {name}<{expected.Name}>.", type.FullName));
            return null;
        }
        var builder = Activator.CreateInstance(typeof(ValidationBuilder<>).MakeGenericType(expected), nonPublic: true)!;
        try
        {
            type.GetInterfaceMap(contract).TargetMethods.Single().Invoke(null, [builder]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidValidations, $"{type.Name}.Validations failed: {e.InnerException.Message}", type.FullName));
            return null;
        }
        return (List<ValidationDefinition>)builder.GetType().GetProperty("Definitions", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(builder)!;
    }
}
