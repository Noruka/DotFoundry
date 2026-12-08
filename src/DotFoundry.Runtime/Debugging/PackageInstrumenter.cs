using System.Reflection.PortableExecutable;
using BlobContentId = System.Reflection.Metadata.BlobContentId;
using DebugDirectoryEntryType = System.Reflection.PortableExecutable.DebugDirectoryEntryType;
using MetadataReaderProvider = System.Reflection.Metadata.MetadataReaderProvider;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// Rewrites a package's assemblies so they can be debugged in a shared process: before every line (sequence point) of
/// every method it adds <c>if (DebugProbe.Armed) DebugProbe.Hit(method, line, [this, arguments, locals])</c>. Only the
/// package's own assemblies with symbols are touched, never the SDK or the BCL; an assembly without a PDB is loaded as it
/// is. The rewritten assembly gets a new PDB with the same lines, loaded with it, so stack traces keep pointing at the source.
/// Runs after <see cref="AssemblyInspector"/> has accepted the original, and adds nothing but calls to
/// <see cref="DebugProbe"/>.
/// </summary>
public static class PackageInstrumenter
{
    /// <summary>
    /// The package's assemblies after instrumenting, the new PDB of each instrumented one, which were instrumented and why
    /// the others were not.
    /// </summary>
    public sealed record Result(IReadOnlyDictionary<string, byte[]> Assemblies, IReadOnlyDictionary<string, byte[]> Symbols, IReadOnlyList<string> Instrumented, IReadOnlyList<string> Skipped);

    private const string IsByRefLike = "System.Runtime.CompilerServices.IsByRefLikeAttribute";
    private const GenericParameterAttributes AllowByRefLike = (GenericParameterAttributes)0x0020;

    public static Result Instrument(IReadOnlyDictionary<string, byte[]> assemblies, IReadOnlyDictionary<string, byte[]>? symbols, Func<string, bool> shared, string extensionId)
    {
        var output = new Dictionary<string, byte[]>(assemblies, StringComparer.OrdinalIgnoreCase);
        var pdbs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        List<string> instrumented = [], skipped = [];
        using var resolver = new PackageResolver(assemblies);
        foreach (var (name, bytes) in assemblies)
        {
            if (shared(name))
                continue;
            byte[]? pdb = null;
            if (!PackageSymbols.HasEmbeddedPdb(bytes) && (symbols is null || !symbols.TryGetValue(name, out pdb)))
            {
                skipped.Add($"{name}: no symbols");
                continue;
            }
            try
            {
                (output[name], pdbs[name]) = Rewrite(bytes, pdb, resolver, extensionId);
                instrumented.Add(name);
            }
            catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or NotSupportedException
                or AssemblyResolutionException or ArgumentException or IOException or Mono.Cecil.Cil.SymbolsNotMatchingException)
            {
                // The original still runs; it just cannot be debugged.
                skipped.Add($"{name}: {ex.Message}");
            }
        }
        return new Result(output, pdbs, instrumented, skipped);
    }

    private static (byte[] Assembly, byte[] Pdb) Rewrite(byte[] bytes, byte[]? pdb, IAssemblyResolver resolver, string extensionId)
    {
        var parameters = new ReaderParameters(ReadingMode.Immediate)
        {
            AssemblyResolver = resolver,
            ReadSymbols = true,
            InMemory = true,
            SymbolReaderProvider = pdb is null ? new EmbeddedPortablePdbReaderProvider() : new PortablePdbReaderProvider(),
            SymbolStream = pdb is null ? null : new MemoryStream(pdb),
        };
        using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), parameters);
        var assembly = Describe(bytes, module, pdb, extensionId);
        var armed = module.ImportReference(typeof(DebugProbe).GetField(nameof(DebugProbe.Armed)));
        var hit = module.ImportReference(typeof(DebugProbe).GetMethod(nameof(DebugProbe.Hit)));
        foreach (var type in module.GetTypes().ToList())
        {
            if (type.Name == "<PrivateImplementationDetails>")
                continue;
            foreach (var method in type.Methods.Where(m => m.HasBody && m.DebugInformation.HasSequencePoints).ToList())
                InstrumentMethod(method, assembly, armed, hit);
        }
        // A separate portable PDB, loaded with the assembly: the embedded writer of Cecil only writes to a file.
        var result = new MemoryStream();
        var symbols = new MemoryStream();
        module.Write(result, new WriterParameters { WriteSymbols = true, SymbolWriterProvider = new PortablePdbWriterProvider(), SymbolStream = symbols });
        return (result.ToArray(), symbols.ToArray());
    }

    private static ProbeAssembly Describe(byte[] bytes, ModuleDefinition module, byte[]? pdb, string extensionId)
    {
        string? pdbId = null;
        using (var reader = new PEReader(new MemoryStream(bytes)))
        {
            foreach (var entry in reader.ReadDebugDirectory())
            {
                if (entry.Type == DebugDirectoryEntryType.CodeView)
                {
                    var codeView = reader.ReadCodeViewDebugDirectoryData(entry);
                    pdbId = $"{codeView.Guid:N}{codeView.Age:X}";
                    break;
                }
            }
        }
        if (pdbId is null && pdb is not null)
        {
            using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb));
            pdbId = new BlobContentId(provider.GetMetadataReader().DebugMetadataHeader!.Id).Guid.ToString("N");
        }
        return new ProbeAssembly(module.Assembly.Name.Name, module.Assembly.Name.Version.ToString(), module.Mvid, pdbId, extensionId);
    }

    private static void InstrumentMethod(MethodDefinition method, ProbeAssembly assembly, FieldReference armed, MethodReference hit)
    {
        var body = method.Body;
        body.SimplifyMacros();
        var original = body.Instructions.ToList();
        var byOffset = new Dictionary<int, Instruction>();
        foreach (var instruction in original)
            byOffset.TryAdd(instruction.Offset, instruction);
        var debug = method.DebugInformation;
        var thisFrom = ThisAvailableFrom(method);
        var id = ProbeRegistry.Reserve();
        var points = new List<ProbePoint>();
        var moved = new Dictionary<Instruction, Instruction>();
        var il = body.GetILProcessor();
        var sequencePoints = debug.SequencePoints.ToList();
        for (var i = 0; i < sequencePoints.Count; i++)
        {
            var point = sequencePoints[i];
            if (point.IsHidden || !byOffset.TryGetValue(point.Offset, out var target) || moved.ContainsKey(target))
                continue;
            var values = Values(method, point.Offset, thisFrom);
            var probe = new List<Instruction>
            {
                il.Create(OpCodes.Ldsfld, armed),
                il.Create(OpCodes.Brfalse, target),
                il.Create(OpCodes.Ldc_I4, id),
                il.Create(OpCodes.Ldc_I4, points.Count),
                il.Create(OpCodes.Ldc_I4, values.Count),
                il.Create(OpCodes.Newarr, method.Module.TypeSystem.Object),
            };
            for (var v = 0; v < values.Count; v++)
            {
                probe.Add(il.Create(OpCodes.Dup));
                probe.Add(il.Create(OpCodes.Ldc_I4, v));
                probe.AddRange(values[v].Load(il));
                probe.Add(il.Create(OpCodes.Stelem_Ref));
            }
            probe.Add(il.Create(OpCodes.Call, hit));
            foreach (var instruction in probe)
                il.InsertBefore(target, instruction);
            moved[target] = probe[0];
            points.Add(new ProbePoint(points.Count, point.Document?.Url, point.StartLine, point.StartColumn, point.EndLine, point.EndColumn, [.. values.Select(v => v.Name)]));
            // The line now starts at its probe, so a stack trace taken inside Hit shows this line.
            var replacement = new SequencePoint(probe[0], point.Document)
            {
                StartLine = point.StartLine,
                StartColumn = point.StartColumn,
                EndLine = point.EndLine,
                EndColumn = point.EndColumn,
            };
            debug.SequencePoints[debug.SequencePoints.IndexOf(point)] = replacement;
        }
        // Whatever jumped to a line (a loop, an if, the start of a try or a handler) now jumps to its probe.
        foreach (var instruction in original)
        {
            if (instruction.Operand is Instruction jump && moved.TryGetValue(jump, out var start))
                instruction.Operand = start;
            else if (instruction.Operand is Instruction[] table)
                for (var t = 0; t < table.Length; t++)
                    if (moved.TryGetValue(table[t], out var entry)) table[t] = entry;
        }
        foreach (var handler in body.ExceptionHandlers)
        {
            handler.TryStart = Moved(handler.TryStart);
            handler.TryEnd = Moved(handler.TryEnd);
            handler.HandlerStart = Moved(handler.HandlerStart);
            handler.HandlerEnd = Moved(handler.HandlerEnd);
            handler.FilterStart = Moved(handler.FilterStart);
        }
        body.OptimizeMacros();
        var (typeName, methodName) = ProbeNames.Of(method.DeclaringType.FullName, method.Name);
        ProbeRegistry.Register(new ProbeMethod(id, assembly, typeName, methodName, points));

        Instruction Moved(Instruction? instruction) => instruction is not null && moved.TryGetValue(instruction, out var start) ? start : instruction!;
    }

    /// <summary>A value a probe passes: its name and the instructions that push it boxed.</summary>
    private sealed record ProbeValue(string Name, Func<ILProcessor, IEnumerable<Instruction>> Load);

    private static List<ProbeValue> Values(MethodDefinition method, int offset, int thisFrom)
    {
        var values = new List<ProbeValue>();
        if (method.HasThis && offset >= thisFrom && This(method) is { } self)
            values.Add(self);
        foreach (var parameter in method.Parameters)
        {
            if (string.IsNullOrEmpty(parameter.Name) || Loader(parameter.ParameterType, il => il.Create(OpCodes.Ldarg, parameter)) is not { } load)
                continue;
            values.Add(new ProbeValue(parameter.Name, load));
        }
        if (method.DebugInformation.Scope is { } scope)
        {
            foreach (var variable in InScope(scope, offset).Where(v => !v.IsDebuggerHidden).GroupBy(v => v.Index).Select(g => g.Last()))
            {
                if (variable.Index >= method.Body.Variables.Count)
                    continue;
                var local = method.Body.Variables[variable.Index];
                if (local.IsPinned || Loader(local.VariableType, il => il.Create(OpCodes.Ldloc, local)) is not { } load)
                    continue;
                values.Add(new ProbeValue(variable.Name, load));
            }
        }
        return values;
    }

    private static ProbeValue? This(MethodDefinition method)
    {
        var type = method.DeclaringType;
        TypeReference self = type.HasGenericParameters ? type.MakeGenericInstanceType([.. type.GenericParameters]) : type;
        if (!type.IsValueType)
            return new ProbeValue("this", il => [il.Create(OpCodes.Ldarg_0)]);
        if (HasAttribute(type, IsByRefLike) || method.IsConstructor)
            return null;
        // In a struct (a state machine built in Release) "this" is a reference to it: copy it to box it.
        return new ProbeValue("this", il => [il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldobj, self), il.Create(OpCodes.Box, self)]);
    }

    /// <summary>The instructions that push a value of <paramref name="type"/> as an object, or null if it cannot be boxed (pointers, ref structs).</summary>
    private static Func<ILProcessor, IEnumerable<Instruction>>? Loader(TypeReference type, Func<ILProcessor, Instruction> load)
    {
        if (type is ByReferenceType byReference)
        {
            var element = byReference.ElementType;
            if (!Boxable(element)) return null;
            return il => [load(il), il.Create(OpCodes.Ldobj, element), il.Create(OpCodes.Box, element)];
        }
        if (!Boxable(type)) return null;
        return il => [load(il), il.Create(OpCodes.Box, type)];
    }

    private static bool Boxable(TypeReference type)
    {
        if (type.IsPointer || type.IsFunctionPointer || type.IsByReference || type.IsPinned || type.IsSentinel
            || type.MetadataType is MetadataType.TypedByReference or MetadataType.Void)
            return false;
        if (type is RequiredModifierType required) return Boxable(required.ElementType);
        if (type is OptionalModifierType optional) return Boxable(optional.ElementType);
        if (type is GenericParameter parameter)
            return (parameter.Attributes & AllowByRefLike) == 0;
        if (!type.IsValueType || type.IsPrimitive)
            return true;
        try
        {
            var definition = (type is GenericInstanceType generic ? generic.ElementType : type).Resolve();
            return definition is not null && !HasAttribute(definition, IsByRefLike);
        }
        catch (AssemblyResolutionException)
        {
            return false;
        }
    }

    private static bool HasAttribute(TypeDefinition type, string attribute) => type.CustomAttributes.Any(a => a.AttributeType.FullName == attribute);

    /// <summary>
    /// In a class constructor <c>this</c> cannot be passed anywhere before the base constructor runs: the first offset after
    /// that call (field initializers come before it). Elsewhere, 0.
    /// </summary>
    private static int ThisAvailableFrom(MethodDefinition method)
    {
        if (!method.IsConstructor || method.IsStatic || method.DeclaringType.IsValueType)
            return 0;
        var self = method.DeclaringType.FullName;
        var parent = method.DeclaringType.BaseType?.GetElementType().FullName;
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.OpCode == OpCodes.Call && instruction.Operand is MethodReference { Name: ".ctor" } called
                && called.DeclaringType.GetElementType().FullName is var target && (target == self || target == parent))
                return instruction.Next?.Offset ?? int.MaxValue;
        }
        return int.MaxValue;
    }

    private static IEnumerable<VariableDebugInformation> InScope(ScopeDebugInformation scope, int offset)
    {
        var start = scope.Start.IsEndOfMethod ? int.MaxValue : scope.Start.Offset;
        var end = scope.End.IsEndOfMethod ? int.MaxValue : scope.End.Offset;
        if (offset < start || offset >= end)
            yield break;
        if (scope.HasVariables)
            foreach (var variable in scope.Variables)
                yield return variable;
        if (scope.HasScopes)
            foreach (var inner in scope.Scopes)
                foreach (var variable in InScope(inner, offset))
                    yield return variable;
    }

    /// <summary>
    /// Resolves type references while rewriting (to tell a <c>ref struct</c> from a struct): the package's own assemblies
    /// first, then the assemblies the host has loaded, then the runtime directory.
    /// </summary>
    private sealed class PackageResolver : DefaultAssemblyResolver
    {
        private readonly IReadOnlyDictionary<string, byte[]> _package;
        private readonly Dictionary<string, AssemblyDefinition> _cache = new(StringComparer.OrdinalIgnoreCase);

        public PackageResolver(IReadOnlyDictionary<string, byte[]> package)
        {
            _package = package;
            AddSearchDirectory(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
            AddSearchDirectory(AppContext.BaseDirectory);
        }

        public override AssemblyDefinition Resolve(AssemblyNameReference name)
        {
            if (_cache.TryGetValue(name.Name, out var known))
                return known;
            AssemblyDefinition? found = null;
            if (_package.TryGetValue(name.Name, out var bytes))
                found = AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = this });
            else if (AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == name.Name && a.Location.Length > 0) is { } loaded)
                found = AssemblyDefinition.ReadAssembly(loaded.Location, new ReaderParameters { AssemblyResolver = this });
            found ??= base.Resolve(name);
            _cache[name.Name] = found;
            return found;
        }

        protected override void Dispose(bool disposing)
        {
            foreach (var assembly in _cache.Values)
                assembly.Dispose();
            base.Dispose(disposing);
        }
    }
}
