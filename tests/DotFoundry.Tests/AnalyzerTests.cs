using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using DotFoundry.Sdk.Analyzers;
using DotFoundry.Tables;

namespace DotFoundry.Tests;

public class AnalyzerTests
{
    private const string Source = """
        using DotFoundry.Tables;
        namespace Acme;

        public class Customer : TableEntity
        {
            public string No { get; set; } = "";
            public decimal CreditLimit { get; set; }
            [Field("BadName")] public bool Blocked { get; set; }
            [System.ComponentModel.DataAnnotations.Schema.NotMapped] public string Scratch { get; set; } = "";
            public string ReadOnly => No;
        }
        """;

    [Fact]
    public async Task Reports_missing_Table_and_Field_and_bad_names()
    {
        var diagnostics = await AnalyzeAsync(Source);
        Assert.Equal(["DF0001", "DF0002", "DF0002", "DF0003"], diagnostics.Select(d => d.Id).Order());
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("[Table(\"customer\")]"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("[Field(\"credit_limit\")]"));
        Assert.Contains(diagnostics, d => d.Id == "DF0003" && d.GetMessage().Contains("BadName"));
    }

    [Fact]
    public async Task Code_fix_adds_the_attributes_in_snake_case()
    {
        var fixedSource = await ApplyAllFixesAsync(Source);
        Assert.Contains("[Table(\"customer\")]", fixedSource);
        Assert.Contains("[Field(\"no\")]", fixedSource);
        Assert.Contains("[Field(\"credit_limit\")]", fixedSource);
        var remaining = await AnalyzeAsync(fixedSource);
        Assert.Equal(["DF0003"], remaining.Select(d => d.Id));
    }

    [Fact]
    public async Task Reports_AutoIncrement_outside_an_int_key_and_DelayedInsert_outside_a_list()
    {
        const string source = """
            using System.ComponentModel.DataAnnotations;
            using DotFoundry.Pages;
            using DotFoundry.Tables;
            namespace Acme;

            [Table("entry")]
            public class Entry : TableEntity
            {
                [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
                [AutoIncrement, Field("counter")] public int Counter { get; set; }
                [MaxLength(10), Field("code")] public string Code { get; set; } = "";
            }

            [Table("other")]
            public class Other : TableEntity
            {
                [Key, AutoIncrement, Field("no")] public long No { get; set; }
            }

            [Page(DelayedInsert = true)]
            public class EntryList : ListPage<Entry> { protected override void Build(ListBuilder<Entry> list) => list.Column(e => e.Code); }

            [Page(DelayedInsert = true)]
            public class EntryPart : ListPartPage<Entry> { protected override void Build(ListBuilder<Entry> list) => list.Column(e => e.Code); }

            [Page(DelayedInsert = true)]
            public class EntryCard : CardPage<Entry> { protected override void Build(CardBuilder<Entry> card) => card.Group("General", g => g.Field(e => e.Code)); }

            [Page(DelayedInsert = true)]
            public class EntryBox : FactBoxPage<Entry> { protected override void Build(FactBoxBuilder<Entry> box) => box.Field(e => e.Code); }

            [Page(DelayedInsert = false)]
            public class EntryCard2 : CardPage<Entry> { protected override void Build(CardBuilder<Entry> card) => card.Group("General", g => g.Field(e => e.Code)); }
            """;
        var diagnostics = await AnalyzeAsync(source);
        // Counter is not a key (and is the table's second field), Other.No is long and EntryBox is neither a list
        // nor a card.
        Assert.Equal(["DF0070", "DF0070", "DF0070", "DF0071"], diagnostics.Select(d => d.Id).Order());
        Assert.Contains(diagnostics, d => d.Id == "DF0070" && d.GetMessage().Contains("'Counter'"));
        Assert.Contains(diagnostics, d => d.Id == "DF0070" && d.GetMessage().Contains("'No'"));
        Assert.Contains(diagnostics, d => d.Id == "DF0071" && d.GetMessage().Contains("'EntryBox'"));
    }

    [Fact]
    public async Task Reports_without_a_valid_report_name_are_DF0250()
    {
        const string source = """
            using System.ComponentModel.DataAnnotations;
            using DotFoundry.Reports;
            using DotFoundry.Tables;
            namespace Acme;

            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public int No { get; set; } }

            [Report("item-list")] public class Good : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Item>(); }
            public class Missing : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Item>(); }
            [Report("Item List")] public class BadName : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Item>(); }
            public abstract class Base : ReportDefinition;
            """;
        var diagnostics = await AnalyzeAsync(source);
        Assert.Equal(["DF0250", "DF0250"], diagnostics.Select(d => d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Missing'"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'BadName'"));
    }

    [Fact]
    public async Task Reports_keys_in_setup_tables_and_misplaced_number_series()
    {
        const string source = """
            using System.ComponentModel.DataAnnotations;
            using DotFoundry.Tables;
            namespace Acme;

            [Table("shop_setup")]
            public class ShopSetup : SetupTable
            {
                [MaxLength(20), Field("order_nos")] public string? OrderNos { get; set; }
                [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
            }

            [Table("sales_order")]
            public class SalesOrder : TableEntity
            {
                [Key, MaxLength(20), Field("no"), NumberSeries(typeof(ShopSetup), nameof(ShopSetup.OrderNos))] public string No { get; set; } = "";
                [MaxLength(20), Field("ref"), NumberSeries(typeof(ShopSetup), nameof(ShopSetup.OrderNos))] public string Ref { get; set; } = "";
            }

            [Table("invoice")]
            public class Invoice : TableEntity
            {
                [Key, Field("no"), NumberSeries(typeof(SalesOrder), "No")] public int No { get; set; }
            }
            """;
        var diagnostics = await AnalyzeAsync(source);
        Assert.Equal(["DF0080", "DF0081", "DF0081"], diagnostics.Select(d => d.Id).Order());
        Assert.Contains(diagnostics, d => d.Id == "DF0080" && d.GetMessage().Contains("'Code'"));
        Assert.Contains(diagnostics, d => d.Id == "DF0081" && d.GetMessage().Contains("'Ref'"));
    }

    [Fact]
    public async Task Reports_field_rules_on_the_wrong_type_or_with_wrong_values()
    {
        const string source = """
            using System.ComponentModel.DataAnnotations;
            using DotFoundry.Tables;
            namespace Acme;

            [Table("item")]
            public class Item : TableEntity
            {
                [Key, MaxLength(20), NotBlank, Field("no")] public string No { get; set; } = "";
                [DecimalPlaces(2, 5), MinValue(0), MaxValue("999.99"), BlankZero, Field("price")] public decimal Price { get; set; }
                [MinValue(1), MaxValue(31), Field("day")] public int Day { get; set; }
                [MinValue("2020-01-01"), Field("since")] public System.DateTime? Since { get; set; }
                [MaxLength(10), Field("qty")] public int Qty { get; set; }
                [MinValue(1.5), Field("count")] public int Count { get; set; }
                [MinValue(10), MaxValue(5), Field("level")] public int Level { get; set; }
                [MaxValue("abc"), Field("rate")] public decimal Rate { get; set; }
                [DecimalPlaces(3, 2), Field("cost")] public decimal Cost { get; set; }
                [NotBlank, Field("blocked")] public bool Blocked { get; set; }
                [BlankZero, Field("name")] public string Name { get; set; } = "";
            }
            """;
        var diagnostics = await AnalyzeAsync(source);
        Assert.Equal(["DF0130", "DF0131", "DF0131", "DF0131", "DF0132", "DF0133", "DF0133"], diagnostics.Select(d => d.Id).Order());
        Assert.Contains(diagnostics, d => d.Id == "DF0130" && d.GetMessage().Contains("'Qty'"));
        Assert.Contains(diagnostics, d => d.Id == "DF0133" && d.GetMessage().Contains("[BlankZero]"));
    }

    [Fact]
    public async Task Reports_NoChangeLog_on_a_virtual_table_or_a_field_without_a_column()
    {
        const string source = """
            using System.ComponentModel.DataAnnotations;
            using DotFoundry.Tables;
            namespace Acme;

            [Table("item")]
            public class Item : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [NoChangeLog, Field("last_used")] public int LastUsed { get; set; }
                [NoChangeLog, FlowField(FlowMethod.Count, typeof(Item), nameof(No)), Field("count")] public int Count { get; set; }
            }

            [Table("log", DataPerCompany = false), NoChangeLog]
            public class Log : TableEntity
            {
                [Key, Field("id")] public int Id { get; set; }
            }

            [Table("buffer", Type = TableType.Virtual), NoChangeLog]
            public class Buffer : TableEntity
            {
                [Key, Field("id")] public int Id { get; set; }
            }
            """;
        var diagnostics = await AnalyzeAsync(source);
        Assert.Equal(["DF0281", "DF0281"], diagnostics.Select(d => d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Count'"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Buffer'"));
    }

    private static CSharpCompilation Compile(string source)
    {
        var references = new[] { typeof(object), typeof(TableEntity), typeof(System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute) }
            .Select(t => MetadataReference.CreateFromFile(t.Assembly.Location))
            .Append(MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll")))
            .ToList<MetadataReference>();
        return CSharpCompilation.Create("Test", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    [Fact]
    public async Task Reports_user_messages_that_do_not_go_through_T()
    {
        const string source = """
            using System;
            using DotFoundry.Tables;
            using static DotFoundry.Globalization.Translations;
            namespace Acme;

            public static class Rules
            {
                public static void Check(string no, int count)
                {
                    if (count == 0) throw new PlatformException("The account is blocked.");
                    if (count == 1) throw new FieldValidationException("Name", $"The account {no} is blocked.");
                    if (count == 2) throw new PlatformException("Account " + no);
                    if (count == 3) throw new PlatformException(T("The account {0} is blocked.", no));
                    if (count == 4) throw new FieldValidationException("Name", T("The account {0} is blocked.", no));
                    if (count == 5) throw new InvalidOperationException("Not for users.");
                }
            }
            """;
        var compilation = Compile(source).WithAnalyzers([new UntranslatedMessageAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0092", "DF0092", "DF0092"], diagnostics.Select(d => d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("FieldValidationException"));
    }

    [Fact]
    public async Task Reports_badly_written_repeated_and_own_dependencies_DF0290()
    {
        const string source = """
            using DotFoundry.Extensions;
            [assembly: Extension("acme.fleet", Dependencies = ["acme.customers>=1.2", "acme.sales", "acme.sales>=2.0", "acme.fleet", "acme.crm>1.0", "acme.hr>=1"])]
            """;
        var compilation = Compile(source).WithAnalyzers([new ExtensionDependenciesAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0290", "DF0290", "DF0290", "DF0290"], diagnostics.Select(d => d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'acme.sales>=2.0' is declared twice"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'acme.fleet' is the extension itself"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'acme.crm>1.0' is not"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'acme.hr>=1' is not"));
    }

    [Fact]
    public async Task Reports_extensible_enums_and_extensions_written_wrong_DF0170_DF0173()
    {
        const string source = """
            using DotFoundry.Tables;
            namespace Acme;

            public sealed class Method : ExtensibleEnum<Method>
            {
                public static readonly Method Pickup = Value(0);
                public static Method Courier = Value(1);
            }

            public class Open : ExtensibleEnum<Open> { public static readonly Open A = Value(0); }
            public sealed class Wrong : ExtensibleEnum<Method> { }

            [ExtendsEnum(typeof(Method))]
            public static class Drones { public static readonly Method Drone = Method.Value(50000); internal static readonly Method Hidden = Method.Value(50001); }

            [ExtendsEnum(typeof(Method))]
            public class NotStatic { }

            public enum Closed { A }
            [ExtendsEnum(typeof(Closed))]
            public static class OnClosed { }
            """;
        var compilation = Compile(source).WithAnalyzers([new ExtensibleEnumAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0170", "DF0170", "DF0170", "DF0170", "DF0173", "DF0173"], diagnostics.Select(d => d.Id).Order());
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Method.Courier'") && d.GetMessage().Contains("public static readonly"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Drones.Hidden'"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Open' must be a sealed class"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("must derive from ExtensibleEnum<Wrong>"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'NotStatic' has [ExtendsEnum]"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("extends Closed, which is not an ExtensibleEnum"));
    }

    [Fact]
    public async Task Warns_of_commit_while_saving_and_of_ForUpdate_on_aggregates_DF0192_DF0193()
    {
        const string source = """
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using DotFoundry.Events;
            using DotFoundry.Tables;
            public class Item : TableEntity
            {
                public int Qty { get; set; }
                public override async Task OnInsertAsync(IDataContext data, CancellationToken cancellationToken) => await data.CommitAsync(cancellationToken);
            }
            public class Subs
            {
                [EventSubscriber(typeof(Item), TableEvent.OnAfterModify)]
                public async Task Changed(Item item, IDataContext data) { await data.CommitAsync(); }
                public async Task Fine(IDataContext data)
                {
                    await data.CommitAsync();
                    var rows = data.Query<Item>().ForUpdate().Where(i => i.Qty > 0).ToList();
                    var count = data.Query<Item>().ForUpdate().Where(i => i.Qty > 0).Count();
                    var any = data.Query<Item>().Where(i => data.Query<Item>().Any()).ForUpdate().ToList();
                }
            }
            """;
        var references = new[] { typeof(Queryable), typeof(Enumerable), typeof(System.Linq.Expressions.Expression) }
            .Select(t => MetadataReference.CreateFromFile(t.Assembly.Location));
        var compilation = Compile(source).AddReferences(references).WithAnalyzers([new TransactionAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0192", "DF0192", "DF0193"], diagnostics.OrderBy(d => d.Location.SourceSpan.Start).Select(d => d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("OnInsertAsync"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("Count"));
    }

    [Fact]
    public async Task Reports_TestField_with_the_field_name_passed_by_hand_DF0135()
    {
        const string source = """
            using DotFoundry.Tables;
            public class Item : TableEntity
            {
                public string No { get; set; } = "";
                public int Qty { get; set; }
                public override void OnInsert()
                {
                    TestField(No, nameof(No));
                    TestField(Qty, field: "Qty");
                    TestField(No);
                    TestField(No, "A");
                    TestField(Qty, 3);
                }
            }
            """;
        var diagnostics = await Compile(source).WithAnalyzers([new TestFieldAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0135", "DF0135"], diagnostics.Select(d => d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'TestField(No)'"));
    }

    [Fact]
    public async Task Warns_of_apis_outside_the_extension_allow_list_DF0121()
    {
        const string source = """
            using System.IO;
            using System.Linq;
            using System.Text.RegularExpressions;
            [assembly: DotFoundry.Extensions.Extension("acme")]
            namespace Acme;

            public static class Tools
            {
                public static string Read(string path) => File.ReadAllText(path);
                public static object? Make(System.Type type) => System.Activator.CreateInstance(type);
                public static string Env() => System.Environment.GetEnvironmentVariable("SECRET") ?? "";
                public static int Allowed(string text)
                {
                    var words = text.Split(' ').Where(w => Regex.IsMatch(w, "^[a-z]+$")).ToList();
                    using var reader = new StringReader(text);
                    return words.Count + System.Environment.ProcessorCount + Path.GetFileName(text).Length;
                }
                public static T New<T>() where T : new() => System.Activator.CreateInstance<T>();
            }
            """;
        var references = new[] { typeof(Enumerable), typeof(System.Text.RegularExpressions.Regex), typeof(File) }
            .Select(t => MetadataReference.CreateFromFile(t.Assembly.Location));
        var compilation = Compile(source).AddReferences(references).WithAnalyzers([new ExtensionApiAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0121", "DF0121", "DF0121"], diagnostics.Select(d => d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("File"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("CreateInstance"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("GetEnvironmentVariable"));
    }

    [Fact]
    public async Task The_api_check_only_runs_in_extensions()
    {
        const string source = """
            namespace Acme;
            public static class Tools { public static string Read(string path) => System.IO.File.ReadAllText(path); }
            """;
        var compilation = Compile(source).WithAnalyzers([new ExtensionApiAnalyzer()]);
        Assert.Empty(await compilation.GetAnalyzerDiagnosticsAsync());
    }

    private const string IconSource = """
        using DotFoundry.Pages;
        using DotFoundry.Tables;
        namespace Acme;

        [Table("thing")] public class Thing : TableEntity { [Field("no")] public string No { get; set; } = ""; }

        public static class Names { public const string Bad = "no-such-icon"; }

        public class ThingList : ListPage<Thing>
        {
            protected override void Build(ListBuilder<Thing> list) => list.Column(t => t.No);
            [PageAction("Typed", Icon = Icon.ShoppingCart)] public void Typed() { }
            [PageAction("Text", Icon = "check")] public void Text() { }
            [PageAction("Unknown", Icon = "no-such-icon")] public void Unknown() { }
            [PageAction("Constant", Icon = Names.Bad)] public void Constant() { }
            [PageAction("Foreign", Icon = "other.extension:logo")] public void Foreign() { }
        }

        public class Steps : CueWidget<Thing>
        {
            protected override void Build(CueBuilder<Thing> cue) => cue.Icon("users").Icon(Icon.Users).Icon("userz");
        }
        """;

    [Fact]
    public async Task Icons_must_be_known_and_written_with_their_constant()
    {
        var compilation = Compile(IconSource).WithAnalyzers([new IconAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["DF0480", "DF0480", "DF0480", "DF0480", "DF0481", "DF0481"], diagnostics.Select(d => d.Id).Order());
        Assert.Contains(diagnostics, d => d.Id == "DF0481" && d.GetMessage() == "Use Icon.Check instead of \"check\"");
        Assert.Contains(diagnostics, d => d.Id == "DF0480" && d.GetMessage().Contains("'userz'"));
        Assert.Contains(diagnostics, d => d.Id == "DF0480" && d.GetMessage().Contains("ExtensionIcons"));
    }

    [Fact]
    public async Task Code_fix_replaces_icon_text_with_its_constant()
    {
        var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Test", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithMetadataReferences(Compile(IconSource).References);
        var document = project.AddDocument("Thing.cs", SourceText.From(IconSource));
        var fix = new UseIconConstantCodeFix();
        for (var i = 0; i < 5; i++)
        {
            var compilation = (await document.Project.GetCompilationAsync())!.WithAnalyzers([new IconAnalyzer()]);
            var diagnostic = (await compilation.GetAnalyzerDiagnosticsAsync()).FirstOrDefault(d => d.Id == "DF0481");
            if (diagnostic is null) break;
            var actions = new List<CodeAction>();
            await fix.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None));
            var operations = await actions.Single().GetOperationsAsync(CancellationToken.None);
            document = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
        }
        var text = (await document.GetTextAsync()).ToString();
        Assert.Contains("[PageAction(\"Text\", Icon = Icon.Check)]", text);
        Assert.Contains("cue.Icon(Icon.Users).Icon(Icon.Users)", text);
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
    {
        var compilation = Compile(source).WithAnalyzers([new TableObjectsAnalyzer()]);
        return await compilation.GetAnalyzerDiagnosticsAsync();
    }

    private static async Task<string> ApplyAllFixesAsync(string source)
    {
        var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Test", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithMetadataReferences(Compile(source).References);
        var document = project.AddDocument("Customer.cs", SourceText.From(source));
        var fix = new AddNameAttributeCodeFix();

        // One fix at a time (as the editor would do), until no DF0001/DF0002 remains.
        for (var i = 0; i < 10; i++)
        {
            var text = (await document.GetTextAsync()).ToString();
            var diagnostic = (await AnalyzeAsync(text)).FirstOrDefault(d => fix.FixableDiagnosticIds.Contains(d.Id));
            if (diagnostic is null) return text;
            var actions = new List<CodeAction>();
            await fix.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None));
            var operations = await actions.Single().GetOperationsAsync(CancellationToken.None);
            var solution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
            document = solution.GetDocument(document.Id)!;
        }
        throw new InvalidOperationException("Too many fixes.");
    }
}
