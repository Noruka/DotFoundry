using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;
using DotFoundry.UI;

namespace DotFoundry.Tests;

/// <summary>
/// Pantallas de sistema como páginas normales (Shiruka, 15/10/2026): tablas virtuales con su origen, sus errores de
/// compilación (DF0100, DF0101) y las direcciones (las antiguas redirigen; una lista gana a una subpágina con su caption).
/// </summary>
public class SystemPagesTests
{
    private const string Source = """
        [Table("note", Type = TableType.Virtual)] public class Note : TableEntity
        {
            [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
            [MaxLength(50), Field("text")] public string Text { get; set; } = "";
            [MaxLength(50), Field("stamp")] public string Stamp { get; set; } = "";
        }

        // Un origen en memoria: guarda una copia y calcula Stamp, como el secreto de un cliente de la API.
        public class NoteSource : TableSource<Note>
        {
            public static readonly System.Collections.Generic.List<Note> Rows = new();

            public override System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Note>> ReadAsync(TableSourceQuery query, System.Threading.CancellationToken cancellationToken)
                => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<Note>>(System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(Rows, Copy)));

            public override System.Threading.Tasks.Task<Note> InsertAsync(Note row, System.Threading.CancellationToken cancellationToken)
            {
                if (System.Linq.Enumerable.Any(Rows, r => r.Code == row.Code)) throw new PlatformException("Duplicate");
                var saved = Copy(row);
                saved.Stamp = "new:" + row.Text;
                Rows.Add(saved);
                return System.Threading.Tasks.Task.FromResult(Copy(saved));
            }

            public override System.Threading.Tasks.Task<Note> ModifyAsync(Note row, System.Threading.CancellationToken cancellationToken)
            {
                var saved = System.Linq.Enumerable.Single(Rows, r => r.Code == row.Code);
                saved.Text = row.Text;
                saved.Stamp = "modified:" + row.Text;
                return System.Threading.Tasks.Task.FromResult(Copy(saved));
            }

            private static Note Copy(Note n) => new() { Code = n.Code, Text = n.Text, Stamp = n.Stamp };
        }

        [Page(UsageCategory.Administration)] public class NoteList : ListPage<Note>
        {
            protected override void Build(ListBuilder<Note> list) { list.CardPage<NoteCard>(); list.Column(n => n.Code); list.Column(n => n.Text); }
        }

        [Page] public class NoteCard : CardPage<Note>
        {
            protected override void Build(CardBuilder<Note> card) => card.Group("General", g => { g.Field(n => n.Code); g.Field(n => n.Text); });
        }
        """;

    private static (TableService Tables, TableMetadata Table, MetadataModel Model, System.Collections.IList Rows) Build()
    {
        var assembly = DynamicAssembly.Compile("t.virtual", Source);
        var model = MetadataCompiler.Compile(assembly);
        var table = model.Tables.Single(t => t.Name == "note");
        var sourceType = assembly.GetType("NoteSource")!;
        var services = new ServiceCollection();
        services.AddScoped(typeof(TableSource<>).MakeGenericType(table.ClrType), sourceType);
        var provider = services.BuildServiceProvider();
        var user = new DevelopmentUser();
        var factory = new NoDatabase();
        var sources = new TableSources(provider, factory, user);
        var tables = new TableService(factory, new FakeTimeProvider(), user: user, sources: sources);
        var rows = (System.Collections.IList)sourceType.GetField("Rows")!.GetValue(null)!;
        rows.Clear();
        return (tables, table, model, rows);
    }

    private static TableEntity Note(TableMetadata table, string code, string text)
    {
        var note = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        table.Field("Code").SetValue(note, code);
        table.Field("Text").SetValue(note, text);
        return note;
    }

    [Fact]
    public async Task A_virtual_table_lists_finds_saves_and_deletes_through_its_source()
    {
        var (tables, table, _, rows) = Build();
        Assert.True(table.IsVirtual);
        Assert.True(tables.Can(table, TablePermission.Read | TablePermission.Insert | TablePermission.Modify));
        // Sin DeleteAsync en el origen no hay «Delete».
        Assert.False(tables.Can(table, TablePermission.Delete));

        var first = Note(table, "B", "second");
        var saved = await tables.SaveAsync(table, first, null);
        Assert.Same(first, saved.Entity);
        Assert.Equal(TableService.VirtualVersion, saved.Version);
        Assert.Equal("new:second", table.Field("Stamp").GetValue(first));   // lo que calculó el origen vuelve a la ficha
        Assert.Equal(TableSources.VirtualId(table, first), first.SystemId);
        Assert.NotEqual(Guid.Empty, first.SystemId);
        await tables.SaveAsync(table, Note(table, "A", "first"), null);
        await tables.SaveAsync(table, Note(table, "C", "third"), null);
        Assert.Equal(3, rows.Count);

        // La plataforma filtra, ordena y pagina en memoria.
        var page = await tables.ListAsync(table, new ListQuery { Sort = [new ListSort("Code")], Skip = 1, Take = 1 });
        Assert.Equal(3, page.Total);
        Assert.Equal("B", table.Field("Code").GetValue(Assert.Single(page.Items)));
        var filtered = await tables.ListAsync(table, new ListQuery { Filters = [new ListFilter("Text", ListOperator.Contains, "ir")] });
        Assert.Equal(["A", "C"], filtered.Items.Select(i => table.Field("Code").GetValue(i)).Order());

        // La misma clave da la misma SystemId: la ficha se encuentra por ella.
        var found = await tables.FindAsync(table, first.SystemId);
        Assert.NotNull(found);
        Assert.Equal("second", table.Field("Text").GetValue(found.Entity));

        // Un campo que cambió mientras el origen guardaba no se pisa con lo guardado.
        table.Field("Text").SetValue(found.Entity, "changed");
        await tables.SaveAsync(table, found.Entity, found.Version);
        Assert.Equal("modified:changed", table.Field("Stamp").GetValue(found.Entity));

        await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(table, [new ListFilter("Code", ListOperator.Equals, "A")]));
    }

    [Fact]
    public void Virtual_ids_come_from_the_table_and_the_key()
    {
        var (_, table, _, _) = Build();
        Assert.Equal(TableSources.VirtualId(table, Note(table, "A", "x")), TableSources.VirtualId(table, Note(table, "A", "y")));
        Assert.NotEqual(TableSources.VirtualId(table, Note(table, "A", "x")), TableSources.VirtualId(table, Note(table, "B", "x")));
    }

    [Fact]
    public void A_virtual_table_without_a_source_cannot_be_opened()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.virtual.none", Source));
        var table = model.Tables.Single(t => t.Name == "note");
        var user = new DevelopmentUser();
        var tables = new TableService(new NoDatabase(), new FakeTimeProvider(), user: user, sources: new TableSources(new ServiceCollection().BuildServiceProvider(), new NoDatabase(), user));
        Assert.False(tables.Can(table, TablePermission.Read));
        Assert.False(tables.CanOpen(model.Pages.Single(p => p.ClrType.Name == "NoteList")));
    }

    [Theory]
    [InlineData("""
        [Table("v", Type = TableType.Virtual)] public class V : TableEntity
        {
            [Key, MaxLength(5), Field("no")] public string No { get; set; } = "";
            [Media, Field("photo")] public Guid? Photo { get; set; }
        }
        """, "DF0100", "a virtual table has no columns")]
    [InlineData("""
        [Table("v", Type = TableType.Virtual)] public class V : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class VList : ListPage<V> { protected override void Build(ListBuilder<V> list) { list.Column(v => v.No); list.Attachments(); } }
        """, "DF0100", "only lists, cards and parts")]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>
        {
            [PageAction("Upload")] public void Upload(ActionFile one, ActionFile two) { }
            protected override void Build(ListBuilder<A> list) => list.Column(a => a.No);
        }
        """, "DF0101", "more than one ActionFile")]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>
        {
            [PageAction("Go", Accept = ".txt")] public void Go() { }
            protected override void Build(ListBuilder<A> list) => list.Column(a => a.No);
        }
        """, "DF0101", "no ActionFile parameter")]
    public void Rejects_bad_virtual_tables_and_file_actions(string source, string code, string message)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.virtualbad", source)));
        Assert.Contains(error.Errors, e => e.Code == code && e.Message.Contains(message));
    }

    [Fact]
    public void Old_system_addresses_move_to_their_pages()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly, typeof(DotFoundry.Runtime.Platform.ExtensionPackageList).Assembly, typeof(DotFoundry.Security.Platform.PlatformUserList).Assembly);
        Assert.Equal("extensions", PageRoutes.MovedTo(model, "/system/extensions"));
        Assert.Equal("users", PageRoutes.MovedTo(model, "system/users"));
        Assert.Equal("environments", PageRoutes.MovedTo(model, "/admin"));
        Assert.Equal("permission-sets", PageRoutes.MovedTo(model, "/system/permission-sets"));
        Assert.Null(PageRoutes.MovedTo(model, "/customers"));
        Assert.Null(PageRoutes.MovedTo(model, null));
        // «Permission sets» es la lista y también la subpágina de un rol: la dirección es la de la lista.
        Assert.Equal(typeof(DotFoundry.Security.Platform.PlatformPermissionSetList), PageRoutes.Resolve(model, "/permission-sets")!.Page.ClrType);
    }

    private sealed class NoDatabase : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => throw new InvalidOperationException("A virtual table does not use the database.");
    }
}
