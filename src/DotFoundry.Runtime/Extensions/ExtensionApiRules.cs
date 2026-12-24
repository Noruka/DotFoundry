#pragma warning disable IDE0005 // The analyzer project, which has no implicit usings, compiles this file too.
using System;
using System.Collections.Generic;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// The allow-list of .NET APIs extension code may use, shared by package validation (<c>AssemblyInspector</c>),
/// the SDK analyzer and <c>dotnet dotfoundry check</c> (this file is linked into those projects). A type of a host
/// assembly is allowed when its namespace is listed in <see cref="Namespaces"/> (exact match, nested namespaces are listed
/// on their own), it is not in <see cref="DeniedTypes"/> and, if its namespace has an entry in <see cref="OnlyTypes"/>, it
/// is one of those. A member of an allowed type is allowed unless <see cref="DeniedMembers"/> lists it or
/// <see cref="OnlyMembers"/> lists the type without it.
/// <para>
/// A member is written <c>Name</c> (every overload), <c>Name(T1,T2)</c> (that exact parameter list) or <c>Name(T1,...)</c>
/// (overloads whose first parameter is <c>T1</c>); constructors are <c>.ctor</c>, property accessors <c>get_X</c>/<c>set_X</c>.
/// Parameter types are full names without generic arguments.
/// </para>
/// </summary>
internal static class ExtensionApiRules
{
    /// <summary>Host assemblies an extension may reference besides <c>DotFoundry.Sdk</c>, its own and other extensions.</summary>
    public static readonly string[] Assemblies =
    {
        "netstandard", "mscorlib", "Microsoft.Extensions.DependencyInjection.Abstractions", "Microsoft.Extensions.Logging.Abstractions",
        "Microsoft.Extensions.Http",
    };

    /// <summary>Host assembly name prefixes an extension may reference (the base class library).</summary>
    public static readonly string[] AssemblyPrefixes = { "System." };

    public static readonly string[] Namespaces =
    {
        "System", "System.Buffers", "System.Buffers.Binary", "System.Buffers.Text", "System.CodeDom.Compiler",
        "System.Collections", "System.Collections.Concurrent", "System.Collections.Frozen", "System.Collections.Generic",
        "System.Collections.Immutable", "System.Collections.ObjectModel", "System.Collections.Specialized",
        "System.ComponentModel", "System.ComponentModel.DataAnnotations", "System.ComponentModel.DataAnnotations.Schema",
        "System.Diagnostics", "System.Diagnostics.CodeAnalysis", "System.Diagnostics.Metrics",
        "System.Globalization", "System.IO", "System.IO.Compression",
        "System.Linq", "System.Linq.Expressions",
        "System.Net", "System.Net.Http", "System.Net.Http.Headers", "System.Net.Http.Json", "System.Net.Mime",
        "System.Numerics", "System.Reflection", "System.Resources",
        "System.Runtime.CompilerServices", "System.Runtime.ExceptionServices", "System.Runtime.InteropServices", "System.Runtime.Versioning",
        "System.Security.Cryptography", "System.Security.Cryptography.X509Certificates",
        "System.Text", "System.Text.Encodings.Web", "System.Text.Json", "System.Text.Json.Nodes", "System.Text.Json.Serialization",
        "System.Text.Json.Serialization.Metadata", "System.Text.RegularExpressions", "System.Text.Unicode",
        "System.Threading", "System.Threading.Channels", "System.Threading.Tasks", "System.Web",
        "System.Xml", "System.Xml.Linq", "System.Xml.Schema", "System.Xml.XPath",
        "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.DependencyInjection.Extensions",
        "Microsoft.Extensions.Logging", "Microsoft.Extensions.Logging.Abstractions",
    };

    /// <summary>Namespaces where only these types are allowed (type names; nested types as <c>Outer+Inner</c>).</summary>
    public static readonly Dictionary<string, string[]> OnlyTypes = new(StringComparer.Ordinal)
    {
        // Streams in memory and over what the SDK hands out; never the file system.
        ["System.IO"] = new[]
        {
            "Stream", "MemoryStream", "BufferedStream", "StreamReader", "StreamWriter", "StringReader", "StringWriter", "TextReader",
            "TextWriter", "BinaryReader", "BinaryWriter", "Path", "SeekOrigin", "IOException", "EndOfStreamException", "InvalidDataException",
            "FileNotFoundException", "HandleInheritability",
        },
        ["System.Net"] = new[]
        {
            "HttpStatusCode", "WebUtility", "IPAddress", "Cookie", "CookieCollection", "CookieContainer", "DecompressionMethods",
            "HttpVersion", "WebHeaderCollection", "HttpRequestHeader", "HttpResponseHeader",
        },
        // Only what the compiler emits and the bounded list helpers it uses for collection expressions.
        ["System.Runtime.InteropServices"] = new[]
        {
            "InAttribute", "OutAttribute", "OptionalAttribute", "DefaultParameterValueAttribute", "StructLayoutAttribute", "LayoutKind",
            "CharSet", "GuidAttribute", "ComVisibleAttribute", "CollectionsMarshal",
        },
        ["System.Security.Cryptography.X509Certificates"] = new[]
        {
            "X509Certificate", "X509Certificate2", "X509Certificate2Collection", "X509CertificateLoader", "X509ContentType",
            "X509KeyStorageFlags", "X509Extension", "X500DistinguishedName", "PublicKey", "CertificateRequest", "X509KeyUsageExtension",
            "X509KeyUsageFlags", "X509BasicConstraintsExtension", "X509EnhancedKeyUsageExtension", "SubjectAlternativeNameBuilder",
            "X509SubjectKeyIdentifierExtension", "X509NameType",
        },
        ["System.Web"] = new[] { "HttpUtility" },
    };

    /// <summary>Types an extension cannot use even though their namespace is allowed (full names).</summary>
    public static readonly string[] DeniedTypes =
    {
        // Process, machine and runtime state.
        "System.AppDomain", "System.AppContext", "System.Console", "System.TypedReference", "System.ArgIterator", "System.RuntimeArgumentHandle",
        "System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo", "System.Diagnostics.ProcessModule", "System.Diagnostics.EventLog",
        "System.Diagnostics.FileVersionInfo", "System.Diagnostics.TextWriterTraceListener", "System.Diagnostics.DelimitedListTraceListener",
        "System.Diagnostics.XmlWriterTraceListener", "System.Diagnostics.EventLogTraceListener", "System.Diagnostics.ConsoleTraceListener",
        "System.Diagnostics.PerformanceCounter",
        // Reflective invocation (like MethodBase.Invoke, which is denied below): metadata is read-only for extensions.
        "System.Reflection.MethodInvoker", "System.Reflection.ConstructorInvoker",
        // Files reached through archives.
        "System.IO.Compression.ZipFile", "System.IO.Compression.ZipFileExtensions",
        // Outbound calls go through IOutboundHttp or the extension container's IHttpClientFactory.
        "System.Net.Http.HttpClientHandler", "System.Net.Http.SocketsHttpHandler", "System.Net.Http.WinHttpHandler",
        "System.Net.Http.StandardSocketsHttpHandler",
        // Machine-wide key and certificate stores.
        "System.Security.Cryptography.ProtectedData", "System.Security.Cryptography.CspParameters",
        "System.Security.Cryptography.X509Certificates.X509Store",
        // Threads and timers outlive the unit of work and the extension's environment context.
        "System.Threading.Thread", "System.Threading.ThreadPool", "System.Threading.Timer", "System.Threading.PeriodicTimer",
        "System.Threading.ThreadPoolBoundHandle", "System.Threading.Overlapped", "System.Threading.PreAllocatedOverlapped",
        // Resolvers that read files and URLs.
        "System.Xml.XmlUrlResolver", "System.Xml.XmlSecureResolver", "System.Xml.XmlXapResolver",
        // Code the inspector never sees.
        "System.Runtime.CompilerServices.UnsafeAccessorAttribute", "System.Runtime.CompilerServices.UnsafeAccessorTypeAttribute",
    };

    /// <summary>Members an extension cannot use on otherwise allowed types.</summary>
    public static readonly Dictionary<string, string[]> DeniedMembers = new(StringComparer.Ordinal)
    {
        ["System.Type"] = new[] { "GetType", "InvokeMember", "GetTypeFromProgID", "GetTypeFromCLSID", "ReflectionOnlyGetType" },
        ["System.Delegate"] = new[] { "CreateDelegate", "DynamicInvoke" },
        ["System.Activator"] = new[] { "CreateInstance", "CreateInstanceFrom", "CreateComInstanceFrom" },
        ["System.Reflection.Assembly"] = new[]
        {
            "Load", "LoadFrom", "LoadFile", "UnsafeLoadFrom", "LoadWithPartialName", "ReflectionOnlyLoad", "ReflectionOnlyLoadFrom", "GetEntryAssembly",
            "CreateInstance", "GetType", "LoadModule",
        },
        ["System.Reflection.Module"] = new[] { "ResolveMethod", "ResolveType", "ResolveField", "ResolveMember", "ResolveSignature", "ResolveString", "GetType" },
        ["System.Reflection.MethodBase"] = new[] { "Invoke" },
        ["System.Reflection.MethodInfo"] = new[] { "Invoke", "CreateDelegate" },
        ["System.Reflection.ConstructorInfo"] = new[] { "Invoke" },
        ["System.Reflection.FieldInfo"] = new[] { "SetValue", "GetValue", "SetValueDirect", "GetValueDirect" },
        ["System.Reflection.PropertyInfo"] = new[] { "SetValue", "GetValue" },
        ["System.Reflection.EventInfo"] = new[] { "AddEventHandler", "RemoveEventHandler" },
        ["System.ComponentModel.TypeDescriptor"] = new[] { "CreateInstance", "AddProvider", "AddProviderTransparent", "AddAttributes" },
        ["System.ComponentModel.PropertyDescriptor"] = new[] { "GetValue", "SetValue", "ResetValue" },
        ["System.ComponentModel.EventDescriptor"] = new[] { "AddEventHandler", "RemoveEventHandler" },
        ["System.Linq.Expressions.LambdaExpression"] = new[] { "Compile" },
        ["System.Linq.Expressions.Expression`1"] = new[] { "Compile" },
        ["System.Diagnostics.Debugger"] = new[] { "Launch" },
        ["System.Net.Http.HttpClient"] = new[] { ".ctor" },
        ["System.IO.StreamReader"] = new[] { ".ctor(System.String,...)" },
        ["System.IO.StreamWriter"] = new[] { ".ctor(System.String,...)" },
        ["System.Runtime.CompilerServices.RuntimeHelpers"] = new[]
        {
            "GetUninitializedObject", "PrepareMethod", "PrepareDelegate", "PrepareContractedDelegate", "RunClassConstructor", "RunModuleConstructor",
            "GetObjectValue", "AllocateTypeAssociatedMemory",
        },
        ["System.Text.RegularExpressions.Regex"] = new[] { "CompileToAssembly" },
        ["System.Threading.ExecutionContext"] = new[] { "SuppressFlow" },
        ["System.Security.Cryptography.X509Certificates.X509Certificate"] = new[] { ".ctor(System.String,...)", "Import(System.String,...)", "CreateFromCertFile", "CreateFromSignedFile" },
        ["System.Security.Cryptography.X509Certificates.X509Certificate2"] = new[] { ".ctor(System.String,...)", "Import(System.String,...)", "CreateFromPemFile", "CreateFromEncryptedPemFile" },
        ["System.Security.Cryptography.X509Certificates.X509Certificate2Collection"] = new[] { "Import(System.String,...)", "ImportFromPemFile" },
        ["System.Security.Cryptography.X509Certificates.X509CertificateLoader"] = new[] { "LoadCertificateFromFile", "LoadPkcs12FromFile", "LoadPkcs12CollectionFromFile" },
        // XML only from streams, readers or strings already in memory: never a path or a URL.
        ["System.Xml.XmlReader"] = new[] { "Create(System.String,...)" },
        ["System.Xml.XmlWriter"] = new[] { "Create(System.String,...)" },
        ["System.Xml.XmlTextReader"] = new[] { ".ctor(System.String,...)" },
        ["System.Xml.XmlTextWriter"] = new[] { ".ctor(System.String,...)" },
        ["System.Xml.XmlDocument"] = new[] { "Load(System.String)", "Save(System.String)" },
        ["System.Xml.Linq.XDocument"] = new[] { "Load(System.String)", "Load(System.String,...)", "Save(System.String)", "Save(System.String,...)" },
        ["System.Xml.Linq.XElement"] = new[] { "Load(System.String)", "Load(System.String,...)", "Save(System.String)", "Save(System.String,...)" },
        ["System.Xml.Linq.XStreamingElement"] = new[] { "Save(System.String)", "Save(System.String,...)" },
        ["System.Xml.XPath.XPathDocument"] = new[] { ".ctor(System.String)", ".ctor(System.String,...)" },
        ["System.Xml.Schema.XmlSchemaSet"] = new[] { "Add(System.String,System.String)" },
    };

    /// <summary>Types where only these members are allowed.</summary>
    public static readonly Dictionary<string, string[]> OnlyMembers = new(StringComparer.Ordinal)
    {
        ["System.Environment"] = new[] { "get_NewLine", "get_TickCount", "get_TickCount64", "get_ProcessorCount", "get_CurrentManagedThreadId", "get_StackTrace" },
        ["System.GC"] = new[] { "SuppressFinalize", "KeepAlive", "ReRegisterForFinalize" },
        ["System.IO.Path"] = new[]
        {
            "GetFileName", "GetFileNameWithoutExtension", "GetExtension", "ChangeExtension", "HasExtension", "Combine", "Join", "GetDirectoryName",
            "GetInvalidFileNameChars", "GetInvalidPathChars", "IsPathRooted", "EndsInDirectorySeparator", "TrimEndingDirectorySeparator",
            "DirectorySeparatorChar", "AltDirectorySeparatorChar", "PathSeparator", "VolumeSeparatorChar",
        },
        ["System.Runtime.InteropServices.CollectionsMarshal"] = new[] { "SetCount", "AsSpan" },
        // The compiler's inline array helpers use these; any other use is checked by the IL scan (see UnsafeHelpers).
        ["System.Runtime.CompilerServices.Unsafe"] = new[] { "As", "Add", "AsRef" },
    };

    /// <summary>
    /// Members of <c>Unsafe</c> that only compiler-generated helpers may call: the inspector rejects them in any method
    /// outside <see cref="CompilerHelpersType"/> or with a name not in <see cref="CompilerHelpers"/>.
    /// </summary>
    public const string UnsafeType = "System.Runtime.CompilerServices.Unsafe";

    public const string CompilerHelpersType = "<PrivateImplementationDetails>";

    public static readonly string[] CompilerHelpers =
    {
        "InlineArrayAsSpan", "InlineArrayAsReadOnlySpan", "InlineArrayElementRef", "InlineArrayElementRefReadOnly", "InlineArrayFirstElementRef",
        "InlineArrayFirstElementRefReadOnly",
    };

    /// <summary>The SDK alternative named in the message when a type or namespace is rejected (prefix of the full name → hint).</summary>
    public static readonly KeyValuePair<string, string>[] Alternatives =
    {
        new("System.IO.File", "use IFileStorage, ActionContext.Download or a stream"),
        new("System.IO.Directory", "use IFileStorage"),
        new("System.IO.", "use IFileStorage, ActionContext.Download or a stream"),
        new("System.Net.Sockets", "use IOutboundHttp or an SDK wrapper"),
        new("System.Net.Http.HttpClient", "inject IOutboundHttp or IHttpClientFactory"),
        new("System.Net.Http.", "inject IOutboundHttp or IHttpClientFactory"),
        new("System.Net.", "use IOutboundHttp or IEmail"),
        new("System.Threading.Thread", "use Task, IJobQueue or IJobScheduler"),
        new("System.Threading.Timer", "use IJobScheduler"),
        new("System.Threading.PeriodicTimer", "use IJobScheduler"),
        new("System.Data", "use IDataContext with LINQ"),
        new("System.Environment", "use [Secret] fields or ILogger"),
        new("System.Console", "use ILogger<T>"),
        new("System.Reflection", "read metadata only; invoking through reflection is not allowed"),
        new("System.Xml.Xsl", "transform with LINQ to XML"),
    };
}
