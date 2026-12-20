using System.Reflection;
using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Codes of the comparison between an extension and its previous version (<see cref="ModelCompatibility"/>):
/// <c>DF0590</c>–<c>DF0597</c>. <c>dotnet dotfoundry check</c> writes them, and package validation reports them as
/// warnings when an installed version is updated.
/// </summary>
public static class CompatibilityErrors
{
    /// <summary>
    /// A table or stored field disappeared, changed its type, got shorter, became required or changed the primary key, or a
    /// field was declared <c>[Obsoleted(Removed)]</c> without having been <c>[Obsoleted(Pending)]</c> in a published version.
    /// Always an error: a new major version does not make it safe for the data.
    /// </summary>
    public const string DataChange = "DF0590";

    /// <summary>A value of the extension's own enum disappeared without being <c>[Obsoleted]</c> first, or changed its ordinal.</summary>
    public const string EnumValueRemoved = "DF0591";

    /// <summary>An integration event disappeared, or one of its properties disappeared or changed its type.</summary>
    public const string EventChanged = "DF0592";

    /// <summary>A page disappeared, or a named element, field, column or action of a page that other extensions may use as an anchor.</summary>
    public const string PageChanged = "DF0593";

    /// <summary>An API page disappeared, or one of its fields or actions, a field changed its type or became read-only, or an operation was turned off.</summary>
    public const string ApiChanged = "DF0594";

    /// <summary>A public type or member (or a protected one of a type that is not sealed) disappeared or changed its signature.</summary>
    public const string PublicApiChanged = "DF0595";

    /// <summary>There are breaking changes and the major version does not go up (the minor one, before 1.0).</summary>
    public const string VersionTooLow = "DF0596";

    /// <summary>The previous version could not be found, downloaded or compiled, so nothing was compared.</summary>
    public const string BaselineUnavailable = "DF0597";
}

/// <summary>
/// A difference between two versions of an extension that can break what depends on it: its data (<see cref="Data"/>,
/// always an error) or what other extensions and clients use (an error unless the major version goes up).
/// </summary>
public sealed record CompatibilityIssue(string Code, string Message, string? Object, bool Data)
{
    public override string ToString() => Object is null ? $"{Code}: {Message}" : $"{Code} ({Object}): {Message}";
}

/// <summary>
/// Compares the model of an extension with the model of a previous version of the same extension and lists what can break
/// its data, the extensions that depend on it and its API clients. Each model is compiled from the extension and its
/// dependencies only, so a page holds exactly the elements the extension declares.
/// </summary>
public static class ModelCompatibility
{
    /// <summary>The differences that break something, in the order tables, enums, events, pages, API pages and public C# API.</summary>
    public static IReadOnlyList<CompatibilityIssue> Compare(MetadataModel baseline, MetadataModel current, string extensionId)
    {
        var before = baseline.Extensions.FirstOrDefault(e => e.Id == extensionId)
            ?? throw new ArgumentException($"The baseline model has no extension '{extensionId}'.", nameof(baseline));
        var after = current.Extensions.FirstOrDefault(e => e.Id == extensionId)
            ?? throw new ArgumentException($"The current model has no extension '{extensionId}'.", nameof(current));
        var issues = new List<CompatibilityIssue>();
        // Types and members already reported by a more specific check, so the public API check does not repeat them.
        var reported = new HashSet<string>(StringComparer.Ordinal);
        CompareTables(baseline, current, extensionId, issues, reported);
        CompareEnums(baseline, current, before.Assembly, after.Assembly, issues, reported);
        CompareEvents(before.Assembly, after.Assembly, issues, reported);
        ComparePages(baseline, current, extensionId, issues, reported);
        ComparePublicApi(before.Assembly, after.Assembly, issues, reported);
        return issues;
    }

    /// <summary>
    /// Whether going from <paramref name="previous"/> to <paramref name="next"/> announces breaking changes: the major
    /// version goes up, or before 1.0 the minor one does (<c>0.3.x</c> to <c>0.4.0</c>).
    /// </summary>
    public static bool AllowsBreakingChanges(Version previous, Version next)
        => next.Major > previous.Major || (previous.Major == 0 && next.Major == 0 && next.Minor > previous.Minor);

    /// <summary>The lowest version that may break what <paramref name="previous"/> offered.</summary>
    public static Version NextBreakingVersion(Version previous)
        => previous.Major == 0 ? new Version(0, previous.Minor + 1, 0) : new Version(previous.Major + 1, 0, 0);

    private static void CompareTables(MetadataModel baseline, MetadataModel current, string extensionId, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var tables = current.Tables.Where(t => t.Extension.Id == extensionId && t.IsStored).ToDictionary(t => t.Name, StringComparer.Ordinal);
        var removed = current.RemovedTables.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var old in baseline.Tables.Where(t => t.Extension.Id == extensionId && t.IsStored))
        {
            var where = $"{old.Schema}.{old.Name}";
            if (!tables.TryGetValue(old.Name, out var table))
            {
                reported.Add(TypeName(old.ClrType));
                if (!removed.Contains(old.Name))
                    issues.Add(Data(where, $"Table '{old.Name}' ({old.ClrType.Name}) no longer exists. A table, like its class name when it declares no [Table] name, cannot just go away: mark it [Obsoleted(ObsoleteState.Pending)] and move its data in an upgrade step, publish that version, and declare it [Obsoleted(ObsoleteState.Removed)] in a later one."));
                else if (old.Obsolete != ObsoleteState.Pending)
                    issues.Add(Data(where, $"Table '{old.Name}' is declared [Obsoleted(ObsoleteState.Removed)] but the previous version did not mark it [Obsoleted(ObsoleteState.Pending)]: publish a version with Pending first, so the extensions that use it get a version to stop doing so."));
                continue;
            }
            if (table.DataPerCompany != old.DataPerCompany)
                issues.Add(Data(where, $"Table '{old.Name}' changes DataPerCompany from {old.DataPerCompany} to {table.DataPerCompany}: its rows cannot follow. Create a new table and move the data in an upgrade step."));
            var oldKey = string.Join(", ", old.PrimaryKey.Select(f => f.Name));
            var newKey = string.Join(", ", table.PrimaryKey.Select(f => f.Name));
            if (oldKey != newKey)
                issues.Add(Data(where, $"The primary key of '{old.Name}' changes from ({oldKey}) to ({newKey}). Create a new table and move the data in an upgrade step."));
            CompareFields(old, table, issues, reported);
        }
    }

    private static void CompareFields(TableMetadata old, TableMetadata table, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var fields = table.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var removed = table.RemovedFields.ToHashSet(StringComparer.Ordinal);
        foreach (var field in old.Fields.Where(f => f.IsStored))
        {
            var where = $"{old.Schema}.{old.Name}.{field.Name}";
            if (!fields.TryGetValue(field.Name, out var now))
            {
                reported.Add($"{TypeName(old.ClrType)}.{field.Property.Name}");
                if (!removed.Contains(field.Name))
                    issues.Add(Data(where, $"Field '{field.Name}' of '{old.Name}' no longer exists. A field, like its property name when it declares no [Field] name, cannot just go away: mark it [Obsoleted(ObsoleteState.Pending)] and move its data in an upgrade step, publish that version, and declare it [Obsoleted(ObsoleteState.Removed)] in a later one."));
                else if (field.Obsolete != ObsoleteState.Pending)
                    issues.Add(Data(where, $"Field '{field.Name}' of '{old.Name}' is declared [Obsoleted(ObsoleteState.Removed)] but the previous version did not mark it [Obsoleted(ObsoleteState.Pending)]: publish a version with Pending first."));
                continue;
            }
            reported.Add($"{TypeName(old.ClrType)}.{field.Property.Name}");
            if (!now.IsStored)
            {
                issues.Add(Data(where, $"Field '{field.Name}' of '{old.Name}' is no longer stored (it became calculated or a filter): its column and data would be lost. Add a new field instead and mark this one [Obsoleted]."));
                continue;
            }
            if (TypeChange(field.ClrType, now.ClrType) is { } change)
                issues.Add(Data(where, $"Field '{field.Name}' of '{old.Name}' {change}. Add a new field, move the data in an upgrade step and mark this one [Obsoleted]."));
            if (field.MaxLength is { } before ? now.MaxLength < before : now.MaxLength is not null)
                issues.Add(Data(where, $"Field '{field.Name}' of '{old.Name}' gets shorter ({Length(field.MaxLength)} to {Length(now.MaxLength)}): longer values would not fit. Keep the length, or add a new field and move the data in an upgrade step."));
            if (!field.IsRequired && now.IsRequired)
                issues.Add(Data(where, $"Field '{field.Name}' of '{old.Name}' becomes required: the rows without a value would not fit. Fill them in an upgrade step of a previous version, or keep it optional."));
        }
    }

    private static string Length(int? length) => length is { } value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unlimited";

    /// <summary>What changes in the column between two field types, or null if nothing does or the column only widens.</summary>
    private static string? TypeChange(Type before, Type after)
    {
        var from = Nullable.GetUnderlyingType(before) ?? before;
        var to = Nullable.GetUnderlyingType(after) ?? after;
        if (TypeName(from) != TypeName(to))
        {
            string[] integers = [typeof(short).FullName!, typeof(int).FullName!, typeof(long).FullName!];
            var a = Array.IndexOf(integers, TypeName(from));
            var b = Array.IndexOf(integers, TypeName(to));
            if (a < 0 || b <= a)
                return $"changes its type from {Display(from)} to {Display(to)}";
        }
        if (from.IsValueType && Nullable.GetUnderlyingType(before) is not null && Nullable.GetUnderlyingType(after) is null)
            return $"stops accepting no value ({Display(from)}? to {Display(to)})";
        return null;
    }

    private static void CompareEnums(MetadataModel baseline, MetadataModel current, Assembly before, Assembly after, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var enums = current.Enums.ToDictionary(e => TypeName(e.ClrType), StringComparer.Ordinal);
        var beforeName = before.GetName().Name;
        foreach (var old in baseline.Enums)
        {
            var own = old.Values.Where(v => v.Assembly.GetName().Name == beforeName).ToList();
            if (own.Count == 0)
                continue;
            var now = enums.GetValueOrDefault(TypeName(old.ClrType));
            foreach (var value in own)
            {
                var where = $"{old.ClrType.Name}.{value.Name}";
                if (value.Field is { DeclaringType: { } declaring } field)
                    reported.Add($"{TypeName(declaring)}.{field.Name}");
                var match = now?.Values.FirstOrDefault(v => v.Name == value.Name && v.Assembly.GetName().Name == after.GetName().Name);
                if (match is null)
                {
                    if (value.Obsolete is null)
                        issues.Add(Contract(CompatibilityErrors.EnumValueRemoved, where, $"Value '{value.Name}' of {old.ClrType.Name} no longer exists: rows and extensions that use it would find an unknown value. Mark it [Obsoleted] for a version before removing it."));
                }
                else if (match.Ordinal != value.Ordinal)
                    issues.Add(new(CompatibilityErrors.EnumValueRemoved, $"Value '{value.Name}' of {old.ClrType.Name} changes its ordinal from {value.Ordinal} to {match.Ordinal}: the stored rows would show another value. Keep the ordinal.", where, Data: true));
            }
        }
    }

    private static void CompareEvents(Assembly before, Assembly after, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var types = ExportedTypes(after).ToDictionary(TypeName, StringComparer.Ordinal);
        foreach (var old in ExportedTypes(before).Where(t => typeof(IIntegrationEvent).IsAssignableFrom(t)))
        {
            var name = TypeName(old);
            if (!types.TryGetValue(name, out var now) || !typeof(IIntegrationEvent).IsAssignableFrom(now))
            {
                reported.Add(name);
                issues.Add(Contract(CompatibilityErrors.EventChanged, name, $"Integration event '{old.Name}' no longer exists: the extensions that subscribe to it or publish it would fail to load. Keep it, and mark it [Obsolete] in C# if it is no longer raised."));
                continue;
            }
            var properties = now.GetProperties(BindingFlags.Public | BindingFlags.Instance).ToDictionary(p => p.Name, StringComparer.Ordinal);
            foreach (var property in old.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (properties.TryGetValue(property.Name, out var match) && TypeName(match.PropertyType) == TypeName(property.PropertyType))
                    continue;
                // One issue per property; its constructor and the rest of the type change with it.
                reported.Add(name);
                issues.Add(Contract(CompatibilityErrors.EventChanged, $"{name}.{property.Name}", match is null
                    ? $"Property '{property.Name}' of event '{old.Name}' no longer exists: the subscribers that read it would fail. Keep it."
                    : $"Property '{property.Name}' of event '{old.Name}' changes its type from {Display(property.PropertyType)} to {Display(match.PropertyType)}: the subscribers that read it would fail. Add a new property instead."));
            }
        }
    }

    private static void ComparePages(MetadataModel baseline, MetadataModel current, string extensionId, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var pages = current.Pages.Where(p => p.Extension.Id == extensionId).ToList();
        var byName = pages.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var apis = pages.Where(p => p.Api is not null).ToDictionary(p => ApiKey(p.Api!), StringComparer.Ordinal);
        foreach (var old in baseline.Pages.Where(p => p.Extension.Id == extensionId))
        {
            if (old.Api is { } api)
                CompareApi(old, api, apis.GetValueOrDefault(ApiKey(api)), issues, reported);
            else if (!byName.TryGetValue(old.Name, out var page))
            {
                reported.Add(TypeName(old.ClrType));
                issues.Add(Contract(CompatibilityErrors.PageChanged, old.Name, $"Page '{old.ClrType.Name}' no longer exists: the pages that link to it, open it or extend it in other extensions would fail."));
            }
            else
                CompareAnchors(old, page, issues, reported);
        }
    }

    private static void CompareAnchors(PageMetadata old, PageMetadata page, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var anchors = Anchors(page).ToHashSet(StringComparer.Ordinal);
        foreach (var name in Anchors(old).Distinct().Where(n => !anchors.Contains(n)))
            issues.Add(Contract(CompatibilityErrors.PageChanged, $"{old.Name}/{name}", $"Page '{old.ClrType.Name}' no longer has the element '{name}': page extensions in other extensions may place things next to it or change it. Keep it, or give what replaces it that name with .Name(\"{name}\")."));
        var actions = page.Actions.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var action in old.Actions.Where(a => !actions.Contains(a.Name)))
            reported.Add($"{TypeName(action.Method.DeclaringType!)}.{action.Method.Name}");
        foreach (var action in old.Actions.Select(a => a.Name).Distinct().Where(a => !actions.Contains(a)))
            issues.Add(Contract(CompatibilityErrors.PageChanged, $"{old.Name}/{action}", $"Page '{old.ClrType.Name}' no longer has the action '{action}': subscribers and page extensions in other extensions may use it."));
    }

    /// <summary>The names another extension can refer to on a page: elements of the three zones, fields of its groups and its columns.</summary>
    private static IEnumerable<string> Anchors(PageMetadata page)
        => PageLayoutTree.All(page.Layout).Select(e => e.Name)
            .Concat(page.Layout.Groups.SelectMany(g => g.Fields).Select(f => f.ElementName))
            .Concat(page.Layout.Columns.Select(c => c.ElementName));

    private static string ApiKey(ApiMetadata api) => $"{api.Route}/{api.EntitySetName}";

    private static void CompareApi(PageMetadata old, ApiMetadata api, PageMetadata? page, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var where = ApiKey(api);
        if (page?.Api is not { } now)
        {
            reported.Add(TypeName(old.ClrType));
            issues.Add(Contract(CompatibilityErrors.ApiChanged, where, $"API page '{old.ClrType.Name}' ({where}) no longer exists: its clients would get 404. Keep it, or publish the change in a new API version (v2.0) next to it."));
            return;
        }
        foreach (var field in api.Fields)
        {
            var match = now.FindField(field.Name);
            if (match is null)
                issues.Add(Contract(CompatibilityErrors.ApiChanged, $"{where}/{field.Name}", $"Property '{field.Name}' of {where} no longer exists: the clients that read or write it would fail. Keep it, or publish a new API version."));
            else if (TypeName(Nullable.GetUnderlyingType(match.Field.ClrType) ?? match.Field.ClrType) != TypeName(Nullable.GetUnderlyingType(field.Field.ClrType) ?? field.Field.ClrType))
                issues.Add(Contract(CompatibilityErrors.ApiChanged, $"{where}/{field.Name}", $"Property '{field.Name}' of {where} changes its type from {Display(field.Field.ClrType)} to {Display(match.Field.ClrType)}: its clients would fail. Publish a new API version."));
            else if (field.Writable && !match.Writable)
                issues.Add(Contract(CompatibilityErrors.ApiChanged, $"{where}/{field.Name}", $"Property '{field.Name}' of {where} becomes read-only: the clients that write it would get an error. Publish a new API version."));
        }
        foreach (var (operation, was, @is) in new[] { ("insert", api.InsertAllowed, now.InsertAllowed), ("modify", api.ModifyAllowed, now.ModifyAllowed), ("delete", api.DeleteAllowed, now.DeleteAllowed) })
            if (was && !@is)
                issues.Add(Contract(CompatibilityErrors.ApiChanged, where, $"{where} no longer allows {operation}: the clients that do it would get an error. Publish a new API version."));
        foreach (var (key, action) in api.Actions.Where(a => !now.Actions.ContainsKey(a.Key)))
            reported.Add($"{TypeName(action.Method.DeclaringType!)}.{action.Method.Name}");
        foreach (var action in api.Actions.Keys.Where(a => !now.Actions.ContainsKey(a)))
            issues.Add(Contract(CompatibilityErrors.ApiChanged, $"{where}/{action}", $"Action '{action}' of {where} no longer exists: the clients that call it would get 404. Keep it, or publish a new API version."));
    }

    private static void ComparePublicApi(Assembly before, Assembly after, List<CompatibilityIssue> issues, HashSet<string> reported)
    {
        var types = ExportedTypes(after).ToDictionary(TypeName, StringComparer.Ordinal);
        foreach (var old in ExportedTypes(before))
        {
            var name = TypeName(old);
            if (reported.Contains(name))
                continue;
            if (!types.TryGetValue(name, out var now))
            {
                issues.Add(Contract(CompatibilityErrors.PublicApiChanged, name, $"Public type '{name}' no longer exists: the extensions that use it would fail to load. Keep it, or make it internal in a new major version."));
                continue;
            }
            if (Kind(old) != Kind(now))
            {
                issues.Add(Contract(CompatibilityErrors.PublicApiChanged, name, $"Public type '{name}' changes from {Kind(old)} to {Kind(now)}: the extensions that use it would fail to load."));
                continue;
            }
            var members = Members(now).ToHashSet(StringComparer.Ordinal);
            foreach (var (member, signature) in MemberSignatures(old).Where(m => !members.Contains(m.Signature)))
            {
                if (reported.Contains($"{name}.{member}"))
                    continue;
                issues.Add(Contract(CompatibilityErrors.PublicApiChanged, $"{name}.{member}", $"'{signature}' no longer exists or changes its signature: the extensions that use it would fail. Keep it (an overload can add parameters), or mark it [Obsolete] and remove it in a new major version."));
            }
        }
    }

    private static string Kind(Type type) => type.IsInterface ? "interface" : type.IsEnum ? "enum" : type.IsValueType ? "struct"
        : typeof(Delegate).IsAssignableFrom(type) ? "delegate" : type.IsAbstract && type.IsSealed ? "static class" : "class";

    private static IEnumerable<string> Members(Type type) => MemberSignatures(type).Select(m => m.Signature);

    /// <summary>The members another assembly can use: public ones, and protected ones of a type that can be derived from.</summary>
    private static IEnumerable<(string Member, string Signature)> MemberSignatures(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var derivable = !type.IsSealed && !type.IsValueType;
        bool Visible(MethodBase? method) => method is not null && (method.IsPublic || derivable && (method.IsFamily || method.IsFamilyOrAssembly));
        foreach (var member in type.GetMembers(all))
        {
            if (member.Name.Contains('<', StringComparison.Ordinal))
                continue;
            switch (member)
            {
                case ConstructorInfo constructor when Visible(constructor):
                    yield return (".ctor", $"{Display(type)}({Parameters(constructor)})");
                    break;
                case MethodInfo method when Visible(method) && (!method.IsSpecialName || method.Name.StartsWith("op_", StringComparison.Ordinal)):
                    var arity = method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>" : "";
                    yield return (method.Name, $"{(method.IsStatic ? "static " : "")}{TypeName(method.ReturnType)} {Display(type)}.{method.Name}{arity}({Parameters(method)})");
                    break;
                case PropertyInfo property when Visible(property.GetMethod) || Visible(property.SetMethod):
                    var accessors = (Visible(property.GetMethod) ? "get; " : "") + (Visible(property.SetMethod) ? "set; " : "");
                    var indexer = property.GetIndexParameters() is { Length: > 0 } index ? $"[{string.Join(", ", index.Select(p => TypeName(p.ParameterType)))}]" : "";
                    yield return (property.Name, $"{TypeName(property.PropertyType)} {Display(type)}.{property.Name}{indexer} {{ {accessors}}}");
                    break;
                case FieldInfo field when field.IsPublic || derivable && (field.IsFamily || field.IsFamilyOrAssembly):
                    yield return (field.Name, $"{(field.IsLiteral ? "const " : field.IsStatic ? "static " : "")}{TypeName(field.FieldType)} {Display(type)}.{field.Name}");
                    break;
                case EventInfo @event when Visible(@event.AddMethod):
                    yield return (@event.Name, $"event {TypeName(@event.EventHandlerType!)} {Display(type)}.{@event.Name}");
                    break;
            }
        }
    }

    private static string Parameters(MethodBase method) => string.Join(", ", method.GetParameters().Select(p =>
        (p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "") + TypeName(p.ParameterType)));

    /// <summary>Public types, including nested public ones, without compiler-generated ones; empty if the assembly cannot be read.</summary>
    private static IEnumerable<Type> ExportedTypes(Assembly assembly)
    {
        Type[] types;
        try { types = assembly.GetExportedTypes(); }
        catch (ReflectionTypeLoadException e) { types = [.. e.Types.Where(t => t is { IsVisible: true })!]; }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException) { return []; }
        return types.Where(t => !t.Name.Contains('<', StringComparison.Ordinal));
    }

    /// <summary>
    /// A type name that does not depend on which load context loaded the type: two versions of an extension are loaded
    /// side by side, so their types are compared by name.
    /// </summary>
    private static string TypeName(Type type)
    {
        if (type.IsGenericParameter) return type.Name;
        if (type.IsByRef) return TypeName(type.GetElementType()!);
        if (type.IsArray) return $"{TypeName(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]";
        if (type.IsPointer) return $"{TypeName(type.GetElementType()!)}*";
        var name = type.IsNested ? $"{TypeName(type.DeclaringType!)}+{type.Name}" : $"{type.Namespace}{(type.Namespace is null ? "" : ".")}{type.Name}";
        return type.IsGenericType && !type.IsGenericTypeDefinition
            ? $"{name}[{string.Join(", ", type.GetGenericArguments().Select(TypeName))}]"
            : name;
    }

    private static string Display(Type type) => Nullable.GetUnderlyingType(type) is { } inner ? Display(inner) + "?"
        : type.IsGenericType && type.Name.IndexOf('`', StringComparison.Ordinal) is var tick and > 0
            ? $"{type.Name[..tick]}<{string.Join(", ", type.GetGenericArguments().Select(Display))}>"
        : type.Name;

    private static CompatibilityIssue Data(string where, string message) => new(CompatibilityErrors.DataChange, message, where, Data: true);

    private static CompatibilityIssue Contract(string code, string where, string message) => new(code, message, where, Data: false);
}
