using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.Data.Querying;

/// <summary>
/// The generic definitions of the LINQ methods that the run-time queries are built with. Searching the overloads by
/// reflection costs far more than building the expression, so each one is resolved once.
/// </summary>
internal static class LinqMethods
{
    // ---- Queryable ----

    public static readonly MethodInfo Where = Queryables(nameof(Queryable.Where), m => SelectorArity(m) == 2);
    public static readonly MethodInfo Select = Queryables(nameof(Queryable.Select), m => SelectorArity(m) == 2);
    public static readonly MethodInfo SelectMany = Queryables(nameof(Queryable.SelectMany), m => m.GetParameters().Length == 3 && SelectorArity(m) == 2);
    public static readonly MethodInfo DefaultIfEmpty = Queryables(nameof(Queryable.DefaultIfEmpty), 1);
    public static readonly MethodInfo GroupBy = Queryables(nameof(Queryable.GroupBy), 2);
    public static readonly MethodInfo OrderBy = Queryables(nameof(Queryable.OrderBy), 2);
    public static readonly MethodInfo OrderByDescending = Queryables(nameof(Queryable.OrderByDescending), 2);
    public static readonly MethodInfo ThenBy = Queryables(nameof(Queryable.ThenBy), 2);
    public static readonly MethodInfo ThenByDescending = Queryables(nameof(Queryable.ThenByDescending), 2);
    public static readonly MethodInfo Skip = Queryables(nameof(Queryable.Skip), m => m.GetParameters()[1].ParameterType == typeof(int));
    public static readonly MethodInfo Take = Queryables(nameof(Queryable.Take), m => m.GetParameters()[1].ParameterType == typeof(int));
    public static readonly MethodInfo Count = Queryables(nameof(Queryable.Count), 1);
    public static readonly MethodInfo Any = Queryables(nameof(Queryable.Any), 1);
    public static readonly MethodInfo FirstOrDefault = Queryables(nameof(Queryable.FirstOrDefault), 1);
    public static readonly MethodInfo Min = Queryables(nameof(Queryable.Min), m => m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);
    public static readonly MethodInfo Max = Queryables(nameof(Queryable.Max), m => m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);

    // ---- Enumerable: over the rows of a group, or a list in memory ----

    public static readonly MethodInfo ListContains = Enumerables(nameof(Enumerable.Contains), m => m.GetParameters().Length == 2);
    public static readonly MethodInfo GroupCount = Enumerables(nameof(Enumerable.Count), m => m.GetParameters().Length == 1);
    public static readonly MethodInfo GroupCountWhere = Enumerables(nameof(Enumerable.Count), m => m.GetParameters().Length == 2);
    public static readonly MethodInfo GroupLongCount = Enumerables(nameof(Enumerable.LongCount), m => m.GetParameters().Length == 1);
    public static readonly MethodInfo GroupLongCountWhere = Enumerables(nameof(Enumerable.LongCount), m => m.GetParameters().Length == 2);
    public static readonly MethodInfo GroupMin = Enumerables(nameof(Enumerable.Min), IsGroupSelector);
    public static readonly MethodInfo GroupMax = Enumerables(nameof(Enumerable.Max), IsGroupSelector);

    // ---- EF Core ----

    public static readonly MethodInfo CountAsync = typeof(EntityFrameworkQueryableExtensions).GetMethods()
        .Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.CountAsync) && m.GetParameters().Length == 2);

    private static readonly ConcurrentDictionary<(string Name, Type Result), MethodInfo> Totals = new();
    private static readonly ConcurrentDictionary<(string Name, Type Result), MethodInfo> GroupTotals = new();

    /// <summary>The <c>Queryable.Sum</c> or <c>Average</c> overload whose selector returns <paramref name="type"/>.</summary>
    public static MethodInfo Total(string name, Type type) => Totals.GetOrAdd((name, type), static key =>
        Queryables(key.Name, m => m.GetParameters().Length == 2
            && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments() is [_, var result] && result == key.Result));

    /// <summary>The <c>Enumerable.Sum</c> or <c>Average</c> overload whose selector returns <paramref name="type"/>.</summary>
    public static MethodInfo GroupTotal(string name, Type type) => GroupTotals.GetOrAdd((name, type), static key =>
        Enumerables(key.Name, m => m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 2
            && m.GetParameters()[1].ParameterType.GetGenericArguments()[1] == key.Result));

    private static MethodInfo Queryables(string name, int parameters)
        => Queryables(name, m => m.GetParameters().Length == parameters && (name != nameof(Queryable.GroupBy) || m.GetGenericArguments().Length == 2));

    private static MethodInfo Queryables(string name, Func<MethodInfo, bool> overload)
        => typeof(Queryable).GetMethods().Single(m => m.Name == name && overload(m));

    private static MethodInfo Enumerables(string name, Func<MethodInfo, bool> overload)
        => typeof(Enumerable).GetMethods().Single(m => m.Name == name && overload(m));

    /// <summary>How many type arguments the delegate of the selector has: 2 without the row index, 3 with it.</summary>
    private static int SelectorArity(MethodInfo method)
        => method.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length;

    private static bool IsGroupSelector(MethodInfo method)
        => method.GetParameters().Length == 2 && method.GetGenericArguments().Length == 2 && method.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2;
}
