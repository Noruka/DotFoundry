using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DotFoundry.Runtime.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// DF0121 while compiling: the extension uses a .NET API outside the extension allow-list (or a platform internal), which
/// package validation would reject at upload. Same rules as the platform (<see cref="ExtensionApiRules"/>, linked from the
/// runtime). Libraries the extension references are not analyzed here: validation inspects their assemblies and asks
/// platform staff to consent to them.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExtensionApiAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor ForbiddenApi = new(
        "DF0121", "API not available to extensions", "{0} is not available to extensions: {1}", "DotFoundry", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        description: "Extensions use DotFoundry.Sdk and an allow-list of .NET APIs; package validation rejects anything else (files, sockets, processes, threads, invoking reflection, platform internals).");

    private static readonly string[] Internal =
    {
        "DotFoundry.", "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "Hangfire", "OpenIddict",
        "Microsoft.Extensions.Configuration", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Options",
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(ForbiddenApi);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // Only the extension assembly itself; its test project may use files or reflection freely.
            if (start.Compilation.GetTypeByMetadataName("DotFoundry.Extensions.ExtensionAttribute") is not { } extensionAttribute
                || !start.Compilation.Assembly.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, extensionAttribute)))
                return;
            var policy = ExtensionApiPolicy.Default;
            var checker = new Checker(start.Compilation, extensionAttribute, policy);
            start.RegisterOperationAction(c => checker.Check(c), OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.PropertyReference,
                OperationKind.FieldReference, OperationKind.EventReference, OperationKind.MethodReference, OperationKind.TypeOf);
        });
    }

    private sealed class Checker(Compilation compilation, INamedTypeSymbol extensionAttribute, ExtensionApiPolicy policy)
    {
        private readonly Dictionary<IAssemblySymbol, bool> _skip = new(SymbolEqualityComparer.Default);

        public void Check(OperationAnalysisContext context)
        {
            var operation = context.Operation;
            switch (operation)
            {
                case IInvocationOperation invocation:
                    CheckMember(context, invocation.TargetMethod, invocation.TargetMethod.MetadataName, invocation.TargetMethod.Parameters);
                    break;
                case IObjectCreationOperation creation when creation.Constructor is { } constructor:
                    CheckMember(context, constructor, ".ctor", constructor.Parameters);
                    break;
                case IPropertyReferenceOperation property:
                    var setter = operation.Parent is ISimpleAssignmentOperation assignment && assignment.Target == operation;
                    var accessor = setter ? property.Property.SetMethod : property.Property.GetMethod;
                    CheckMember(context, property.Property, accessor?.MetadataName ?? property.Property.MetadataName, ImmutableArray<IParameterSymbol>.Empty);
                    break;
                case IFieldReferenceOperation field:
                    CheckMember(context, field.Field, field.Field.MetadataName, ImmutableArray<IParameterSymbol>.Empty);
                    break;
                case IEventReferenceOperation @event:
                    CheckMember(context, @event.Event, @event.Event.MetadataName, ImmutableArray<IParameterSymbol>.Empty);
                    break;
                case IMethodReferenceOperation method:
                    CheckMember(context, method.Method, method.Method.MetadataName, method.Method.Parameters);
                    break;
                case ITypeOfOperation typeOf when typeOf.TypeOperand is INamedTypeSymbol type:
                    CheckType(context, type);
                    break;
            }
        }

        private void CheckMember(OperationAnalysisContext context, ISymbol member, string name, ImmutableArray<IParameterSymbol> parameters)
        {
            if (member.ContainingType is not { } type || Skip(type.ContainingAssembly))
                return;
            if (!CheckType(context, type))
                return;
            var typeName = FullName(type.OriginalDefinition);
            // new T() and Activator.CreateInstance<T>() are allowed; the other overloads are not.
            if (typeName == "System.Activator" && member is IMethodSymbol { IsGenericMethod: true })
                return;
            // Source code never needs Unsafe: only compiler-generated helpers may use it.
            var denied = typeName == ExtensionApiRules.UnsafeType
                || policy.IsDeniedMember(typeName, name, parameters.Select(p => p.Type is INamedTypeSymbol named ? FullName(named.OriginalDefinition) : p.Type.ToDisplayString()).ToList());
            if (denied)
                context.ReportDiagnostic(Diagnostic.Create(ForbiddenApi, context.Operation.Syntax.GetLocation(), $"{typeName}.{member.Name}",
                    ExtensionApiPolicy.AlternativeFor($"{typeName}.{member.Name}") ?? "it is outside the extension allow-list"));
        }

        /// <summary>Reports the type if it is not allowed; returns whether it is.</summary>
        private bool CheckType(OperationAnalysisContext context, INamedTypeSymbol type)
        {
            var assembly = type.ContainingAssembly;
            if (Skip(assembly))
                return true;
            var full = FullName(type.OriginalDefinition);
            string? reason;
            if (Internal.Any(p => assembly.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                reason = "it belongs to the platform internals; extensions only talk to the platform through DotFoundry.Sdk";
            else if (!policy.IsAllowedAssembly(assembly.Name))
                return true; // a third-party library: validation inspects its assembly and asks for consent
            else
                reason = policy.CheckType(full) is { } why ? why + (ExtensionApiPolicy.AlternativeFor(full) is { } alternative ? $" ({alternative})" : string.Empty) : null;
            if (reason is null)
                return true;
            context.ReportDiagnostic(Diagnostic.Create(ForbiddenApi, context.Operation.Syntax.GetLocation(), full, reason));
            return false;
        }

        /// <summary>The extension itself, the SDK and other extensions are not checked.</summary>
        private bool Skip(IAssemblySymbol? assembly)
        {
            if (assembly is null || SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly) || assembly.Name == "DotFoundry.Sdk")
                return true;
            lock (_skip)
            {
                if (!_skip.TryGetValue(assembly, out var skip))
                    _skip[assembly] = skip = assembly.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, extensionAttribute));
                return skip;
            }
        }

        private static string FullName(INamedTypeSymbol type)
        {
            var name = type.MetadataName;
            for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
                name = outer.MetadataName + "+" + name;
            var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : string.Empty;
            return ns.Length == 0 ? name : ns + "." + name;
        }
    }
}
