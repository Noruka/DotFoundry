using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// Does in the editor what the metadata compiler does on install: physical names of tables and fields (declared or taken
/// from the C# name) are valid snake_case, field rules fit their fields, and a table extension does not repeat a field
/// name of the table it extends.
/// The codes match <c>DotFoundry.Metadata.MetadataErrorCodes</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TableObjectsAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "DotFoundry";
    public const string TableEntityName = "DotFoundry.Tables.TableEntity";
    public const string TableAttributeName = "DotFoundry.Tables.TableAttribute";
    public const string TableExtensionName = "DotFoundry.Tables.TableExtension";
    public const string FieldAttributeName = "DotFoundry.Tables.FieldAttribute";
    private const string NotMappedAttributeName = "System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute";
    private const string KeyAttributeName = "System.ComponentModel.DataAnnotations.KeyAttribute";
    public const string AutoIncrementAttributeName = "DotFoundry.Tables.AutoIncrementAttribute";
    public const string PageAttributeName = "DotFoundry.Pages.PageAttribute";
    public const string ListPageName = "DotFoundry.Pages.ListPage`1";
    public const string CardPageName = "DotFoundry.Pages.CardPage`1";
    public const string SetupTableName = "DotFoundry.Tables.SetupTable";
    public const string NumberSeriesAttributeName = "DotFoundry.Tables.NumberSeriesAttribute";
    private const string MaxLengthAttributeName = "System.ComponentModel.DataAnnotations.MaxLengthAttribute";
    public const string NotBlankAttributeName = "DotFoundry.Tables.NotBlankAttribute";
    public const string SecretAttributeName = "DotFoundry.Tables.SecretAttribute";
    public const string BlankZeroAttributeName = "DotFoundry.Tables.BlankZeroAttribute";
    public const string MinValueAttributeName = "DotFoundry.Tables.MinValueAttribute";
    public const string MaxValueAttributeName = "DotFoundry.Tables.MaxValueAttribute";
    public const string DecimalPlacesAttributeName = "DotFoundry.Tables.DecimalPlacesAttribute";
    public const string ReportBaseName = "DotFoundry.Reports.ReportBase";
    public const string ReportAttributeName = "DotFoundry.Reports.ReportAttribute";
    private const string FlowFilterFieldAttributeName = "DotFoundry.Tables.FlowFilterFieldAttribute";
    private const string ComputedAttributeName = "DotFoundry.Tables.ComputedAttribute";
    public const string NoChangeLogAttributeName = "DotFoundry.Tables.NoChangeLogAttribute";

    public static readonly DiagnosticDescriptor InvalidName = new(
        "DF0003", "Name is not snake_case", "'{0}' must be snake_case: lowercase letters, digits and underscores, starting with a letter, at most 63 characters", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "A table or field name, given with [Table]/[Field] or taken from the C# name in snake_case, is a valid PostgreSQL name.");

    public static readonly DiagnosticDescriptor ExtensionFieldClash = new(
        "DF0050", "Table extension field with a name of the extended table", "Field '{0}' has the same name as a field of '{1}'; field names are unique in a table and its extensions, prefix it with the extension's name", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "Field names are unique in a table and all its extensions, so that a field the table adds later does not collide with an extension's.");

    public static readonly DiagnosticDescriptor InvalidAutoIncrement = new(
        "DF0070", "[AutoIncrement] outside an int primary key", "Field '{0}' has [AutoIncrement], which is only allowed on a primary key field ([Key]) of type int", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "PostgreSQL numbers an AutoIncrement field on insert: it must be the primary key (or part of it), of type int, and only one per table.");

    public static readonly DiagnosticDescriptor InvalidDelayedInsert = new(
        "DF0071", "DelayedInsert outside a list or card page", "Page '{0}' has DelayedInsert, which is only allowed on a ListPage, ListPartPage or CardPage", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "DelayedInsert inserts a new row when the user leaves it: a line of a list grid or the record of a card. FactBoxes, diagrams and planning pages do not insert rows.");

    public static readonly DiagnosticDescriptor InvalidSetupTable = new(
        "DF0080", "[Key] in a setup table", "Field '{0}' has [Key]; a setup table has one row and its key is always PrimaryKey", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "A SetupTable keeps a single row whose key is the inherited PrimaryKey field.");

    public static readonly DiagnosticDescriptor InvalidNumberSeries = new(
        "DF0081", "[NumberSeries] on an invalid field", "Field '{0}' has [NumberSeries], which is only allowed on a string primary key field ([Key]) and must name a SetupTable", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "A number series numbers a string key field and takes its code from a text field of a SetupTable.");

    public static readonly DiagnosticDescriptor InvalidMaxLength = new(
        "DF0130", "[MaxLength] on an invalid field", "Field '{0}' has [MaxLength], which is only allowed on a text field with a positive length", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "MaxLength creates a varchar(n) column and is checked when the field is validated and saved: it only applies to strings.");

    public static readonly DiagnosticDescriptor InvalidValueLimit = new(
        "DF0131", "[MinValue]/[MaxValue] on an invalid field", "Field '{0}' has [{1}], which is only allowed on numeric and date fields with a value of the field's type", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "MinValue and MaxValue take a number, or invariant text for exact decimals and dates (\"0.01\", \"2020-01-01\"); the minimum cannot be greater than the maximum.");

    public static readonly DiagnosticDescriptor InvalidDecimalPlaces = new(
        "DF0132", "[DecimalPlaces] on an invalid field", "Field '{0}' has [DecimalPlaces], which is only allowed on decimal and double fields with 0 to 18 decimals and min not greater than max", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "DecimalPlaces(min, max) rounds the value to max decimals when it is validated or saved and shows at least min.");

    public static readonly DiagnosticDescriptor InvalidFieldRule = new(
        "DF0133", "[NotBlank] or [BlankZero] on an invalid field", "Field '{0}' has [{1}], which is not allowed on a field of this type", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "NotBlank and Secret are only for stored text fields (in numbers 0 is the default value, not a blank); BlankZero is only for numeric fields.");

    public static readonly DiagnosticDescriptor InvalidReport = new(
        "DF0250", "Report without a valid [Report]", "Report '{0}' needs [Report(\"name\")] with 1 to 50 lowercase letters, digits, '-' or '_', starting with a letter or digit", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "The name of a report is its identity in the environment and its address (/reports/name); it is unique across extensions.");

    public static readonly DiagnosticDescriptor InvalidExcelPage = new(
        "DF0257", "Excel export or import outside a list page", "Page '{0}' has {1} = true, which is only allowed on a ListPage or ListPartPage", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "Export to Excel and Import from Excel are actions of a list; every internal list has them by default and [Page(ExcelExport = false)] or [Page(ExcelImport = false)] removes them.");

    public static readonly DiagnosticDescriptor InvalidCopyWithCompany = new(
        "DF0258", "CopyWithCompany on a table that is not per company", "Table '{0}' has CopyWithCompany = false but is not per company; Copy company never copies it", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "Copy company copies the rows of the tables that are per company; a shared or virtual table is never copied, so CopyWithCompany = false means nothing there.");

    public static readonly DiagnosticDescriptor InvalidNoChangeLog = new(
        "DF0281", "[NoChangeLog] where it does nothing", "'{0}' has [NoChangeLog] but {1}; only stored tables and fields are in the change log", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "The change log is always on for every stored table and field. [NoChangeLog] leaves one out; on a virtual table, a computed field or a FlowFilter there is nothing to leave out.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(InvalidName, ExtensionFieldClash, InvalidAutoIncrement, InvalidDelayedInsert, InvalidSetupTable, InvalidNumberSeries,
        InvalidMaxLength, InvalidValueLimit, InvalidDecimalPlaces, InvalidFieldRule, InvalidReport, InvalidExcelPage, InvalidCopyWithCompany, InvalidNoChangeLog);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Class || type.IsAbstract) return;
        CheckDelayedInsert(context, type);
        CheckExcel(context, type);
        CheckReport(context, type);
        var tableEntity = context.Compilation.GetTypeByMetadataName(TableEntityName);
        if (tableEntity is null || !Inherits(type, tableEntity)) return;
        // A query row is not a table: neither [Table] nor [Field].
        var queryRow = context.Compilation.GetTypeByMetadataName("DotFoundry.Queries.QueryRow");
        if (queryRow is not null && Inherits(type, queryRow)) return;

        var tableAttribute = context.Compilation.GetTypeByMetadataName(TableAttributeName);
        var fieldAttribute = context.Compilation.GetTypeByMetadataName(FieldAttributeName);
        var notMapped = context.Compilation.GetTypeByMetadataName(NotMappedAttributeName);

        // A table extension (derives from TableExtension) has [ExtendsTable] instead of [Table]: the physical name is the extended table's.
        var tableExtension = context.Compilation.GetTypeByMetadataName(TableExtensionName);
        var isExtension = tableExtension is not null && Inherits(type, tableExtension);
        var table = type.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, tableAttribute));
        if (table is null || table.ConstructorArguments.Length == 0)
        {
            if (!isExtension && !SnakeCase.IsValid(SnakeCase.From(type.Name)))
                context.ReportDiagnostic(Diagnostic.Create(InvalidName, type.Locations[0], SnakeCase.From(type.Name)));
        }
        else
            CheckName(context, table);
        if (table is not null)
        {
            // CopyWithCompany = false only on a per-company table (neither DataPerCompany = false nor virtual).
            if (table.NamedArguments.Any(a => a.Key == "CopyWithCompany" && a.Value.Value is false)
                && table.NamedArguments.Any(a => a.Key == "DataPerCompany" && a.Value.Value is false || a.Key == "Type" && a.Value.Value is int kind && kind != 0))
                context.ReportDiagnostic(Diagnostic.Create(InvalidCopyWithCompany, table.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? type.Locations[0], type.Name));
            CheckNoChangeLogTable(context, type, table);
        }

        // The table a TableExtension<T> extends, and the names of its fields.
        INamedTypeSymbol? extended = null;
        for (var current = type.BaseType; isExtension && current is not null; current = current.BaseType)
            if (current is { IsGenericType: true, TypeArguments.Length: 1 } && current.ConstructedFrom.ToDisplayString() == "DotFoundry.Tables.TableExtension<TTable>")
                extended = current.TypeArguments[0] as INamedTypeSymbol;
        var extendedFields = new HashSet<string>();
        for (var current = extended; current is not null && !SymbolEqualityComparer.Default.Equals(current, tableEntity); current = current.BaseType)
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>().Where(p => p.DeclaredAccessibility == Accessibility.Public && !p.IsStatic))
                extendedFields.Add(property.Name);

        foreach (var member in type.GetMembers().OfType<IPropertySymbol>())
        {
            if (member.DeclaredAccessibility != Accessibility.Public || member.IsStatic || member.IsIndexer || member.SetMethod is null || member.GetMethod is null) continue;
            if (SymbolEqualityComparer.Default.Equals(member.ContainingType, tableEntity)) continue;
            if (tableExtension is not null && SymbolEqualityComparer.Default.Equals(member.ContainingType, tableExtension)) continue;
            var attributes = member.GetAttributes();
            if (attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, notMapped))) continue;
            var field = attributes.FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, fieldAttribute));
            if (field is null || field.ConstructorArguments.Length == 0)
            {
                if (!SnakeCase.IsValid(SnakeCase.From(member.Name)))
                    context.ReportDiagnostic(Diagnostic.Create(InvalidName, member.Locations[0], SnakeCase.From(member.Name)));
            }
            else
                CheckName(context, field);
            if (extended is not null && extendedFields.Contains(member.Name))
                context.ReportDiagnostic(Diagnostic.Create(ExtensionFieldClash, member.Locations[0], member.Name, extended.Name));
            CheckAutoIncrement(context, member, attributes);
            CheckSetupKey(context, type, member, attributes);
            CheckNumberSeries(context, member, attributes);
            CheckFieldRules(context, member, attributes);
            CheckNoChangeLogField(context, member, attributes);
        }

        // More than one auto-increment field in the same table (each valid on its own).
        var autoIncrement = context.Compilation.GetTypeByMetadataName(AutoIncrementAttributeName);
        var counters = type.GetMembers().OfType<IPropertySymbol>().Where(p => p.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, autoIncrement))).ToList();
        if (autoIncrement is not null && counters.Count > 1)
            foreach (var extra in counters.Skip(1))
                context.ReportDiagnostic(Diagnostic.Create(InvalidAutoIncrement, extra.Locations[0], extra.Name));
    }

    /// <summary>A report (deriving from ReportBase) has [Report("name")] with a valid name (DF0250).</summary>
    private static void CheckReport(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        var reportBase = context.Compilation.GetTypeByMetadataName(ReportBaseName);
        if (reportBase is null || !Inherits(type, reportBase)) return;
        var reportAttribute = context.Compilation.GetTypeByMetadataName(ReportAttributeName);
        var attribute = type.GetAttributes().FirstOrDefault(a => IsAttribute(a, reportAttribute));
        var name = attribute is { ConstructorArguments.Length: > 0 } ? attribute.ConstructorArguments[0].Value as string : null;
        if (name is null || !IsReportName(name))
            context.ReportDiagnostic(Diagnostic.Create(InvalidReport, type.Locations[0], type.Name));
    }

    /// <summary>The same pattern as the metadata compiler: <c>^[a-z0-9][a-z0-9_-]{0,49}$</c>.</summary>
    private static bool IsReportName(string name)
        => name.Length is >= 1 and <= 50
            && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-')
            && name[0] is not '_' and not '-';

    /// <summary>[AutoIncrement] only on a [Key] property of type int (not int? nor long).</summary>
    private static void CheckAutoIncrement(SymbolAnalysisContext context, IPropertySymbol member, ImmutableArray<AttributeData> attributes)
    {
        var autoIncrement = context.Compilation.GetTypeByMetadataName(AutoIncrementAttributeName);
        if (autoIncrement is null || !attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, autoIncrement))) return;
        var key = context.Compilation.GetTypeByMetadataName(KeyAttributeName);
        var isKey = attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, key));
        if (!isKey || member.Type.SpecialType != SpecialType.System_Int32)
            context.ReportDiagnostic(Diagnostic.Create(InvalidAutoIncrement, member.Locations[0], member.Name));
    }

    /// <summary>A class deriving from SetupTable does not declare its own key: the only one is PrimaryKey.</summary>
    private static void CheckSetupKey(SymbolAnalysisContext context, INamedTypeSymbol type, IPropertySymbol member, ImmutableArray<AttributeData> attributes)
    {
        var setupTable = context.Compilation.GetTypeByMetadataName(SetupTableName);
        if (setupTable is null || !Inherits(type, setupTable)) return;
        var key = context.Compilation.GetTypeByMetadataName(KeyAttributeName);
        if (attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, key)))
            context.ReportDiagnostic(Diagnostic.Create(InvalidSetupTable, member.Locations[0], member.Name));
    }

    /// <summary>[NumberSeries] only on a text key, and its first argument is a SetupTable.</summary>
    private static void CheckNumberSeries(SymbolAnalysisContext context, IPropertySymbol member, ImmutableArray<AttributeData> attributes)
    {
        var numberSeries = context.Compilation.GetTypeByMetadataName(NumberSeriesAttributeName);
        var attribute = attributes.FirstOrDefault(a => IsAttribute(a, numberSeries));
        if (numberSeries is null || attribute is null) return;
        var key = context.Compilation.GetTypeByMetadataName(KeyAttributeName);
        var setupTable = context.Compilation.GetTypeByMetadataName(SetupTableName);
        var isKey = attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, key));
        var setupOk = attribute.AttributeClass is { TypeArguments.Length: 1 } generic && generic.TypeArguments[0] is INamedTypeSymbol setup && setupTable is not null && Inherits(setup, setupTable);
        if (!isKey || member.Type.SpecialType != SpecialType.System_String || !setupOk)
            context.ReportDiagnostic(Diagnostic.Create(InvalidNumberSeries, member.Locations[0], member.Name));
    }

    /// <summary>[NoChangeLog] on a virtual table does nothing (DF0281): its source is not in PostgreSQL.</summary>
    private static void CheckNoChangeLogTable(SymbolAnalysisContext context, INamedTypeSymbol type, AttributeData table)
    {
        var attribute = Find(context, type.GetAttributes(), NoChangeLogAttributeName);
        if (attribute is null) return;
        // TableType.Virtual is enum value 1.
        var isVirtual = table.NamedArguments.Any(a => a.Key == "Type" && a.Value.Value is int value && value == 1);
        if (isVirtual)
            Report(context, InvalidNoChangeLog, attribute, type, type.Name, "the table is virtual");
    }

    /// <summary>[NoChangeLog] on a computed field or a FlowFilter does nothing (DF0281): they have no column.</summary>
    private static void CheckNoChangeLogField(SymbolAnalysisContext context, IPropertySymbol member, ImmutableArray<AttributeData> attributes)
    {
        var attribute = Find(context, attributes, NoChangeLogAttributeName);
        if (attribute is null) return;
        if (Find(context, attributes, FlowFilterFieldAttributeName) is not null
            || Find(context, attributes, ComputedAttributeName) is not null)
            Report(context, InvalidNoChangeLog, attribute, member, member.Name, "the field is not stored");
    }

    /// <summary>Field properties (DF0130–DF0133): each attribute only on the types it supports and with consistent values.</summary>
    private static void CheckFieldRules(SymbolAnalysisContext context, IPropertySymbol member, ImmutableArray<AttributeData> attributes)
    {
        var type = member.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : member.Type;
        var isText = type.SpecialType == SpecialType.System_String;
        var isInteger = type.SpecialType is SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64;
        var isFraction = type.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single;
        var typeName = type.ToDisplayString();
        var isDate = type.SpecialType == SpecialType.System_DateTime || typeName is "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly";
        var calculated = Find(context, attributes, FlowFilterFieldAttributeName) is not null
            || Find(context, attributes, ComputedAttributeName) is not null;

        if (Find(context, attributes, MaxLengthAttributeName) is { } maxLength
            && (!isText || maxLength.ConstructorArguments.Length == 0 || maxLength.ConstructorArguments[0].Value is not int length || length <= 0))
            Report(context, InvalidMaxLength, maxLength, member, member.Name);
        if (Find(context, attributes, NotBlankAttributeName) is { } notBlank && (!isText || calculated))
            Report(context, InvalidFieldRule, notBlank, member, member.Name, "NotBlank");
        if (Find(context, attributes, SecretAttributeName) is { } secret && (!isText || calculated))
            Report(context, InvalidFieldRule, secret, member, member.Name, "Secret");
        if (Find(context, attributes, BlankZeroAttributeName) is { } blankZero && !(isInteger || isFraction))
            Report(context, InvalidFieldRule, blankZero, member, member.Name, "BlankZero");
        if (Find(context, attributes, DecimalPlacesAttributeName) is { } places
            && (!isFraction || places.ConstructorArguments.Length != 2 || places.ConstructorArguments[0].Value is not int min || places.ConstructorArguments[1].Value is not int max
                || min < 0 || max > 18 || min > max))
            Report(context, InvalidDecimalPlaces, places, member, member.Name);

        var low = Limit(MinValueAttributeName, "MinValue");
        var high = Limit(MaxValueAttributeName, "MaxValue");
        if (low is { } lowValue && high is { } highValue && lowValue > highValue)
            Report(context, InvalidValueLimit, Find(context, attributes, MinValueAttributeName)!, member, member.Name, "MinValue");

        // The bound as a number to compare minimum and maximum (null if it is not a number or was already reported).
        decimal? Limit(string attributeName, string shortName)
        {
            var attribute = Find(context, attributes, attributeName);
            if (attribute is null || attribute.ConstructorArguments.Length != 1) return null;
            var value = attribute.ConstructorArguments[0].Value;
            var ok = (isInteger || isFraction) && value switch
            {
                long => true,
                double fraction => isFraction || fraction == System.Math.Truncate(fraction),
                string text => decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _),
                _ => false,
            } || isDate && value is string date
                && (typeName == "System.TimeOnly" ? System.TimeSpan.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, out _)
                    : System.DateTime.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _));
            if (!ok)
            {
                Report(context, InvalidValueLimit, attribute, member, member.Name, shortName);
                return null;
            }
            return value switch
            {
                long whole => whole,
                double fraction => (decimal)fraction,
                string text when decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null,
            };
        }
    }

    private static AttributeData? Find(SymbolAnalysisContext context, ImmutableArray<AttributeData> attributes, string name)
    {
        var symbol = context.Compilation.GetTypeByMetadataName(name);
        return symbol is null ? null : attributes.FirstOrDefault(a => IsAttribute(a, symbol));
    }

    /// <summary>The attribute is <paramref name="symbol"/> or its generic form (<c>[NumberSeries&lt;T&gt;]</c> derives from <c>NumberSeriesAttribute</c>).</summary>
    internal static bool IsAttribute(AttributeData attribute, INamedTypeSymbol? symbol)
        => symbol is not null && (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, symbol)
            || attribute.AttributeClass is { IsGenericType: true } generic && SymbolEqualityComparer.Default.Equals(generic.BaseType, symbol));

    private static void Report(SymbolAnalysisContext context, DiagnosticDescriptor descriptor, AttributeData attribute, ISymbol member, params object[] args)
    {
        var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? member.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(descriptor, location, args));
    }

    /// <summary>[Page(DelayedInsert = true)] only on a class deriving from ListPage (or ListPartPage, which derives from it) or CardPage.</summary>
    private static void CheckDelayedInsert(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        var pageAttribute = context.Compilation.GetTypeByMetadataName(PageAttributeName);
        var page = type.GetAttributes().FirstOrDefault(a => IsAttribute(a, pageAttribute));
        if (page is null || !page.NamedArguments.Any(a => a.Key == "DelayedInsert" && a.Value.Value is true)) return;
        var listPage = context.Compilation.GetTypeByMetadataName(ListPageName);
        var cardPage = context.Compilation.GetTypeByMetadataName(CardPageName);
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, listPage)
                || SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, cardPage)) return;
        }
        var location = page.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? type.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(InvalidDelayedInsert, location, type.Name));
    }

    /// <summary>[Page(ExcelExport = true)] or [Page(ExcelImport = true)] only on a class deriving from ListPage (or ListPartPage).</summary>
    private static void CheckExcel(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        var pageAttribute = context.Compilation.GetTypeByMetadataName(PageAttributeName);
        var page = type.GetAttributes().FirstOrDefault(a => IsAttribute(a, pageAttribute));
        var named = page?.NamedArguments.FirstOrDefault(a => a.Key is "ExcelExport" or "ExcelImport" && a.Value.Value is true);
        if (page is null || named?.Key is not { } member) return;
        var listPage = context.Compilation.GetTypeByMetadataName(ListPageName);
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, listPage)) return;
        var location = page.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? type.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(InvalidExcelPage, location, type.Name, member));
    }

    private static void CheckName(SymbolAnalysisContext context, AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length == 0 || attribute.ConstructorArguments[0].Value is not string name) return;
        if (SnakeCase.IsValid(name)) return;
        var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? Location.None;
        context.ReportDiagnostic(Diagnostic.Create(InvalidName, location, name));
    }

    private static bool Inherits(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType)) return true;
        }
        return false;
    }
}
