using System.Reflection;
using System.Text.RegularExpressions;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>Subscribers, install steps, jobs, permission sets and service registration.</summary>
    private static ExtensibilityMetadata CompileExtensibility(List<ExtensionMetadata> extensions, Dictionary<Type, TableMetadata> tablesByType, List<PageMetadata> pages,
        IReadOnlyList<ReportMetadata> reports, List<(string Schema, string Name)> removedTables, List<MetadataError> errors)
    {
        var pagesByType = pages.ToDictionary(p => p.ClrType);
        var subscribers = new List<SubscriberMetadata>();
        var lifecycles = new List<LifecycleMetadata>();
        var jobs = new List<JobMetadata>();
        var permissionSets = new List<PermissionSetMetadata>();
        var startups = new List<StartupMetadata>();
        foreach (var extension in extensions)
        {
            var types = SafeTypes(extension.Assembly).Where(t => t is { IsClass: true }).ToList();
            foreach (var type in types)
                subscribers.AddRange(CompileSubscribers(type, extension, tablesByType, pagesByType, errors));
            var lifecycleTypes = types.Where(t => !t.IsAbstract && typeof(ExtensionLifecycle).IsAssignableFrom(t)).ToList();
            if (lifecycleTypes.Count > 1)
                errors.Add(new(MetadataErrorCodes.InvalidLifecycle, $"Extension '{extension.Id}' declares {lifecycleTypes.Count} lifecycle classes ({string.Join(", ", lifecycleTypes.Select(t => t.Name))}); only one is allowed.", extension.Id));
            else if (lifecycleTypes.Count == 1)
                lifecycles.Add(new LifecycleMetadata(lifecycleTypes[0], extension));
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(IJob).IsAssignableFrom(t)))
            {
                var job = CompileJob(type, extension, jobs, errors);
                if (job is not null) jobs.Add(job);
            }
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(PermissionSetDefinition).IsAssignableFrom(t)))
            {
                var set = CompilePermissionSet(type, extension, tablesByType, pagesByType, reports, permissionSets, errors);
                if (set is not null) permissionSets.Add(set);
            }
            foreach (var type in types)
                ValidateIndirectPermissions(type, tablesByType, errors);
            foreach (var type in types.Where(t => !t.IsAbstract && typeof(IExtensionStartup).IsAssignableFrom(t)))
            {
                if (type.GetConstructor(Type.EmptyTypes) is null)
                    errors.Add(new(MetadataErrorCodes.InvalidLifecycle, $"'{type.Name}' implements IExtensionStartup and needs a parameterless constructor.", type.FullName));
                else
                    startups.Add(new StartupMetadata(type, extension));
            }
        }
        return new ExtensibilityMetadata(subscribers, lifecycles, jobs, permissionSets, startups, removedTables);
    }

    /// <summary>The [EventSubscriber] methods of the type, validated: known target and parameters the dispatcher can fill.</summary>
    private static IEnumerable<SubscriberMetadata> CompileSubscribers(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<EventSubscriberAttribute>().Any())
            .OrderBy(m => m.MetadataToken);
        foreach (var method in methods)
        {
            var where = $"{type.FullName}.{method.Name}";
            if (!method.IsPublic || method.IsGenericMethodDefinition || type.IsAbstract && !method.IsStatic)
            {
                errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' must be a public, non-generic method of a concrete class (or static).", where));
                continue;
            }
            if (method.ReturnType != typeof(void) && method.ReturnType != typeof(Task) && method.ReturnType != typeof(ValueTask))
            {
                errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' must return void, Task or ValueTask.", where));
                continue;
            }
            foreach (var attribute in method.GetCustomAttributes<EventSubscriberAttribute>())
            {
                // Throwing is how a "before" subscriber rejects: isolating it would swallow the rejection.
                if (attribute.Isolated && (attribute.ActionEvent == ActionEvent.OnBefore
                    || attribute.Event is TableEvent.OnBeforeInsert or TableEvent.OnBeforeModify or TableEvent.OnBeforeDelete or TableEvent.OnBeforeRename or TableEvent.OnBeforeValidate or TableEvent.OnAfterValidate))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidIsolatedSubscriber, $"Subscriber '{method.Name}' is Isolated but listens to {(object?)attribute.Event ?? attribute.ActionEvent}, where throwing is how a subscriber rejects; only OnAfterInsert, OnAfterModify, OnAfterDelete, OnAfterRename, ActionEvent.OnAfter and integration events can be isolated.", where));
                    continue;
                }
                if (attribute.PageType is not null)
                {
                    if (CompileActionSubscriber(method, type, extension, attribute, pages, errors) is { } actionSubscriber)
                        yield return actionSubscriber with { Isolated = attribute.Isolated };
                    continue;
                }
                TableMetadata? table = null;
                if (attribute.TableType is not null)
                {
                    if (attribute.TableType != typeof(TableEntity) && !tables.TryGetValue(attribute.TableType, out table))
                    {
                        errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' listens to {attribute.TableType.Name}, which is not an installed table.", where));
                        continue;
                    }
                    if (attribute.Field is not null)
                    {
                        if (attribute.Event is not (TableEvent.OnAfterValidate or TableEvent.OnBeforeValidate))
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' names a field but listens to {attribute.Event}; only OnBeforeValidate and OnAfterValidate are per field.", where));
                            continue;
                        }
                        // By property name or by key ("Extension.Property"): table extension fields too.
                        if (table is not null && table.FindField(attribute.Field) is null && !table.AllFields.Any(f => f.Property.Name == attribute.Field))
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' listens to field '{attribute.Field}' of {table.ClrType.Name}, which does not exist.", where));
                            continue;
                        }
                    }
                }

                var parameters = new List<SubscriberParameter>();
                Type? eventType = null;
                var valid = true;
                foreach (var parameter in method.GetParameters())
                {
                    var parameterType = parameter.ParameterType;
                    if (attribute.TableType is not null && typeof(TableEntity).IsAssignableFrom(parameterType))
                    {
                        if (!parameterType.IsAssignableFrom(attribute.TableType))
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' receives a {parameterType.Name} but listens to {attribute.TableType.Name}.", where));
                            valid = false;
                            break;
                        }
                        parameters.Add(SubscriberParameter.Record);
                    }
                    else if (attribute.TableType is null && typeof(IIntegrationEvent).IsAssignableFrom(parameterType))
                    {
                        if (eventType is not null)
                        {
                            errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' receives two events; one per method.", where));
                            valid = false;
                            break;
                        }
                        eventType = parameterType;
                        parameters.Add(SubscriberParameter.Event);
                    }
                    else if (parameterType == typeof(string) && attribute.Event is TableEvent.OnAfterValidate or TableEvent.OnBeforeValidate) parameters.Add(SubscriberParameter.FieldName);
                    else if (parameterType == typeof(IDataContext)) parameters.Add(SubscriberParameter.Data);
                    else if (parameterType == typeof(ICurrentUser)) parameters.Add(SubscriberParameter.User);
                    else if (parameterType == typeof(CancellationToken)) parameters.Add(SubscriberParameter.CancellationToken);
                    else if (parameterType.IsInterface || (parameterType.IsClass && parameterType != typeof(string) && parameterType != typeof(object))) parameters.Add(SubscriberParameter.Service);
                    else
                    {
                        errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' has a parameter of type {parameterType.Name}, which the dispatcher cannot provide.", where));
                        valid = false;
                        break;
                    }
                }
                if (!valid) continue;
                if (attribute.TableType is null && eventType is null)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidEventSubscriber, $"Subscriber '{method.Name}' has no table and no IIntegrationEvent parameter: nothing to subscribe to.", where));
                    continue;
                }
                yield return new SubscriberMetadata(method, type, extension, attribute.TableType, attribute.Event, attribute.Field, eventType, parameters) { Isolated = attribute.Isolated };
            }
        }
    }

    /// <summary>
    /// A page action subscriber: the installed page, one of its actions (its own or from a
    /// <c>[ExtendsPage]</c>) and parameters like the action's plus <see cref="PageActionEvent"/>.
    /// </summary>
    private static SubscriberMetadata? CompileActionSubscriber(MethodInfo method, Type type, ExtensionMetadata extension, EventSubscriberAttribute attribute, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        var where = $"{type.FullName}.{method.Name}";
        SubscriberMetadata? Fail(string message)
        {
            errors.Add(new(MetadataErrorCodes.InvalidActionSubscriber, message, where));
            return null;
        }
        if (!pages.TryGetValue(attribute.PageType!, out var page))
            return Fail($"Subscriber '{method.Name}' listens to an action of {attribute.PageType!.Name}, which is not an installed page.");
        var action = page.Actions.FirstOrDefault(a => a.Name == attribute.ActionName);
        if (action is null)
            return Fail($"Subscriber '{method.Name}' listens to action '{attribute.ActionName}' of {page.ClrType.Name}, which has no such action.");
        if (attribute.Field is not null)
            return Fail($"Subscriber '{method.Name}' names a field but listens to an action.");
        var entityType = page.Table.ClrType;
        var parameters = new List<SubscriberParameter>();
        foreach (var parameter in method.GetParameters())
        {
            var parameterType = parameter.ParameterType;
            if (parameterType == typeof(ActionContext) || parameterType == typeof(ActionContext<>).MakeGenericType(entityType)) parameters.Add(SubscriberParameter.ActionContext);
            else if (parameterType == typeof(IQueryable<>).MakeGenericType(entityType)) parameters.Add(SubscriberParameter.Selection);
            else if (typeof(TableEntity).IsAssignableFrom(parameterType))
            {
                if (!parameterType.IsAssignableFrom(entityType))
                    return Fail($"Subscriber '{method.Name}' receives a {parameterType.Name} but the page shows {entityType.Name}.");
                parameters.Add(SubscriberParameter.Record);
            }
            else if (parameterType.IsAssignableFrom(typeof(PageActionEvent)) && parameterType != typeof(object)) parameters.Add(SubscriberParameter.Event);
            else if (parameterType == typeof(IDataContext)) parameters.Add(SubscriberParameter.Data);
            else if (parameterType == typeof(ICurrentUser)) parameters.Add(SubscriberParameter.User);
            else if (parameterType == typeof(CancellationToken)) parameters.Add(SubscriberParameter.CancellationToken);
            else if (typeof(IIntegrationEvent).IsAssignableFrom(parameterType))
                return Fail($"Subscriber '{method.Name}' receives a {parameterType.Name}; an action subscriber receives PageActionEvent.");
            else if (parameterType.IsInterface || (parameterType.IsClass && parameterType != typeof(string) && parameterType != typeof(object))) parameters.Add(SubscriberParameter.Service);
            else
                return Fail($"Subscriber '{method.Name}' has a parameter of type {parameterType.Name}, which the dispatcher cannot provide.");
        }
        return new SubscriberMetadata(method, type, extension, null, null, null, null, parameters, page.ClrType, action.Name, attribute.ActionEvent);
    }

    private static JobMetadata? CompileJob(Type type, ExtensionMetadata extension, List<JobMetadata> jobs, List<MetadataError> errors)
    {
        var attribute = type.GetCustomAttribute<JobAttribute>();
        if (attribute is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"'{type.Name}' implements IJob and needs [Job(\"name\")].", type.FullName));
            return null;
        }
        if (!JobName().IsMatch(attribute.Name))
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"Job name '{attribute.Name}' must be letters, digits, hyphens or underscores (at most 80).", type.FullName));
            return null;
        }
        if (jobs.Any(j => j.Extension.Id == extension.Id && j.Name.Equals(attribute.Name, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"Job name '{attribute.Name}' is declared twice in extension '{extension.Id}'.", type.FullName));
            return null;
        }
        if (attribute.Cron is not null && attribute.Cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5)
        {
            errors.Add(new(MetadataErrorCodes.InvalidJob, $"Job '{attribute.Name}' has cron '{attribute.Cron}'; five fields are expected (minute hour day month weekday).", type.FullName));
            return null;
        }
        // Job queue: declared parameters, retries and category.
        var parameters = new List<JobParameterMetadata>();
        foreach (var parameter in type.GetCustomAttributes<JobParameterAttribute>(inherit: false))
        {
            if (string.IsNullOrWhiteSpace(parameter.Name) || !JobParameterName().IsMatch(parameter.Name))
                errors.Add(new(MetadataErrorCodes.InvalidJobParameter, $"Job '{attribute.Name}' declares parameter '{parameter.Name}'; a name is letters, digits, hyphens or underscores (at most 50) and starts with a letter.", type.FullName));
            else if (parameters.Any(p => p.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)))
                errors.Add(new(MetadataErrorCodes.InvalidJobParameter, $"Job '{attribute.Name}' declares parameter '{parameter.Name}' twice.", type.FullName));
            else
                parameters.Add(new JobParameterMetadata(parameter.Name, parameter.Required, parameter.Description));
        }
        if (attribute.MaxAttempts < 1 || attribute.RerunDelaySeconds < 0 || attribute.TimeoutMinutes < 0)
            errors.Add(new(MetadataErrorCodes.InvalidJobRetry, $"Job '{attribute.Name}' needs MaxAttempts of at least 1 and RerunDelaySeconds and TimeoutMinutes that are not negative.", type.FullName));
        if (attribute.Category is { } category && !JobCategory().IsMatch(category))
            errors.Add(new(MetadataErrorCodes.InvalidJobCategory, $"Job '{attribute.Name}' has category '{category}'; a category is upper-case letters, digits and hyphens (at most 20).", type.FullName));
        return new JobMetadata(type, attribute.Name, attribute.Caption ?? type.GetCustomAttribute<CaptionAttribute>()?.Key ?? attribute.Name, attribute.Cron, attribute.PerCompany, extension, attribute.TimeoutMinutes > 0 ? attribute.TimeoutMinutes : 60)
        {
            Parameters = parameters,
            MaxAttempts = Math.Max(1, attribute.MaxAttempts),
            RerunDelaySeconds = Math.Max(0, attribute.RerunDelaySeconds),
            Category = attribute.Category,
        };
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,79}$")]
    private static partial Regex JobName();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,49}$")]
    private static partial Regex JobParameterName();

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{0,19}$")]
    private static partial Regex JobCategory();

    /// <summary>DF0124: each <c>[IndirectPermission]</c> of the class and its methods names an installed table and some permission.</summary>
    private static void ValidateIndirectPermissions(Type type, Dictionary<Type, TableMetadata> tables, List<MetadataError> errors)
    {
        var members = new List<MemberInfo> { type };
        members.AddRange(type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly));
        foreach (var member in members)
            foreach (var attribute in member.GetCustomAttributes<IndirectPermissionAttribute>(inherit: false))
            {
                var where = member == type ? type.Name : $"{type.Name}.{member.Name}";
                if (!tables.ContainsKey(attribute.Table))
                    errors.Add(new(MetadataErrorCodes.InvalidIndirectPermission, $"'{where}' declares [IndirectPermission] on {attribute.Table.Name}, which is not an installed table.", type.FullName));
                else if ((attribute.Permission & TablePermission.All) == TablePermission.None)
                    errors.Add(new(MetadataErrorCodes.InvalidIndirectPermission, $"'{where}' declares [IndirectPermission] on {attribute.Table.Name} without any permission.", type.FullName));
            }
    }

    private static PermissionSetMetadata? CompilePermissionSet(Type type, ExtensionMetadata extension, Dictionary<Type, TableMetadata> tables, Dictionary<Type, PageMetadata> pages,
        IReadOnlyList<ReportMetadata> reports, List<PermissionSetMetadata> declared, List<MetadataError> errors)
    {
        var attribute = type.GetCustomAttribute<PermissionSetAttribute>();
        if (attribute is null)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"'{type.Name}' derives from PermissionSetDefinition and needs [PermissionSet(\"CODE\", \"Name\")].", type.FullName));
            return null;
        }
        var code = attribute.Code.Trim().ToUpperInvariant();
        if (code.Length is 0 or > 50 || code == "SUPER")
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set code '{attribute.Code}' is invalid (1 to 50 characters, not SUPER).", type.FullName));
            return null;
        }
        if (declared.Any(p => p.Code == code))
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set code '{code}' is declared twice.", type.FullName));
            return null;
        }
        PermissionSetLayout layout;
        try
        {
            layout = ((PermissionSetDefinition)Activator.CreateInstance(type)!).BuildLayout();
        }
        catch (Exception e)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"'{type.Name}'.Build failed: {e.GetBaseException().Message}", type.FullName));
            return null;
        }
        var entries = new List<(TableMetadata, TablePermission)>();
        var valid = true;
        foreach (var entry in layout.Tables)
        {
            if (!tables.TryGetValue(entry.EntityType, out var table))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants {entry.EntityType.Name}, which is not an installed table.", type.FullName));
                valid = false;
                continue;
            }
            entries.Add((table, entry.Permission));
        }
        var indirect = new List<(TableMetadata, TablePermission)>();
        foreach (var entry in layout.IndirectTables)
        {
            if (!tables.TryGetValue(entry.EntityType, out var table))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants indirect permissions on {entry.EntityType.Name}, which is not an installed table.", type.FullName));
                valid = false;
                continue;
            }
            indirect.Add((table, entry.Permission));
        }
        if (layout.AllTables != TablePermission.None)
            entries.AddRange(tables.Values.Where(t => t.Extension.Id == extension.Id).Select(t => (t, layout.AllTables)));
        var pageEntries = new List<PageMetadata>();
        foreach (var pageType in layout.Pages)
        {
            if (!pages.TryGetValue(pageType, out var page))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants {pageType.Name}, which is not an installed page.", type.FullName));
                valid = false;
                continue;
            }
            pageEntries.Add(page);
        }
        if (layout.AllPages)
            pageEntries.AddRange(pages.Values.Where(p => p.Extension.Id == extension.Id));
        var reportEntries = new List<ReportMetadata>();
        foreach (var reportType in layout.Reports)
        {
            if (reports.FirstOrDefault(r => r.ClrType == reportType) is { } report)
                reportEntries.Add(report);
            else
            {
                errors.Add(new(MetadataErrorCodes.InvalidPermissionSet, $"Permission set '{code}' grants {reportType.Name}, which is not an installed report.", type.FullName));
                valid = false;
            }
        }
        if (layout.AllReports)
            reportEntries.AddRange(reports.Where(r => r.Extension.Id == extension.Id));
        if (!valid) return null;
        // Several entries on the same table add up.
        var merged = entries.GroupBy(e => e.Item1).Select(g => (g.Key, g.Aggregate(TablePermission.None, (acc, e) => acc | e.Item2))).ToList();
        var mergedIndirect = indirect.GroupBy(e => e.Item1).Select(g => (g.Key, g.Aggregate(TablePermission.None, (acc, e) => acc | e.Item2))).ToList();
        return new PermissionSetMetadata(type, code, attribute.Name, extension, merged, pageEntries.Distinct().ToList()) { Reports = [.. reportEntries.Distinct()], Indirect = mergedIndirect };
    }
}
