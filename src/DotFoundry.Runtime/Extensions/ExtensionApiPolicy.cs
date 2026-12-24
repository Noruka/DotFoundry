#pragma warning disable IDE0005 // The analyzer project, which has no implicit usings, compiles this file too.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// The rules of <see cref="ExtensionApiRules"/> plus what the instance adds with <c>DotFoundry:Extensions:AllowedApis</c>,
/// ready to answer whether an extension may use a type or member. Linked into the analyzer and the CLI, so it only uses
/// what <c>netstandard2.0</c> has.
/// </summary>
#if DOTFOUNDRY_LINKED
internal
#else
public
#endif
sealed class ExtensionApiPolicy
{
    private static readonly char[] ArgumentSeparator = { ',' };

    private readonly HashSet<string> _assemblies;
    private readonly HashSet<string> _namespaces;
    private readonly Dictionary<string, HashSet<string>> _onlyTypes;
    private readonly HashSet<string> _deniedTypes;
    private readonly Dictionary<string, string[]> _deniedMembers;
    private readonly Dictionary<string, HashSet<string>> _onlyMembers;
    private readonly HashSet<string> _allowedTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _allowedMembers = new(StringComparer.Ordinal);

    /// <summary>The platform's rules with nothing added.</summary>
    public static ExtensionApiPolicy Default { get; } = new(Array.Empty<string>(), false);

    /// <param name="allowedApis">Additions: <c>namespace:N</c>, <c>type:N.T</c> or <c>member:N.T.Member</c>.</param>
    /// <param name="unrestricted">Whether findings are only warnings (<c>DotFoundry:Extensions:Unrestricted</c>).</param>
    public ExtensionApiPolicy(IEnumerable<string> allowedApis, bool unrestricted)
    {
        Unrestricted = unrestricted;
        _assemblies = new HashSet<string>(ExtensionApiRules.Assemblies, StringComparer.OrdinalIgnoreCase);
        _namespaces = new HashSet<string>(ExtensionApiRules.Namespaces, StringComparer.Ordinal);
        _onlyTypes = ExtensionApiRules.OnlyTypes.ToDictionary(p => p.Key, p => new HashSet<string>(p.Value, StringComparer.Ordinal), StringComparer.Ordinal);
        _deniedTypes = new HashSet<string>(ExtensionApiRules.DeniedTypes, StringComparer.Ordinal);
        _deniedMembers = new Dictionary<string, string[]>(ExtensionApiRules.DeniedMembers, StringComparer.Ordinal);
        _onlyMembers = ExtensionApiRules.OnlyMembers.ToDictionary(p => p.Key, p => new HashSet<string>(p.Value, StringComparer.Ordinal), StringComparer.Ordinal);
        var invalid = new List<string>();
        foreach (var raw in allowedApis)
        {
            var entry = raw?.Trim() ?? string.Empty;
            var colon = entry.IndexOf(':');
            var kind = colon > 0 ? entry.Substring(0, colon) : string.Empty;
            var name = colon > 0 ? entry.Substring(colon + 1).Trim() : string.Empty;
            if (name.Length == 0 || name.Any(char.IsWhiteSpace))
            {
                invalid.Add(entry);
                continue;
            }
            switch (kind)
            {
                case "namespace":
                    _namespaces.Add(name);
                    _onlyTypes.Remove(name);
                    break;
                case "type":
                    _allowedTypes.Add(name);
                    break;
                case "member" when name.LastIndexOf('.') > 0:
                    _allowedMembers.Add(name);
                    break;
                default:
                    invalid.Add(entry);
                    break;
            }
            AllowedApis.Add(entry);
        }
        InvalidEntries = invalid;
    }

    /// <summary>Whether findings are reported as warnings instead of rejecting the package.</summary>
    public bool Unrestricted { get; }

    /// <summary>The additions the instance configured, as written.</summary>
    public List<string> AllowedApis { get; } = new();

    /// <summary>Entries of <c>AllowedApis</c> that could not be read (error <c>DF0411</c> at startup).</summary>
    public IReadOnlyList<string> InvalidEntries { get; }

    /// <summary>Whether an extension may reference this host assembly at all (its types are checked next).</summary>
    public bool IsAllowedAssembly(string name)
        => _assemblies.Contains(name) || ExtensionApiRules.AssemblyPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) || name.Equals("System", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why a type of a host assembly is not allowed, or null if it is. Nested types are <c>Namespace.Outer+Inner</c>.</summary>
    public string? CheckType(string fullName)
    {
        var outer = fullName.Split('+')[0];
        if (_allowedTypes.Contains(outer))
            return null;
        var dot = outer.LastIndexOf('.');
        var ns = dot < 0 ? string.Empty : outer.Substring(0, dot);
        var name = fullName.Substring(dot + 1);
        if (!_namespaces.Contains(ns))
            return $"the namespace {(ns.Length == 0 ? "(global)" : ns)} is not available to extensions";
        if (_deniedTypes.Contains(outer))
            return $"{outer} is not available to extensions";
        if (_onlyTypes.TryGetValue(ns, out var only) && !only.Contains(name) && !only.Contains(outer.Substring(dot + 1)))
            return $"only some types of {ns} are available to extensions";
        return null;
    }

    /// <summary>Whether a member of an allowed type is denied. <paramref name="parameters"/> are the full names of its parameter types.</summary>
    public bool IsDeniedMember(string typeFullName, string member, IReadOnlyList<string> parameters)
    {
        if (_allowedMembers.Contains(typeFullName + "." + member))
            return false;
        if (_onlyMembers.TryGetValue(typeFullName, out var only))
            return !only.Contains(member);
        if (!_deniedMembers.TryGetValue(typeFullName, out var denied))
            return false;
        foreach (var rule in denied)
        {
            var open = rule.IndexOf('(');
            if (open < 0)
            {
                if (rule == member) return true;
                continue;
            }
            if (rule.Substring(0, open) != member)
                continue;
            var list = rule.Substring(open + 1, rule.Length - open - 2).Split(ArgumentSeparator, StringSplitOptions.RemoveEmptyEntries);
            var prefix = list.Length > 0 && list[list.Length - 1] == "...";
            var types = prefix ? list.Take(list.Length - 1).ToArray() : list;
            if (prefix ? parameters.Count >= types.Length && types.Select((t, i) => t == parameters[i]).All(x => x)
                       : parameters.Count == types.Length && types.Select((t, i) => t == parameters[i]).All(x => x))
                return true;
        }
        return false;
    }

    /// <summary>The SDK alternative for a rejected API, to add to the message.</summary>
    public static string? AlternativeFor(string fullName)
        => ExtensionApiRules.Alternatives.FirstOrDefault(a => fullName.StartsWith(a.Key, StringComparison.Ordinal)).Value;
}
