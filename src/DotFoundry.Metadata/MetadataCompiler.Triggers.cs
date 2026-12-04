using System.Reflection;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Triggers de página, AssistEdit, estado de página y condiciones por nombre de método (03/12/2026, puntos 3.2 y 4.4 del
/// repaso). Códigos <c>DF0200</c>–<c>DF0203</c>.
/// </summary>
public static partial class MetadataCompiler
{
    private static bool Implements(Type type, Type generic)
        => type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == generic);

    /// <summary>Las propiedades <see cref="PageStateAttribute"/> de una página, con sus reglas (<c>DF0202</c>).</summary>
    private static List<PropertyInfo> CompileState(Type type, List<MetadataError> errors)
    {
        var state = new List<PropertyInfo>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                     .Where(p => p.GetCustomAttribute<PageStateAttribute>() is not null))
        {
            var where = $"{type.FullName}.{property.Name}";
            if (property.GetMethod?.IsStatic == true)
                errors.Add(new(MetadataErrorCodes.InvalidPageState, $"Page state '{type.Name}.{property.Name}' cannot be static: each open page has its own.", where));
            else if (property.GetMethod?.IsPublic != true || property.SetMethod?.IsPublic != true || property.GetIndexParameters().Length > 0)
                errors.Add(new(MetadataErrorCodes.InvalidPageState, $"Page state '{type.Name}.{property.Name}' must be a public property with get and set.", where));
            else if (property.GetCustomAttribute<PageVariableAttribute>() is not null)
                errors.Add(new(MetadataErrorCodes.InvalidPageState, $"'{type.Name}.{property.Name}' is both [PageState] and [PageVariable]: a page variable is calculated per row, page state is kept for the page. Choose one.", where));
            else
                state.Add(property);
        }
        return state;
    }

    /// <summary>Un <c>[PageState]</c> en una clase que no es una página (una extensión de página): <c>DF0202</c>.</summary>
    private static void StateOutsidePage(Type type, List<MetadataError> errors)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                     .Where(p => p.GetCustomAttribute<PageStateAttribute>() is not null))
            errors.Add(new(MetadataErrorCodes.InvalidPageState, $"'{type.Name}.{property.Name}' has [PageState], which is only allowed on a page class.", $"{type.FullName}.{property.Name}"));
    }

    private static void ValidateTriggers(PageMetadata page, List<MetadataError> errors)
    {
        var type = page.ClrType;
        var entity = page.Table.ClrType;
        var supported = page.Kind is PageKind.List or PageKind.ListPart or PageKind.Card;
        foreach (var trigger in type.GetInterfaces().Where(i => i == typeof(IOnOpenPage) || i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IOnNewRecord<>) || i.GetGenericTypeDefinition() == typeof(IOnQueryClosePage<>))))
        {
            var name = trigger.IsGenericType ? trigger.Name.Split('`')[0] : trigger.Name;
            if (!supported)
                errors.Add(new(MetadataErrorCodes.InvalidPageTrigger, $"Page '{type.Name}' implements {name}, which only runs on a list, a ListPart or a card (it is a {page.Kind} page).", type.FullName));
            else if (trigger.IsGenericType && trigger.GetGenericArguments()[0] != entity)
                errors.Add(new(MetadataErrorCodes.InvalidPageTrigger, $"Page '{type.Name}' implements {name}<{trigger.GetGenericArguments()[0].Name}>, but its table is {entity.Name}.", type.FullName));
        }

        var layout = page.Layout;
        var elements = PageLayoutTree.All(layout).ToList();
        var fields = layout.Columns.Concat(layout.Groups.SelectMany(g => g.Fields)).Concat(layout.FilterFields)
            .Concat(elements.OfType<FieldElement>().Select(e => e.Field))
            .Concat(elements.OfType<GroupElement>().SelectMany(e => e.Group.Fields))
            .Distinct().ToList();
        var groups = layout.Groups.Concat(elements.OfType<GroupElement>().Select(e => e.Group)).Distinct();
        var parts = layout.Parts.Concat(elements.OfType<PartElement>().Select(e => e.Part)).Distinct();

        foreach (var field in fields)
        {
            Condition(field.VisibleMethod, "Visible", $"field '{field.Property.Name}'");
            Condition(field.EditableMethod, "Editable", $"field '{field.Property.Name}'");
            if (field.AssistEdit is { } assist)
                AssistEdit(field, assist);
        }
        foreach (var group in groups)
            Condition(group.VisibleMethod, "Visible", $"group '{group.Caption}'");
        foreach (var part in parts)
            Condition(part.VisibleMethod, "Visible", $"part '{part.ElementName}'");

        void Condition(PageConditionRef? condition, string what, string on)
        {
            if (condition is null) return;
            if (PageConditions.Find(condition.Owner, condition.Method, entity) is null)
                errors.Add(new(MetadataErrorCodes.InvalidPageCondition, $"{what}(\"{condition.Method}\") on {on} of page '{type.Name}': '{condition.Owner.Name}' has no method 'bool {condition.Method}()' or 'bool {condition.Method}({entity.Name})'.", $"{condition.Owner.FullName}.{condition.Method}"));
        }

        void AssistEdit(PageFieldLayout field, PageConditionRef assist)
        {
            var where = $"{assist.Owner.FullName}.{assist.Method}";
            var method = assist.Owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == assist.Method && m.GetParameters() is [var row, var context] && row.ParameterType.IsAssignableFrom(entity) && context.ParameterType == typeof(PageContext)
                    && (m.ReturnType == typeof(void) || m.ReturnType == typeof(Task) || m.ReturnType == typeof(ValueTask)));
            var target = page.FindField(field.Property);
            if (method is null)
                errors.Add(new(MetadataErrorCodes.InvalidAssistEdit, $"AssistEdit(\"{assist.Method}\") on field '{field.Property.Name}' of page '{type.Name}': '{assist.Owner.Name}' has no method 'void|Task {assist.Method}({entity.Name}, PageContext)'.", where));
            else if (page.Kind is not (PageKind.List or PageKind.ListPart or PageKind.Card))
                errors.Add(new(MetadataErrorCodes.InvalidAssistEdit, $"AssistEdit on field '{field.Property.Name}' of page '{type.Name}': only a list, a ListPart or a card can edit (it is a {page.Kind} page).", where));
            else if (field.ReadOnly || field.IsVariable || target is null || target.IsCalculated || target.AutoIncrement || target.IsSystem)
                errors.Add(new(MetadataErrorCodes.InvalidAssistEdit, $"AssistEdit on field '{field.Property.Name}' of page '{type.Name}': the field is read-only, a page variable or calculated, so the method could not fill it.", where));
        }
    }
}
