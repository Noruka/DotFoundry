using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Pages;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Páginas dinámicas (puntos 13 y 15 del plan SaaS): Visible y Editable por fila en campos, grupos, subpáginas y la página,
/// Enabled y Visible de las acciones, y variables de página calculadas por fila (<c>IAfterGetRecord</c>).
/// </summary>
public class PageDynamicsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        public enum InvoiceStatus { Draft, Posted }

        [Table("invoice")] public class Invoice : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Field("status")] public InvoiceStatus Status { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
            [MaxLength(50), Field("note")] public string? Note { get; set; }
            [Field("due")] public DateOnly? Due { get; set; }
        }

        [Table("payment")] public class Payment : TableEntity
        {
            [Key, Field("id"), AutoIncrement] public int Id { get; set; }
            [MaxLength(20), Field("invoice_no")] public string InvoiceNo { get; set; } = "";
            [Field("amount")] public decimal Amount { get; set; }
        }

        [Page] public class InvoiceList : ListPage<Invoice>, IAfterGetRecord<Invoice>, IAfterGetRecords<Invoice>
        {
            private System.Collections.Generic.Dictionary<string, decimal> _paid = new();

            [PageVariable, Caption("Days Left")] public int? DaysLeft { get; set; }
            [PageVariable] public decimal Pending { get; set; }
            [PageVariable] public int Seen { get; set; }

            // Una consulta para todo el tramo.
            public System.Threading.Tasks.Task OnAfterGetRecordsAsync(System.Collections.Generic.IReadOnlyList<Invoice> records, RecordContext context)
            {
                var numbers = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(records, r => r.No));
                foreach (var payment in System.Linq.Enumerable.ToList(System.Linq.Queryable.Where(context.Data.Query<Payment>(), p => numbers.Contains(p.InvoiceNo))))
                    _paid[payment.InvoiceNo] = (_paid.TryGetValue(payment.InvoiceNo, out var sum) ? sum : 0) + payment.Amount;
                return System.Threading.Tasks.Task.CompletedTask;
            }

            public System.Threading.Tasks.Task OnAfterGetRecordAsync(Invoice invoice, RecordContext context)
            {
                DaysLeft = invoice.Due is { } due ? due.DayNumber - context.Today.DayNumber : null;
                Pending = invoice.Amount - (_paid.TryGetValue(invoice.No, out var paid) ? paid : 0);
                Seen++;   // vuelve a 0 antes de cada fila
                return System.Threading.Tasks.Task.CompletedTask;
            }

            protected override void Build(ListBuilder<Invoice> list)
            {
                list.Column(i => i.No);
                list.Column(i => i.Amount).Editable((Invoice i) => i.Status == InvoiceStatus.Draft);
                list.Variable(() => DaysLeft);
                list.Variable(() => Pending).Format("N2");
                list.Variable(() => Seen);
            }

            public bool IsDraft(Invoice invoice) => invoice.Status == InvoiceStatus.Draft;
            public bool HasAmount(Invoice invoice) => invoice.Amount > 0;

            [PageAction("Post", Enabled = nameof(IsDraft), Visible = nameof(HasAmount))]
            public void Post(Invoice invoice) => invoice.Status = InvoiceStatus.Posted;
        }

        [Page] public class InvoiceCard : CardPage<Invoice>
        {
            protected override void Build(CardBuilder<Invoice> card)
            {
                card.Editable(i => i.Status == InvoiceStatus.Draft, "This invoice is posted.");
                card.Group("General", g =>
                {
                    g.Field(i => i.No);
                    g.Field(i => i.Note).Visible((Invoice i) => i.Status == InvoiceStatus.Posted);
                });
                card.Group("Posting", g => { g.Field(i => i.Status); g.Visible(i => i.Amount > 0); });
            }
        }
        """;

    [Fact]
    public void Accepts_a_page_level_boolean_on_an_action()
    {
        // Un 'bool M()' sin fila sirve en una acción de página: el botón se oculta o apaga con un booleano de la clase.
        const string source = """
            [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
            [Page] public class AList : ListPage<A>
            {
                public bool Locked() => false;
                public bool Ready() => true;
                [PageAction("Go", Visible = nameof(Ready), Enabled = nameof(Locked))] public void Go() { }
                protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); }
            }
            """;
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.dynpage", source));
        var action = model.Pages.Single(p => p.ClrType.Name == "AList").FindAction("Go")!;
        Assert.Equal("Ready", action.VisibleWhen!.Name);
        Assert.Empty(action.VisibleWhen.GetParameters());
        Assert.Equal("Locked", action.EnabledWhen!.Name);
    }

    [Fact]
    public void Compiles_variables_and_row_conditions()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.dyn", Source));
        var list = model.Pages.Single(p => p.ClrType.Name == "InvoiceList");
        Assert.True(list.HandlesRecords);
        Assert.Equal(["DaysLeft", "Pending", "Seen"], list.Variables.Select(v => v.Key));
        var daysLeft = list.Field(list.Layout.Columns[2].Property);
        Assert.True(daysLeft.IsVariable);
        Assert.Equal("Days Left", daysLeft.Caption);
        Assert.True(list.Layout.Columns[2].ReadOnly);
        var post = list.FindAction("Post")!;
        Assert.Equal("IsDraft", post.EnabledWhen!.Name);
        Assert.Equal("HasAmount", post.VisibleWhen!.Name);

        var card = model.Pages.Single(p => p.ClrType.Name == "InvoiceCard");
        Assert.True(card.HasEditableRules);
        Assert.Equal("This invoice is posted.", card.Layout.ReadOnlyMessage);
        Assert.NotNull(card.Layout.Groups[1].VisibleWhen);
        Assert.NotNull(card.Layout.Groups[0].Fields[1].VisibleWhen);
    }

    [Theory]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>
        {
            [PageVariable] public int X { get; set; }
            protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); list.Variable(() => X); }
        }
        """, "DF0084", "does not calculate them")]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>, IAfterGetRecord<A>
        {
            public int X { get; set; }
            public System.Threading.Tasks.Task OnAfterGetRecordAsync(A a, RecordContext c) => System.Threading.Tasks.Task.CompletedTask;
            protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); list.Variable(() => X); }
        }
        """, "DF0084", "not a [PageVariable]")]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>, IAfterGetRecord<A>
        {
            [PageVariable] public int No { get; set; }
            public System.Threading.Tasks.Task OnAfterGetRecordAsync(A a, RecordContext c) => System.Threading.Tasks.Task.CompletedTask;
            protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); }
        }
        """, "DF0084", "name of a field")]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>
        {
            public string Can(A a) => "";
            [PageAction("Go", Enabled = nameof(Can))] public void Go(A a) { }
            protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); }
        }
        """, "DF0083", "bool Can(A record)")]
    [InlineData("""
        [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        [Page] public class AList : ListPage<A>
        {
            public bool Can(A a) => true;
            [PageAction("Go", Visible = nameof(Can))] public void Go() { }
            protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); }
        }
        """, "DF0083", "does not act on a row")]
    public void Rejects_bad_variables_and_conditions(string source, string code, string message)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.dynbad", source)));
        Assert.Contains(error.Errors, e => e.Code == code && e.Message.Contains(message));
    }

    [Fact]
    public async Task Variables_are_calculated_per_row_editable_rules_are_enforced_and_disabled_actions_do_not_run()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.dyndb", Source));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var factory = new Factory(pg, model);
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 9, 0, 0, TimeSpan.Zero));
        var tables = new TableService(factory, time);
        var invoice = model.Tables.Single(t => t.Name == "invoice");
        var payment = model.Tables.Single(t => t.Name == "payment");
        var list = model.Pages.Single(p => p.ClrType.Name == "InvoiceList");
        var card = model.Pages.Single(p => p.ClrType.Name == "InvoiceCard");

        await tables.SaveAsync(invoice, Row(invoice, ("No", "I1"), ("Amount", 100m), ("Due", new DateOnly(2026, 10, 20))), null);
        await tables.SaveAsync(invoice, Row(invoice, ("No", "I2"), ("Amount", 50m), ("Status", Enum.Parse(invoice.Field("Status").ClrType, "Posted"))), null);
        await tables.SaveAsync(payment, Row(payment, ("InvoiceNo", "I1"), ("Amount", 30m)), null);
        await tables.SaveAsync(payment, Row(payment, ("InvoiceNo", "I1"), ("Amount", 20m)), null);

        // Variables: una pasada con el tramo (pagos) y otra por fila, cada fila desde los valores iniciales.
        var rows = (await tables.ListAsync(invoice, new ListQuery { Sort = [new ListSort("No")] })).Items;
        await new PageRecordsRunner(factory, new DevelopmentUser(), time).ApplyAsync(list, rows);
        Assert.Equal([5, null], rows.Select(r => list.Variables[0].GetValue(r)));
        Assert.Equal([50m, 50m], rows.Select(r => list.Variables[1].GetValue(r)));
        Assert.Equal([1, 1], rows.Select(r => list.Variables[2].GetValue(r)));
        Assert.Equal(50m, TableQuery.Accessor(invoice, list.Variables[1]).Compile()(rows[0]));

        // Editable de la página: una factura registrada no se cambia por la página, ni con un borrador forzado.
        var posted = (await tables.FindAsync(invoice, rows[1].SystemId))!;
        invoice.Field("Note").SetValue(posted.Entity, "changed");
        var refused = await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(card, posted.Entity, posted.Version));
        Assert.Equal("This invoice is posted.", refused.Message);
        // Editable de un campo: el importe de la factura registrada desde la lista.
        var fromList = (await tables.FindAsync(invoice, rows[1].SystemId))!;
        invoice.Field("Amount").SetValue(fromList.Entity, 75m);
        var field = await Assert.ThrowsAsync<FieldValidationException>(() => tables.SaveAsync(list, fromList.Entity, fromList.Version));
        Assert.Equal("Amount", field.FieldName);
        // La tabla sí deja (las reglas son de la página), y un borrador en estado borrador se guarda por la página.
        var draft = (await tables.FindAsync(invoice, rows[0].SystemId))!;
        invoice.Field("Amount").SetValue(draft.Entity, 120m);
        await tables.SaveAsync(list, draft.Entity, draft.Version);

        // Enabled/Visible de la acción: evaluados para la fila y comprobados también al ejecutar.
        var runner = new PageActionRunner(factory, new DevelopmentUser(), new AllowAllActions(), time);
        var post = list.FindAction("Post")!;
        Assert.Equal((true, true), runner.Availability(post, rows[0]));
        Assert.Equal((true, false), runner.Availability(post, rows[1]));
        await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(list, post, ActionTarget.Record(invoice, rows[1].SystemId)));
        await runner.RunAsync(list, post, ActionTarget.Record(invoice, rows[0].SystemId));
        Assert.Equal("Posted", invoice.Field("Status").GetValue((await tables.FindAsync(invoice, rows[0].SystemId))!.Entity)!.ToString());
    }

    private static TableEntity Row(TableMetadata table, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(table);
        foreach (var (property, value) in values)
            table.Field(property).SetValue(entity, value);
        return entity;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
