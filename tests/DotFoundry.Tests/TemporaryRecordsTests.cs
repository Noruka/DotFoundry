using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data.Querying;
using DotFoundry.Dialogs;
using DotFoundry.Linq;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Dialogs;
using DotFoundry.Tables;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>An extension compiled in the test with temporary tables, progress windows and action shortcuts.</summary>
public sealed class TemporaryRecordsTestEnvironment : DotFoundryTestEnvironment
{
    public const string Source = """
        namespace Kit.Temporary {
        using System.Linq;
        using System.Threading.Tasks;
        using DotFoundry.Linq;

        [Table("tmp_sale")] public class TmpSale : TableEntity
        {
            [Key, MaxLength(20)] public string No { get; set; } = "";
            [MaxLength(20)] public string Customer { get; set; } = "";
            public decimal Amount { get; set; }
            public bool Posted { get; set; }
        }

        [Table("tmp_customer_total")] public class TmpCustomerTotal : TableEntity
        {
            [Key, MaxLength(20)] public string Customer { get; set; } = "";
            public decimal Amount { get; set; }
            public int Sales { get; set; }
        }

        [Page] public class TmpCustomerTotals : ListPage<TmpCustomerTotal>
        {
            protected override void Build(ListBuilder<TmpCustomerTotal> list) { list.Column(t => t.Customer); list.Column(t => t.Amount); list.Column(t => t.Sales); }
        }

        [Page] public class TmpSales : ListPage<TmpSale>
        {
            protected override void Build(ListBuilder<TmpSale> list) { list.Column(s => s.No); list.Column(s => s.Customer); list.Column(s => s.Amount); }

            private static async Task<TemporaryTable<TmpCustomerTotal>> TotalsAsync(IDataContext data)
            {
                var totals = new TemporaryTable<TmpCustomerTotal>();
                foreach (var sale in await data.Query<TmpSale>().Where(s => s.No.StartsWith("TS-")).ToListAsync())
                {
                    var total = totals.Find(sale.Customer) ?? totals.Add(new TmpCustomerTotal { Customer = sale.Customer });
                    total.Amount += sale.Amount;
                    total.Sales++;
                }
                return totals;
            }

            [PageAction("Totals", Permission = "Read", ShortcutKey = "Alt+T")]
            public async Task Totals(ActionContext<TmpSale> context)
            {
                var picked = await context.LookupAsync<TmpCustomerTotals, TmpCustomerTotal>(await TotalsAsync(context.Data));
                context.Message(picked is null ? "none" : $"{picked.Customer}={picked.Amount:0.##}/{picked.Sales}");
            }

            [PageAction("Pick customers", Permission = "Read")]
            public async Task PickCustomers(ActionContext<TmpSale> context)
            {
                var picked = await context.LookupManyAsync<TmpCustomerTotals, TmpCustomerTotal>(await TotalsAsync(context.Data));
                context.Message(string.Join(",", picked.Select(t => t.Customer)));
            }

            [PageAction("Post all", ShortcutKey = "ctrl+shift+p")]
            public async Task PostAll(ActionContext<TmpSale> context)
            {
                var sales = await context.Data.Query<TmpSale>().Where(s => !s.Posted && s.No.StartsWith("TP-")).OrderBy(s => s.No).ToListAsync();
                using var progress = context.OpenProgress("Posting sales", sales.Count);
                foreach (var sale in sales)
                {
                    progress.Increment(sale.No);
                    sale.Posted = true;
                    await context.Data.SaveChangesAsync();
                }
                context.Message($"{sales.Count} posted");
            }

            [PageAction("Forget to close", Permission = "Read")]
            public void ForgetToClose(ActionContext<TmpSale> context) => context.OpenProgress("Left open");
        }
        }
        """;

    public static readonly System.Reflection.Assembly Assembly = DynamicAssembly.Compile("kit.temporary", Source, "Kit.Temporary");

    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension(Assembly);
}

/// <summary>
/// Temporary tables (keys, auto-increment, LINQ, copies, <c>DF0642</c>/<c>DF0643</c>), picking from them in a dialog,
/// progress windows (shown, closed by the runtime, cancelled with <c>DF0644</c>) and action shortcuts (<c>DF0640</c>/<c>DF0641</c>).
/// </summary>
public class TemporaryRecordsTests(TemporaryRecordsTestEnvironment env) : IClassFixture<TemporaryRecordsTestEnvironment>
{
    public sealed class Line : TableEntity
    {
        [Key, MaxLength(20)] public string Document { get; set; } = "";
        [Key] public int LineNo { get; set; }
        public decimal Amount { get; set; }
    }

    public sealed class Entry : TableEntity
    {
        [Key, AutoIncrement] public int EntryNo { get; set; }
        public decimal Amount { get; set; }
    }

    public sealed class Note : TableEntity
    {
        [MaxLength(50)] public string Text { get; set; } = "";
    }

    [Fact]
    public void A_temporary_table_keeps_its_rows_unique_by_key_and_sorted()
    {
        var lines = new TemporaryTable<Line>();
        lines.Add(new Line { Document = "B", LineNo = 10, Amount = 1 });
        lines.Add(new Line { Document = "A", LineNo = 20, Amount = 2 });
        lines.Add(new Line { Document = "A", LineNo = 10, Amount = 3 });

        Assert.Equal(["Document", "LineNo"], TemporaryTable<Line>.KeyNames);
        Assert.Equal([3m, 2m, 1m], lines.Select(l => l.Amount));
        Assert.Equal(5m, lines.Query().Where(l => l.Document == "A").Sum(l => l.Amount));
        Assert.Equal(2m, lines.Get("A", 20).Amount);
        Assert.Null(lines.Find("C", 10));
        Assert.All(lines, l => Assert.NotEqual(Guid.Empty, l.SystemId));

        var duplicate = Assert.Throws<PlatformException>(() => lines.Add(new Line { Document = "A", LineNo = 10 }));
        Assert.Contains(TemporaryTableErrors.DuplicateKey, duplicate.Message);
        Assert.Contains("Document='A', LineNo='10'", duplicate.Message);
        Assert.False(lines.TryAdd(new Line { Document = "B", LineNo = 10 }));
        var missing = Assert.Throws<PlatformException>(() => lines.Get("Z", 1));
        Assert.Contains(TemporaryTableErrors.RowNotFound, missing.Message);
        Assert.Throws<ArgumentException>(() => lines.Find("A"));

        // A key changed in place is found by its new value, and the old one is free again.
        lines.Get("B", 10).LineNo = 30;
        Assert.NotNull(lines.Find("B", 30));
        Assert.Null(lines.Find("B", 10));
        Assert.True(lines.TryAdd(new Line { Document = "B", LineNo = 10 }));

        Assert.Equal(2, lines.RemoveWhere(l => l.Document == "B"));
        Assert.True(lines.Remove(lines.Get("A", 10)));
        Assert.Single(lines);
        lines.Clear();
        Assert.True(lines.IsEmpty);
    }

    [Fact]
    public async Task Auto_increment_keys_are_numbered_and_tables_without_a_key_use_the_system_id()
    {
        var entries = new TemporaryTable<Entry>([new Entry { Amount = 1 }, new Entry { Amount = 2 }, new Entry { EntryNo = 10, Amount = 3 }]);
        entries.Add(new Entry { Amount = 4 });
        Assert.Equal([1, 2, 10, 11], entries.Select(e => e.EntryNo));
        Assert.Equal(10m, await entries.Query().SumAsync(e => e.Amount));

        var notes = new TemporaryTable<Note>();
        var note = notes.Add(new Note { Text = "x" });
        Assert.Same(note, notes.Get(note.SystemId));
        Assert.Equal(["SystemId"], TemporaryTable<Note>.KeyNames);
    }

    [Fact]
    public async Task Copying_from_a_query_adds_independent_copies()
    {
        var source = new List<Line> { new() { Document = "D", LineNo = 1, Amount = 5 }, new() { Document = "D", LineNo = 2, Amount = 6 } };
        var copy = new TemporaryTable<Line>();
        Assert.Equal(2, await copy.CopyFromAsync(source.AsQueryable()));
        copy.Get("D", 1).Amount = 50;
        Assert.Equal(5, source[0].Amount);
        Assert.NotSame(source[0], copy.Get("D", 1));
    }

    [Fact]
    public void A_progress_window_counts_and_throws_once_cancelled()
    {
        var progress = new ProgressDialog("Work", 3);
        var changes = 0;
        progress.Changed += () => changes++;
        progress.Increment("first");
        progress.Update("still first");
        progress.Update(2);
        Assert.Equal((2, "still first", 3), (progress.Current, progress.Text, changes));

        progress.Cancel();
        Assert.True(progress.IsCancelled);
        Assert.True(progress.CancellationToken.IsCancellationRequested);
        var cancelled = Assert.Throws<PlatformException>(() => progress.Increment());
        Assert.Contains(DialogErrors.ProgressCancelled, cancelled.Message);
        Assert.Contains("Work", cancelled.Message);

        var closed = 0;
        progress.Closed += () => closed++;
        progress.Dispose();
        progress.Dispose();
        Assert.Equal(1, closed);
        Assert.True(progress.IsClosed);
    }

    [Fact]
    public void Without_a_user_a_progress_window_is_not_shown_but_works()
    {
        using var progress = new RuntimeUserDialogs(null, new DialogPresenter(), TimeSpan.FromSeconds(1)).OpenProgress("Background", 2);
        progress.Increment("one");
        progress.Increment("two");
        Assert.Equal(2, progress.Current);
    }

    [Theory]
    [InlineData("ctrl+shift+p", "Ctrl+Shift+P")]
    [InlineData("Alt+Shift+n", "Shift+Alt+N")]
    [InlineData("F9", "F9")]
    [InlineData("shift+f2", "Shift+F2")]
    [InlineData("Ctrl+Alt+Delete", "Ctrl+Alt+Delete")]
    [InlineData("Shift+Ctrl+pagedown", "Ctrl+Shift+PageDown")]
    public void Shortcuts_are_normalized(string text, string canonical)
    {
        Assert.True(ShortcutKeys.TryNormalize(text, out var normalized, out var error), error);
        Assert.Equal(canonical, normalized);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("P", "needs Ctrl or Alt")]
    [InlineData("Shift+P", "needs Ctrl or Alt")]
    [InlineData("Ctrl+Shift+1", "symbol")]
    [InlineData("Ctrl+Space", "not a supported key")]
    [InlineData("Meta+P", "not a modifier")]
    [InlineData("Ctrl+Ctrl+P", "repeated")]
    [InlineData("Ctrl+C", "already used")]
    [InlineData("ctrl+k", "already used")]
    [InlineData("F5", "already used")]
    [InlineData("F13", "not a supported key")]
    public void Bad_or_reserved_shortcuts_are_refused(string text, string reason)
    {
        Assert.False(ShortcutKeys.TryNormalize(text, out _, out var error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Shortcuts_are_compiled_and_checked_per_page_with_its_extensions()
    {
        var model = MetadataCompiler.Compile(TemporaryRecordsTestEnvironment.Assembly);
        var sales = model.Pages.Single(p => p.ClrType.Name == "TmpSales");
        Assert.Equal("Ctrl+Shift+P", sales.FindAction("PostAll")!.ShortcutKey);
        Assert.Equal("Alt+T", sales.FindAction("Totals")!.ShortcutKey);
        Assert.Null(sales.FindAction("PickCustomers")!.ShortcutKey);

        var invalid = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.badkey", """
            [Table("a")] public class A : TableEntity { [Key, MaxLength(5)] public string No { get; set; } = ""; }
            [Page] public class AList : ListPage<A>
            {
                [PageAction("Copy", ShortcutKey = "Ctrl+C")] public void Copy() { }
                protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); }
            }
            """)));
        Assert.Contains(invalid.Errors, e => e.Code == MetadataErrorCodes.InvalidShortcutKey && e.Message.Contains("already used"));

        var duplicate = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.dupkey", """
            [Table("b")] public class B : TableEntity { [Key, MaxLength(5)] public string No { get; set; } = ""; }
            [Page] public class BList : ListPage<B>
            {
                [PageAction("Post", ShortcutKey = "F9")] public void Post() { }
                protected override void Build(ListBuilder<B> list) { list.Column(b => b.No); }
            }
            [ExtendsPage<BList>] public class BListMore
            {
                [PageAction("Release", ShortcutKey = "f9")] public void Release() { }
            }
            """)));
        var clash = Assert.Single(duplicate.Errors, e => e.Code == MetadataErrorCodes.DuplicateShortcutKey);
        Assert.Contains("'BList.Post'", clash.Message);
        Assert.Contains("'BListMore.Release'", clash.Message);
    }

    [Fact]
    public async Task Code_picks_one_or_several_rows_of_a_temporary_table_in_a_dialog()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        await Insert(session, "TS-1", "ACME", 10);
        await Insert(session, "TS-2", "ACME", 5);
        await Insert(session, "TS-3", "GLOBEX", 7);
        var list = await OpenList(session, "TmpSales");

        // Without a user the lookup fails and says what it asked.
        var noUser = await Assert.ThrowsAnyAsync<Exception>(() => (Task)list.InvokeAsync("Totals", null, null, CancellationToken.None));
        Assert.Contains(DialogErrors.NoUser, noUser.Message);

        // The test answers with a row of the temporary table, matched by its SystemId.
        var picked = new PickingSurface(rows => [rows.Single(r => (string)Get(r, "Customer")! == "ACME").SystemId]);
        using (session.Services.GetRequiredService<DialogPresenter>().Attach(picked))
        {
            TestActionResult one = await list.InvokeAsync("Totals", null, null, CancellationToken.None);
            Assert.Equal("ACME=15/2", Assert.Single(one.Messages));
            Assert.Equal("TmpCustomerTotals", picked.Page!.ClrType.Name);
            Assert.Equal(["ACME", "GLOBEX"], picked.Rows!.Select(r => (string)Get(r, "Customer")!));
        }

        // Nothing was written: a temporary table never reaches the database.
        var table = env.Model.Tables.Single(t => t.Name == "tmp_customer_total");
        Assert.Equal(0, await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().CountAsync(table, []));

        var many = new PickingSurface(rows => [.. rows.Select(r => r.SystemId)]);
        using (session.Services.GetRequiredService<DialogPresenter>().Attach(many))
        {
            TestActionResult several = await list.InvokeAsync("PickCustomers", null, null, CancellationToken.None);
            Assert.Equal("ACME,GLOBEX", Assert.Single(several.Messages));
            Assert.True(many.Many);
        }

        session.Answer([null]);
        TestActionResult cancelled = await list.InvokeAsync("Totals", null, null, CancellationToken.None);
        Assert.Equal("none", Assert.Single(cancelled.Messages));
    }

    [Fact]
    public async Task A_progress_window_shows_the_steps_closes_with_the_action_and_cancelling_rolls_back()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        await Insert(session, "TP-1", "ACME", 1);
        await Insert(session, "TP-2", "ACME", 2);
        var list = await OpenList(session, "TmpSales");

        session.Answer();
        TestActionResult posted = await list.InvokeAsync("PostAll", null, null, CancellationToken.None);
        Assert.Equal("2 posted", Assert.Single(posted.Messages));
        var window = Assert.Single(session.Progress);
        Assert.Equal(("Posting sales", 2, 2, "TP-2"), (window.Title, window.Total, window.Current, window.Text));
        Assert.True(((ProgressDialog)window).IsClosed);

        await list.InvokeAsync("ForgetToClose", null, null, CancellationToken.None);
        Assert.True(((ProgressDialog)session.Progress[^1]).IsClosed);

        // The user presses Cancel as soon as the window shows: the next step throws and nothing is saved.
        await Insert(session, "TP-3", "ACME", 3);
        using (session.Services.GetRequiredService<DialogPresenter>().Attach(new CancellingSurface()))
        {
            var cancelled = await Assert.ThrowsAnyAsync<Exception>(() => (Task)list.InvokeAsync("PostAll", null, null, CancellationToken.None));
            Assert.Contains(DialogErrors.ProgressCancelled, cancelled.Message);
        }
        var sales = env.Model.Tables.Single(t => t.Name == "tmp_sale");
        var unposted = await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().ListAsync(sales,
            new ListQuery { Filters = [new ListFilter("Posted", ListOperator.Equals, "false"), new ListFilter("No", ListOperator.StartsWith, "TP-")] }, count: false);
        Assert.Equal("TP-3", Get(Assert.Single(unposted.Items), "No"));
    }

    private sealed class PickingSurface(Func<IReadOnlyList<TableEntity>, IReadOnlyList<Guid>> pick) : IDialogSurface
    {
        public PageMetadata? Page { get; private set; }
        public IReadOnlyList<TableEntity>? Rows { get; private set; }
        public bool Many { get; private set; }

        public Task<IReadOnlyList<Guid>?> PickTemporaryAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, bool many, CancellationToken cancellationToken)
        {
            (Page, Rows, Many) = (page, rows, many);
            return Task.FromResult<IReadOnlyList<Guid>?>(pick(rows));
        }

        public Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>?> PickAsync(PageMetadata page, IReadOnlyList<ListFilter> filters, bool many, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RunModalAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void ShowProgress(ProgressDialog progress) { }
    }

    private sealed class CancellingSurface : IDialogSurface
    {
        public void ShowProgress(ProgressDialog progress) => progress.Cancel();

        public Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>?> PickAsync(PageMetadata page, IReadOnlyList<ListFilter> filters, bool many, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>?> PickTemporaryAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, bool many, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RunModalAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static async Task Insert(TestSession session, string no, string customer, decimal amount)
    {
        var sale = (TableEntity)Activator.CreateInstance(TemporaryRecordsTestEnvironment.Assembly.GetType("Kit.Temporary.TmpSale")!)!;
        sale.GetType().GetProperty("No")!.SetValue(sale, no);
        sale.GetType().GetProperty("Customer")!.SetValue(sale, customer);
        sale.GetType().GetProperty("Amount")!.SetValue(sale, amount);
        var table = session.Environment.Model.FindTable(sale.GetType())!;
        await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().SaveAsync(table, sale, null);
    }

    private static object? Get(object row, string property) => row.GetType().GetProperty(property)!.GetValue(row);

    private static async Task<dynamic> OpenList(TestSession session, string page)
    {
        var method = typeof(TestSession).GetMethod(nameof(TestSession.OpenListAsync))!;
        var task = (Task)method.MakeGenericMethod(TemporaryRecordsTestEnvironment.Assembly.GetType($"Kit.Temporary.{page}")!).Invoke(session, [Array.Empty<string>()])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
}
