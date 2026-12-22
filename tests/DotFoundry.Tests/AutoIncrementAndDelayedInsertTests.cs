using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Auto-increment fields (<c>[AutoIncrement]</c>: key only and of type int, <c>DF0070</c>) and lists with inline
/// insertion (<c>[Page(DelayedInsert = true)]</c>, <c>DF0071</c>).
/// </summary>
public class AutoIncrementAndDelayedInsertTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    // ---- Metadatos ----

    [Fact]
    public void Sample_comment_table_has_an_auto_increment_key_and_delayed_insert_pages()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        var table = model.Table(typeof(CustomerComment));
        var entryNo = table.Field(nameof(CustomerComment.EntryNo));
        Assert.True(entryNo.AutoIncrement);
        Assert.True(entryNo.IsKey);
        Assert.False(table.Field(nameof(CustomerComment.CustomerNo)).AutoIncrement);
        Assert.Empty(table.KeyToFill);
        Assert.True(table.IsKeyComplete(new CustomerComment()), "with an auto-increment key, a new row can be inserted right away");

        Assert.True(model.FindPage(typeof(CustomerCommentList).FullName!)!.DelayedInsert);
        Assert.True(model.FindPage(typeof(CustomerCommentsPart).FullName!)!.DelayedInsert);
        Assert.False(model.FindPage(typeof(CustomerList).FullName!)!.DelayedInsert, "inline insertion is off by default");
        Assert.False(model.FindPage(typeof(CustomerContactsPart).FullName!)!.DelayedInsert);
    }

    [Fact]
    public void Key_to_fill_skips_the_auto_increment_and_system_id()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.keys", """
            [Table("line")] public class Line : TableEntity
            {
                [Key, MaxLength(20), Field("document_no")] public string DocumentNo { get; set; } = "";
                [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
            }
            [Table("note")] public class Note : TableEntity { [Field("text")] public string Text { get; set; } = ""; }
            """));
        var line = model.Tables.Single(t => t.Name == "line");
        Assert.Equal(["document_no"], line.KeyToFill.Select(f => f.Name));
        var entity = (TableEntity)Activator.CreateInstance(line.ClrType)!;
        Assert.False(line.IsKeyComplete(entity));
        line.Field("DocumentNo").SetValue(entity, "D1");
        Assert.True(line.IsKeyComplete(entity));
        // Without [Key], the key is SystemId, which the framework sets.
        Assert.Empty(model.Tables.Single(t => t.Name == "note").KeyToFill);
    }

    [Theory]
    [InlineData("[AutoIncrement, Field(\"entry_no\")] public int EntryNo { get; set; }", "only allowed on a primary key field")]
    [InlineData("[Key, AutoIncrement, Field(\"entry_no\")] public long EntryNo { get; set; }", "not Int64")]
    [InlineData("[Key, AutoIncrement, Field(\"entry_no\")] public int? EntryNo { get; set; }", "not Int32?")]
    [InlineData("[Key, AutoIncrement, MaxLength(20), Field(\"entry_no\")] public string EntryNo { get; set; } = \"\";", "not String")]
    public void AutoIncrement_outside_an_int_key_is_DF0070(string field, string message)
    {
        var assembly = DynamicAssembly.Compile("t.ai", $$"""[Table("entry")] public class Entry : TableEntity { {{field}} }""");
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidAutoIncrement, error.Code);
        Assert.Contains(message, error.Message);
        Assert.Contains("Entry.EntryNo", error.Message);
    }

    [Fact]
    public void Two_auto_increments_and_one_in_a_table_extension_are_DF0070()
    {
        var two = DynamicAssembly.Compile("t.ai2", """
            [Table("entry")] public class Entry : TableEntity
            {
                [Key, AutoIncrement, Field("a")] public int A { get; set; }
                [Key, AutoIncrement, Field("b")] public int B { get; set; }
            }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(two)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidAutoIncrement, error.Code);
        Assert.Contains("only one is allowed", error.Message);

        var extension = DynamicAssembly.Compile("t.ai3", """
            [Table("entry")] public class Entry : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; }
            [ExtendsTable<Entry>] public class EntryMore : TableExtension<Entry> { [AutoIncrement, Field("counter")] public int Counter { get; set; } }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(extension)).Errors;
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidAutoIncrement && e.Message.Contains("EntryMore.Counter"));
    }

    private const string Lines = """
        [Table("header")] public class Header : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
        [Table("line")] public class Line : TableEntity
        {
            [Key, MaxLength(20), Field("document_no")] public string DocumentNo { get; set; } = "";
            [Key, Field("line_no")] public int LineNo { get; set; }
            [MaxLength(50), Field("description")] public string Description { get; set; } = "";
        }
        """;

    [Fact]
    public void DelayedInsert_on_a_FactBox_is_DF0071()
    {
        var assembly = DynamicAssembly.Compile("t.di1", Lines + """
            [Page(DelayedInsert = true)] public class HeaderBox : FactBoxPage<Header> { protected override void Build(FactBoxBuilder<Header> box) => box.Field(h => h.No); }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidDelayedInsert, error.Code);
        Assert.Contains("only allowed on a ListPage, ListPartPage or CardPage", error.Message);
    }

    [Fact]
    public void DelayedInsert_on_a_card_defers_the_insert()
    {
        // On a card, the new record is inserted when leaving it (the card decides); the compiler only records it.
        var assembly = DynamicAssembly.Compile("t.di3", Lines + """
            [Page(DelayedInsert = true)] public class HeaderCard : CardPage<Header> { protected override void Build(CardBuilder<Header> card) => card.Group("General", g => g.Field(h => h.No)); }
            """);
        var page = MetadataCompiler.Compile(assembly).Pages.Single(p => p.Name.EndsWith("HeaderCard"));
        Assert.True(page.DelayedInsert);
    }

    [Fact]
    public void NewDialog_names_fields_of_the_card_DF0650()
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.nd1", Lines + """
            [Page] public class LineCard : CardPage<Line>
            {
                protected override void Build(CardBuilder<Line> card) { card.Group("General", g => { g.Field(l => l.DocumentNo); g.Field(l => l.LineNo); }); card.NewDialog(l => l.DocumentNo, l => l.Description); }
            }
            """))).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidNewDialog, error.Code);
        Assert.Contains("'Line.Description'", error.Message);
    }

    [Fact]
    public void DelayedInsert_list_must_let_the_user_fill_the_key_DF0071()
    {
        // The LineNo column is missing and DocumentNo is read-only: no new line could be inserted.
        var missing = DynamicAssembly.Compile("t.di2", Lines + """
            [Page(DelayedInsert = true)] public class LineList : ListPage<Line>
            {
                protected override void Build(ListBuilder<Line> list) { list.Column(l => l.DocumentNo).ReadOnly(); list.Column(l => l.Description); }
            }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(missing)).Errors;
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidDelayedInsert, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("'Line.DocumentNo'"));
        Assert.Contains(errors, e => e.Message.Contains("'Line.LineNo'"));

        // With both columns editable it compiles.
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.di3", Lines + """
            [Page(DelayedInsert = true)] public class LineList : ListPage<Line>
            {
                protected override void Build(ListBuilder<Line> list) { list.Column(l => l.DocumentNo); list.Column(l => l.LineNo); list.Column(l => l.Description); }
            }
            """));
        Assert.True(Assert.Single(model.Pages).DelayedInsert);
    }

    [Fact]
    public void DelayedInsert_part_gets_its_key_from_the_link()
    {
        // Document lines: DocumentNo comes from the link and LineNo auto-increments, so the description is enough.
        const string part = """
            [Table("header")] public class Header : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Table("line")] public class Line : TableEntity
            {
                [Key, MaxLength(20), Field("document_no")] public string DocumentNo { get; set; } = "";
                [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
                [MaxLength(50), Field("description")] public string Description { get; set; } = "";
            }
            [Page(DelayedInsert = true)] public class LinesPart : ListPartPage<Line> { protected override void Build(ListBuilder<Line> list) => list.Column(l => l.Description); }
            """;
        var linked = MetadataCompiler.Compile(DynamicAssembly.Compile("t.di4", part + """
            [Page] public class HeaderCard : CardPage<Header>
            {
                protected override void Build(CardBuilder<Header> card) { card.Group("General", g => g.Field(h => h.No)); card.Part<LinesPart>().Link<Line>(l => l.DocumentNo, h => h.No); }
            }
            """));
        Assert.True(linked.Pages.Single(p => p.Kind == PageKind.ListPart).DelayedInsert);

        var unlinked = DynamicAssembly.Compile("t.di5", part + """
            [Page] public class HeaderCard : CardPage<Header>
            {
                protected override void Build(CardBuilder<Header> card) { card.Group("General", g => g.Field(h => h.No)); card.Part<LinesPart>(); }
            }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(unlinked)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidDelayedInsert, error.Code);
        Assert.Contains("'Line.DocumentNo' is not an editable column nor linked to the host page", error.Message);
    }

    // ---- PostgreSQL ----

    [Fact]
    public async Task Auto_increment_key_is_an_identity_numbered_on_insert()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ai1", """
            [Table("entry")] public class Entry : TableEntity
            {
                [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
                [MaxLength(50), Field("text")] public string Text { get; set; } = "";
            }
            """));
        await using (var context = pg.CreateContext(model))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.Contains(report.Statements, s => s.Contains("entry_no integer GENERATED BY DEFAULT AS IDENTITY"));
            Assert.Empty((await pg.Synchronizer(context).SynchronizeAsync()).Statements);
        }

        var table = model.Tables.Single();
        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var numbers = new List<int>();
        foreach (var text in new[] { "first", "second", "third" })
        {
            var entity = (TableEntity)Activator.CreateInstance(table.ClrType)!;
            table.Field("Text").SetValue(entity, text);
            var saved = await service.SaveAsync(table, entity, version: null);
            numbers.Add((int)table.Field("EntryNo").GetValue(saved.Entity)!);
        }
        Assert.Equal([1, 2, 3], numbers);

        // The number can also be given by hand (BY DEFAULT), as when importing data.
        var manual = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        table.Field("EntryNo").SetValue(manual, 100);
        table.Field("Text").SetValue(manual, "manual");
        await service.SaveAsync(table, manual, version: null);
        Assert.Equal(100, (int)table.Field("EntryNo").GetValue((await service.FindAsync(table, manual.SystemId))!.Entity)!);
    }

    [Fact]
    public async Task A_key_that_becomes_auto_increment_continues_after_the_highest_number()
    {
        pg.SkipIfUnavailable();
        const string plain = """
            [Table("entry")] public class Entry : TableEntity
            {
                [Key, Field("entry_no")] public int EntryNo { get; set; }
                [MaxLength(50), Field("text")] public string Text { get; set; } = "";
            }
            """;
        var v1 = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ai2", plain));
        await using (var context = pg.CreateContext(v1))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.DoesNotContain(report.Statements, s => s.Contains("IDENTITY"));
        }
        var service = new TableService(new Factory(pg, v1), TimeProvider.System);
        var table = v1.Tables.Single();
        foreach (var number in new[] { 3, 7 })
        {
            var entity = (TableEntity)Activator.CreateInstance(table.ClrType)!;
            table.Field("EntryNo").SetValue(entity, number);
            await service.SaveAsync(table, entity, version: null);
        }

        var v2 = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ai2", plain.Replace("[Key, Field", "[Key, AutoIncrement, Field")));
        await using (var context = pg.CreateContext(v2))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.Contains(report.Statements, s => s.Contains("ADD GENERATED BY DEFAULT AS IDENTITY"));
            Assert.Empty((await pg.Synchronizer(context).SynchronizeAsync()).Statements);
        }
        var table2 = v2.Tables.Single();
        var next = await new TableService(new Factory(pg, v2), TimeProvider.System).SaveAsync(table2, (TableEntity)Activator.CreateInstance(table2.ClrType)!, version: null);
        Assert.Equal(8, (int)table2.Field("EntryNo").GetValue(next.Entity)!);

        // And it can stop being one without losing data: the column becomes a plain integer again.
        var v3 = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ai2", plain));
        await using (var context = pg.CreateContext(v3))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.Contains(report.Statements, s => s.Contains("DROP IDENTITY"));
            Assert.Equal(3, await context.Database.SqlQueryRaw<int>("select count(*)::int as \"Value\" from acme_ai2.entry").SingleAsync());
        }
        await using var connection = new NpgsqlConnection(pg.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand("select attidentity::text from pg_attribute where attrelid = 'acme_ai2.entry'::regclass and attname = 'entry_no'", connection);
        Assert.Equal(string.Empty, await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Sample_comments_are_numbered_per_table_across_companies()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var customers = model.Table(typeof(Customer));
        var comments = model.Table(typeof(CustomerComment));
        async Task<int> Insert(string company, string customer)
        {
            var service = new TableService(new Factory(pg, model, company), TimeProvider.System);
            var existing = await service.ListAsync(customers, new Data.Querying.ListQuery { Filters = [new(nameof(Customer.No), Data.Querying.ListOperator.Equals, customer)] });
            if (existing.Items.Count == 0)
                await service.SaveAsync(customers, new Customer { No = customer, Name = customer }, null);
            var saved = await service.SaveAsync(comments, new CustomerComment { CustomerNo = customer, Comment = "Hello" }, null);
            return ((CustomerComment)saved.Entity).EntryNo;
        }
        var a = await Insert("Main", "AI-C1");
        var b = await Insert("Other", "AI-C1");
        var c = await Insert("Main", "AI-C1");
        // One counter for the table: numbers do not repeat across companies.
        Assert.True(a > 0);
        Assert.True(b > a && c > b);
        // And OnInsert still validates the row: without a comment it is not inserted.
        var service = new TableService(new Factory(pg, model, "Main"), TimeProvider.System);
        await Assert.ThrowsAnyAsync<PlatformException>(() => service.SaveAsync(comments, new CustomerComment { CustomerNo = "AI-C1" }, null));
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model, string company = PostgresFixture.Company) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, company: company);
    }
}
