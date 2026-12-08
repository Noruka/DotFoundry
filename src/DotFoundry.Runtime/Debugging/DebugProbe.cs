using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using DotFoundry.Runtime.Extensibility;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// The call the instrumenter adds at every line of an extension package (<see cref="PackageInstrumenter"/>). The line first
/// reads <see cref="Armed"/>; only while a debug session is open in the process does it build the array of variables and
/// call <see cref="Hit"/>, which records the line only if the running execution belongs to a debug session.
/// </summary>
public static class DebugProbe
{
    /// <summary>
    /// Whether some debug session is open in this process. Not volatile on purpose: the instrumented code imports the field
    /// by its plain signature, and a line that sees the change a moment late only misses that line.
    /// </summary>
    public static bool Armed;

    [ThreadStatic] private static bool _inside;

    private static readonly AsyncLocal<DebugTrace?> Watched = new();

    /// <summary>
    /// The recording of platform work that runs extension code outside an <see cref="ExtensionExecution"/>: a record saved
    /// from a page or the API (its table hooks) or a field validated without data access (<see cref="DebugWatch"/>).
    /// </summary>
    internal static DebugTrace? Watching => Watched.Value;

    /// <summary>The trace that records the running code: the execution's, or the watched save or validation.</summary>
    internal static DebugTrace? Current => ExtensionExecution.Current?.Debug ?? Watched.Value;

    /// <summary>Makes <paramref name="trace"/> current until the returned scope is disposed; call it from the method that awaits the work.</summary>
    internal static IDisposable Watch(DebugTrace trace)
    {
        var previous = Watched.Value;
        Watched.Value = trace;
        return new WatchScope(previous, trace);
    }

    private sealed class WatchScope(DebugTrace? previous, DebugTrace trace) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Watched.Value = previous;
            trace.End();
        }
    }

    static DebugProbe() => AppDomain.CurrentDomain.FirstChanceException += (_, e) => Thrown(e.Exception);

    /// <summary>Called by instrumented code: <paramref name="values"/> are <c>this</c>, the arguments and the locals in scope, in the order of <see cref="ProbePoint.Names"/>.</summary>
    public static void Hit(int method, int point, object?[] values)
    {
        if (_inside || Current is not { } trace)
            return;
        // Reading a property of a captured object runs package code, which is instrumented too.
        _inside = true;
        try
        {
            trace.Hit(method, point, values);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            trace.Capture.Fail(ex);
        }
        finally
        {
            _inside = false;
        }
    }

    private static void Thrown(Exception exception)
    {
        if (!Armed || _inside || Current is not { } trace)
            return;
        _inside = true;
        try
        {
            trace.Thrown(exception);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            trace.Capture.Fail(ex);
        }
        finally
        {
            _inside = false;
        }
    }

    /// <summary>Sets <see cref="Armed"/> from the number of open debug sessions.</summary>
    internal static void Arm(bool armed) => Volatile.Write(ref Armed, armed);
}

/// <summary>A line of an instrumented method: where it is in the source and the names of the values its probe passes.</summary>
public sealed record ProbePoint(int Index, string? Document, int Line, int Column, int EndLine, int EndColumn, IReadOnlyList<string> Names);

/// <summary>An instrumented method, with its readable name (<see cref="ProbeNames"/>) and its lines.</summary>
public sealed record ProbeMethod(int Id, ProbeAssembly Assembly, string Type, string Name, IReadOnlyList<ProbePoint> Points);

/// <summary>
/// An instrumented assembly as it was built: the MVID and PDB id of the original, so a snapshot can tell whether the
/// source the developer has open is the one that ran.
/// </summary>
public sealed record ProbeAssembly(string Name, string Version, Guid Mvid, string? PdbId, string ExtensionId);

/// <summary>Every instrumented method of the process, by the id its probes pass. Ids are never reused.</summary>
public static class ProbeRegistry
{
    private static readonly ConcurrentDictionary<int, ProbeMethod> Methods = new();
    private static int _last;

    internal static int Reserve() => Interlocked.Increment(ref _last);

    internal static void Register(ProbeMethod method) => Methods[method.Id] = method;

    public static ProbeMethod? Find(int id) => Methods.TryGetValue(id, out var method) ? method : null;
}

/// <summary>
/// Readable names for compiler-generated code: an async method's state machine, an iterator or a lambda is shown as the
/// method the developer wrote.
/// </summary>
public static class ProbeNames
{
    /// <summary>The source-level type and method of <paramref name="method"/>.</summary>
    public static (string Type, string Method) Of(MethodBase method)
        => Of(method.DeclaringType?.FullName ?? string.Empty, method.Name);

    /// <summary>The same from the metadata names (nested types separated by <c>+</c> or <c>/</c>).</summary>
    public static (string Type, string Method) Of(string typeName, string methodName)
    {
        var parts = typeName.Replace('/', '+').Split('+').ToList();
        var suffix = string.Empty;
        // A state machine or a closure class: the method is in the generated type's name, the type is its container.
        while (parts.Count > 1 && parts[^1].StartsWith('<'))
        {
            var generated = parts[^1];
            parts.RemoveAt(parts.Count - 1);
            if (SourceName(generated) is { Length: > 0 } source && methodName is "MoveNext" or "System.Collections.IEnumerator.MoveNext")
                methodName = source;
        }
        if (methodName.StartsWith('<') && SourceName(methodName) is { Length: > 0 } outer)
        {
            methodName = outer;
            suffix = " (lambda)";
        }
        return (string.Join('.', parts), methodName + suffix);
    }

    /// <summary>A local of a state machine or closure field: <c>&lt;total&gt;5__2</c> is <c>total</c>; compiler plumbing is null.</summary>
    public static string? FieldName(string name)
    {
        if (!name.StartsWith('<'))
            return name;
        if (name.StartsWith("<>4__this", StringComparison.Ordinal))
            return "this";
        if (name.StartsWith("<>", StringComparison.Ordinal))
            return null;
        var end = name.IndexOf('>');
        return end > 1 && name.AsSpan(end + 1).StartsWith("5__") ? name[1..end] : null;
    }

    private static string? SourceName(string generated)
    {
        var end = generated.IndexOf('>');
        return end > 1 ? generated[1..end] : null;
    }

    /// <summary>Whether a frame of a stack trace is package code (loaded in an extension load context).</summary>
    public static bool IsPackageFrame(StackFrame frame) => frame.GetMethod()?.DeclaringType is { } type && ExtensionExecution.IsPackageCode(type);
}
