using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>The [PageAction] methods of <paramref name="target"/>, validated against the page's table.</summary>
    private static IEnumerable<PageActionMetadata> CompileActions(Type target, PageMetadata page, Dictionary<Type, TableMetadata> tablesByType, List<MetadataError> errors)
    {
        var entityType = page.Table.ClrType;
        var contextType = typeof(ActionContext<>).MakeGenericType(entityType);
        var selectedType = typeof(IQueryable<>).MakeGenericType(entityType);
        var names = new HashSet<string>(StringComparer.Ordinal);
        // GetMethods does not guarantee declaration order; the metadata token does.
        var methods = target.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<PageActionAttribute>() is not null)
            .OrderBy(m => m.MetadataToken);

        foreach (var method in methods)
        {
            var attribute = method.GetCustomAttribute<PageActionAttribute>()!;
            var name = $"{method.Name}";
            var where = $"{target.FullName}.{method.Name}";
            if (!method.IsPublic || method.IsStatic || method.IsGenericMethodDefinition)
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' must be a public, non-static, non-generic method.", where));
                continue;
            }
            if (method.ReturnType != typeof(void) && method.ReturnType != typeof(Task) && method.ReturnType != typeof(ValueTask))
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' must return void, Task or ValueTask.", where));
                continue;
            }
            var parameters = new List<ActionParameter>();
            var parameterTypes = new List<Type>();
            var valid = true;
            TableMetadata? options = null;
            foreach (var parameter in method.GetParameters())
            {
                var type = parameter.ParameterType;
                parameterTypes.Add(type);
                if (type == contextType || type == typeof(ActionContext)) parameters.Add(ActionParameter.Context);
                else if (type == entityType) parameters.Add(ActionParameter.Record);
                else if (type == selectedType) parameters.Add(ActionParameter.Selected);
                else if (type == typeof(IDataContext)) parameters.Add(ActionParameter.Data);
                else if (type == typeof(ICurrentUser)) parameters.Add(ActionParameter.User);
                else if (type == typeof(CancellationToken)) parameters.Add(ActionParameter.CancellationToken);
                else if (type == typeof(ActionFile)) parameters.Add(ActionParameter.File);
                else if (type != entityType && typeof(TableEntity).IsAssignableFrom(type))
                {
                    // The options the user fills in before running: a virtual table without a source.
                    if (tablesByType.GetValueOrDefault(type) is not { IsVirtual: true, IsExtension: false } table)
                        errors.Add(new(MetadataErrorCodes.InvalidActionOptions, $"Action '{method.Name}' receives a {type.Name}; the options of an action are a row of a virtual table ([Table(..., Type = TableType.Virtual)]).", where));
                    else if (options is not null)
                        errors.Add(new(MetadataErrorCodes.InvalidActionOptions, $"Action '{method.Name}' receives {options.ClrType.Name} and {type.Name}; an action has at most one set of options.", where));
                    else
                    {
                        options = table;
                        parameters.Add(ActionParameter.Options);
                        continue;
                    }
                    valid = false;
                }
                else if (type.IsInterface || (type.IsClass && !type.IsValueType && type != typeof(string) && !typeof(TableEntity).IsAssignableFrom(type) && type != typeof(object)))
                    parameters.Add(ActionParameter.Service); // A service: resolved through dependency injection at run time.
                else
                {
                    errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' has a parameter of type {type.Name}; allowed: ActionContext<{entityType.Name}>, {entityType.Name}, IQueryable<{entityType.Name}>, IDataContext, ICurrentUser, CancellationToken, ActionFile, a row of a virtual table (the options) or a registered service.", where));
                    valid = false;
                }
            }
            if (!valid) continue;
            if (parameters.Count(p => p == ActionParameter.File) > 1 || (attribute.MaxFileSize <= 0 && parameters.Contains(ActionParameter.File)))
            {
                errors.Add(new(MetadataErrorCodes.InvalidActionFile, $"Action '{method.Name}' receives more than one ActionFile, or its MaxFileSize is not positive.", where));
                continue;
            }
            if (!parameters.Contains(ActionParameter.File) && (attribute.Accept is not null || attribute.MaxFileSize != PageActionAttribute.DefaultMaxFileSize))
            {
                errors.Add(new(MetadataErrorCodes.InvalidActionFile, $"Action '{method.Name}' sets Accept or MaxFileSize but has no ActionFile parameter.", where));
                continue;
            }
            if (!names.Add(name))
            {
                errors.Add(new(MetadataErrorCodes.InvalidAction, $"Action '{method.Name}' is declared twice in '{target.Name}' (overloads are not allowed).", where));
                continue;
            }

            var scope = attribute.Scope != ActionScope.Auto ? attribute.Scope
                : parameters.Contains(ActionParameter.Record) ? ActionScope.Record
                : parameters.Contains(ActionParameter.Selected) ? ActionScope.Selection
                : ActionScope.Page;

            string? shortcut = null;
            if (attribute.ShortcutKey is not null)
            {
                if (!ShortcutKeys.TryNormalize(attribute.ShortcutKey, out var canonical, out var problem))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidShortcutKey, $"Action '{method.Name}' has ShortcutKey = \"{attribute.ShortcutKey}\": {problem}.", where));
                    continue;
                }
                shortcut = canonical;
            }

            var enabledWhen = Condition(target, method, attribute.Enabled, nameof(PageActionAttribute.Enabled), entityType, scope, where, errors, out var enabledValid);
            var visibleWhen = Condition(target, method, attribute.Visible, nameof(PageActionAttribute.Visible), entityType, scope, where, errors, out var visibleValid);
            if (!enabledValid || !visibleValid) continue;

            yield return new PageActionMetadata(name, attribute.Caption, attribute.Icon, attribute.Area, attribute.Promoted, attribute.Group,
                attribute.Confirm, attribute.Destructive, scope, attribute.Permission, method, target, parameters, attribute.Tooltip)
                { ParameterTypes = parameterTypes, EnabledWhen = enabledWhen, VisibleWhen = visibleWhen, Accept = attribute.Accept, MaxFileSize = attribute.MaxFileSize, Options = options,
                  NoCommit = attribute.NoCommit, CollectErrors = attribute.CollectErrors, ShortcutKey = shortcut };
        }
    }

    /// <summary>Two actions of a page, its extensions' included, cannot share a shortcut (<c>DF0641</c>).</summary>
    private static void ValidateShortcutKeys(PageMetadata page, IReadOnlyList<PageActionMetadata> actions, List<MetadataError> errors)
    {
        foreach (var clash in actions.Where(a => a.ShortcutKey is not null).GroupBy(a => a.ShortcutKey!).Where(g => g.Count() > 1))
            errors.Add(new(MetadataErrorCodes.DuplicateShortcutKey, $"Page '{page.ClrType.Name}' has {clash.Key} on {string.Join(", ", clash.Select(a => $"'{a.TargetType.Name}.{a.Name}'"))}; a shortcut runs one action.", page.Name));
    }

    /// <summary>
    /// The method of an action's <c>Enabled</c>/<c>Visible</c> condition: public, instance, in the same class, without
    /// overloads, returns <c>bool</c> and takes the entity; only on single-row actions (DF0083).
    /// </summary>
    private static MethodInfo? Condition(Type target, MethodInfo action, string? name, string what, Type entityType, ActionScope scope, string where, List<MetadataError> errors, out bool valid)
    {
        valid = true;
        if (name is null) return null;
        var candidates = target.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1 ? candidates[0] : null;
        // 'bool M()' works for any scope (a page boolean); 'bool M(T)' needs the row.
        var parameters = method?.GetParameters();
        var takesRecord = parameters is [{ } parameter] && parameter.ParameterType == entityType;
        if (method is null || method.ReturnType != typeof(bool) || method.IsGenericMethodDefinition || !(takesRecord || parameters is []))
        {
            errors.Add(new(MetadataErrorCodes.InvalidActionCondition, $"Action '{action.Name}' has {what} = \"{name}\", which must be a public method 'bool {name}()' or 'bool {name}({entityType.Name} record)' of {target.Name}.", where));
            valid = false;
            return null;
        }
        if (takesRecord && scope == ActionScope.Page)
        {
            errors.Add(new(MetadataErrorCodes.InvalidActionCondition, $"Action '{action.Name}' has {what} = \"{name}\" but does not act on a row (scope Page); the condition needs the record.", where));
            valid = false;
            return null;
        }
        return method;
    }
}
