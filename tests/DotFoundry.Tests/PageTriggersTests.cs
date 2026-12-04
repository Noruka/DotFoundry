using DotFoundry.Dialogs;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Una extensión compilada en la prueba con triggers de página, estado, condiciones por método, AssistEdit y preguntas.</summary>
public sealed class TriggersTestEnvironment : DotFoundryTestEnvironment
{
    public const string Source = """
        [Table("ticket")] public class Ticket : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(60), Field("title")] public string Title { get; set; } = "";
            [MaxLength(20), Field("owner")] public string Owner { get; set; } = "";
            [MaxLength(20), Field("queue")] public string Queue { get; set; } = "";
            [Field("secret")] public int Secret { get; set; }
            [Field("closed")] public bool Closed { get; set; }
        }

        [Table("ticket_note")] public class TicketNote : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
        }

        [Page] public class TicketCard : CardPage<Ticket>, IOnOpenPage, IOnNewRecord<Ticket>, IOnQueryClosePage<Ticket>
        {
            [PageState] public bool Advanced { get; set; }

            public System.Threading.Tasks.Task OnOpenPageAsync(OpenPageContext context) { Advanced = true; return System.Threading.Tasks.Task.CompletedTask; }

            public async System.Threading.Tasks.Task OnNewRecordAsync(Ticket record, Ticket? previous, PageContext context)
            {
                record.Owner = context.User.UserCode;
                record.Queue = "SUPPORT";
                // Lo que escribe en la base se revierte.
                context.Data.Add(new TicketNote { No = "FROM-NEW" });
                await context.Data.SaveChangesAsync();
            }

            public async System.Threading.Tasks.Task<bool> OnQueryClosePageAsync(Ticket? record, PageContext context)
                => record is not { Title: "" } || await context.ConfirmAsync("Leave the ticket without a title?", false);

            public bool ShowSecret() => Advanced;

            public async System.Threading.Tasks.Task PickQueue(Ticket ticket, PageContext context)
            {
                if (await context.StrMenuAsync(new[] { "SUPPORT", "SALES" }, 0, "Choose the queue") is { } chosen)
                    ticket.Queue = new[] { "SUPPORT", "SALES" }[chosen];
            }

            [PageAction("Simple view")] public void SimpleView() => Advanced = false;

            [PageAction("Close")]
            public async System.Threading.Tasks.Task Close(Ticket ticket, ActionContext<Ticket> context)
            {
                if (!await context.ConfirmAsync($"Close {ticket.No}?")) return;
                ticket.Closed = true;
            }

            [PageAction("Close late")]
            public async System.Threading.Tasks.Task CloseLate(Ticket ticket, ActionContext<Ticket> context)
            {
                ticket.Closed = true;
                await context.Data.SaveChangesAsync();
                await context.ConfirmAsync("Too late?");
            }

            protected override void Build(CardBuilder<Ticket> card)
            {
                card.Group("General", g =>
                {
                    g.Field(t => t.No); g.Field(t => t.Title); g.Field(t => t.Owner);
                    g.Field(t => t.Queue).AssistEdit(nameof(PickQueue));
                    g.Field(t => t.Secret).Visible(nameof(ShowSecret));
                    g.Field(t => t.Closed);
                });
            }
        }

        [Page] public class MyTickets : ListPage<Ticket>, IOnOpenPage
        {
            public System.Threading.Tasks.Task OnOpenPageAsync(OpenPageContext context)
            {
                context.SetFilter<Ticket>(t => t.Owner, context.User.UserCode);
                context.SetDefaultFilter<Ticket>(t => t.Closed, "No");
                return System.Threading.Tasks.Task.CompletedTask;
            }

            protected override void Build(ListBuilder<Ticket> list) { list.Column(t => t.No); list.Column(t => t.Owner); list.Column(t => t.Closed); }
        }

        [Page] public class ForbiddenTickets : ListPage<Ticket>, IOnOpenPage
        {
            public System.Threading.Tasks.Task OnOpenPageAsync(OpenPageContext context) => throw new PlatformException("Only on Mondays.");
            protected override void Build(ListBuilder<Ticket> list) { list.Column(t => t.No); }
        }

        [Page] public class TicketList : ListPage<Ticket>
        {
            protected override void Build(ListBuilder<Ticket> list) { list.Column(t => t.No); list.Column(t => t.Closed); }
        }

        [Page] public class TicketNotes : ListPage<TicketNote>
        {
            protected override void Build(ListBuilder<TicketNote> list) { list.Column(n => n.No); }
        }
        """;

    public static readonly System.Reflection.Assembly Assembly = DynamicAssembly.Compile("kit.triggers", Source, "Kit.Triggers");

    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension(Assembly);
}

/// <summary>
/// Diálogos y triggers de página (03/12/2026, puntos 3.2 y 4.4 del repaso): <c>IOnOpenPage</c> con filtros y negándose,
/// <c>IOnNewRecord</c> que rellena y se revierte, <c>IOnQueryClosePage</c> que pregunta, <c>AssistEdit</c> con un menú,
/// <c>[PageState]</c> con una condición por método, preguntas en una acción (sí, no, sin usuario y después de escribir) y
/// los errores del compilador <c>DF0200</c>–<c>DF0203</c>.
/// </summary>
public class PageTriggersTests(TriggersTestEnvironment env) : IClassFixture<TriggersTestEnvironment>
{
    private static TableEntity NewTicket(string no, string title = "Broken", string owner = "")
    {
        var ticket = (TableEntity)Activator.CreateInstance(TriggersTestEnvironment.Assembly.GetType("Ticket")!)!;
        Set(ticket, "No", no);
        Set(ticket, "Title", title);
        Set(ticket, "Owner", owner);
        return ticket;
    }

    private static void Set(object row, string property, object? value) => row.GetType().GetProperty(property)!.SetValue(row, value);
    private static object? Get(object row, string property) => row.GetType().GetProperty(property)!.GetValue(row);

    [Fact]
    public async Task A_new_card_is_filled_by_OnNewRecord_and_its_writes_are_rolled_back()
    {
        await using var session = env.Admin;
        dynamic card = await OpenNew(session, "TicketCard");
        TableEntity record = card.Record;
        Assert.Equal("SUPPORT", Get(record, "Queue"));
        Assert.Equal(session.User.UserCode, Get(record, "Owner"));
        Assert.Empty(await Rows(session, "TicketNotes"));
    }

    [Fact]
    public async Task OnOpenPage_sets_hidden_and_default_filters_or_refuses_to_open()
    {
        await using var session = env.Admin;
        await Insert(session, NewTicket("TF-MINE", owner: session.User.UserCode!));
        await Insert(session, NewTicket("TF-OTHER", owner: "SOMEONE"));
        var closed = NewTicket("TF-CLOSED", owner: session.User.UserCode!);
        Set(closed, "Closed", true);
        await Insert(session, closed);

        var mine = (await Rows(session, "MyTickets")).Select(r => (string)Get(r, "No")!).Where(n => n.StartsWith("TF-")).ToList();
        Assert.Equal(["TF-MINE"], mine);
        // Otro filtro visible sustituye al de por defecto; el oculto sigue.
        var all = (await Rows(session, "MyTickets", "Closed=Yes")).Select(r => (string)Get(r, "No")!).Where(n => n.StartsWith("TF-")).ToList();
        Assert.Equal(["TF-CLOSED"], all);

        var refused = await Assert.ThrowsAsync<PlatformException>(() => Rows(session, "ForbiddenTickets"));
        Assert.Equal("Only on Mondays.", refused.Message);
    }

    [Fact]
    public async Task Page_state_drives_a_condition_by_method_and_survives_between_instances()
    {
        await using var session = env.Admin;
        var ticket = await Insert(session, NewTicket("TS-1"));
        dynamic card = await OpenCard(session, "TicketCard", ticket.SystemId);
        // OnOpenPage pone Advanced = true; la condición, en otra instancia de la página, lo ve.
        Assert.True(((TestField)card.Field("Secret")).IsVisible);
        await (Task)card.InvokeAsync("SimpleView", null, null, CancellationToken.None);
        await (Task)card.ReloadAsync(CancellationToken.None);
        Assert.False(((TestField)card.Field("Secret")).IsVisible);
        // Abrir la página otra vez vuelve a empezar el estado.
        card = await OpenCard(session, "TicketCard", ticket.SystemId);
        Assert.True(((TestField)card.Field("Secret")).IsVisible);
    }

    [Fact]
    public async Task AssistEdit_asks_with_a_menu_and_leaves_the_value_pending()
    {
        await using var session = env.Admin;
        var ticket = await Insert(session, NewTicket("TA-1"));
        dynamic card = await OpenCard(session, "TicketCard", ticket.SystemId);
        session.Answer("SALES");
        await (Task)card.AssistEditAsync("Queue", CancellationToken.None);
        Assert.Equal("SALES", Get((TableEntity)card.Record, "Queue"));
        Assert.Contains("Choose the queue", session.Asked);
        await (Task)card.CloseAsync(CancellationToken.None);
        Assert.Equal("SALES", Get(Assert.Single(await Rows(session, "TicketList", "No=TA-1")), "Queue"));

        // Cancelar el menú deja el valor como estaba.
        session.Answer([null]);
        await (Task)card.AssistEditAsync("Queue", CancellationToken.None);
        Assert.Equal("SALES", Get((TableEntity)card.Record, "Queue"));
    }

    [Fact]
    public async Task An_action_asks_and_follows_the_answer()
    {
        await using var session = env.Admin;
        var ticket = await Insert(session, NewTicket("TQ-1"));
        dynamic card = await OpenCard(session, "TicketCard", ticket.SystemId);

        // Sin usuario delante (como la API): DF0204, con la pregunta.
        var noUser = await Assert.ThrowsAnyAsync<Exception>(() => (Task)card.InvokeAsync("Close", null, null, CancellationToken.None));
        Assert.Contains(DialogErrors.NoUser, noUser.Message);
        Assert.Contains("Close TQ-1?", noUser.Message);

        session.Answer(false);
        await (Task)card.InvokeAsync("Close", null, null, CancellationToken.None);
        Assert.False((bool)Get(Assert.Single(await Rows(session, "TicketList", "No=TQ-1")), "Closed")!);

        session.Answer(true);
        await (Task)card.InvokeAsync("Close", null, null, CancellationToken.None);
        Assert.True((bool)Get(Assert.Single(await Rows(session, "TicketList", "No=TQ-1")), "Closed")!);
    }

    [Fact]
    public async Task Asking_after_writing_in_the_transaction_fails_and_rolls_back()
    {
        await using var session = env.Admin;
        var ticket = await Insert(session, NewTicket("TW-1"));
        dynamic card = await OpenCard(session, "TicketCard", ticket.SystemId);
        session.Answer(true);
        var late = await Assert.ThrowsAnyAsync<Exception>(() => (Task)card.InvokeAsync("CloseLate", null, null, CancellationToken.None));
        Assert.Contains(DialogErrors.AfterWrite, late.Message);
        Assert.False((bool)Get(Assert.Single(await Rows(session, "TicketList", "No=TW-1")), "Closed")!);
    }

    [Fact]
    public async Task OnQueryClosePage_can_keep_the_user_on_the_page()
    {
        await using var session = env.Admin;
        var ticket = await Insert(session, NewTicket("TC-1", title: ""));
        dynamic card = await OpenCard(session, "TicketCard", ticket.SystemId);
        session.Answer(false);
        Assert.False(await (Task<bool>)card.LeaveAsync(CancellationToken.None));
        Assert.Contains("Leave the ticket without a title?", session.Asked);
        session.Answer(true);
        Assert.True(await (Task<bool>)card.LeaveAsync(CancellationToken.None));
        await (Task)card.SetAsync("Title", "Fixed", CancellationToken.None);
        Assert.True(await (Task<bool>)card.LeaveAsync(CancellationToken.None));
    }

    [Fact]
    public void Write_tracking_recognises_writes()
    {
        Assert.True(DotFoundry.Data.WriteTrackingInterceptor.IsWrite("INSERT INTO a VALUES (1)"));
        Assert.True(DotFoundry.Data.WriteTrackingInterceptor.IsWrite("-- dotfoundry\nUPDATE a SET b = 1"));
        Assert.True(DotFoundry.Data.WriteTrackingInterceptor.IsWrite("SELECT 1; DELETE FROM a"));
        Assert.False(DotFoundry.Data.WriteTrackingInterceptor.IsWrite("SELECT updated FROM a"));
        Assert.False(DotFoundry.Data.WriteTrackingInterceptor.IsWrite("-- insert\nSELECT 1"));
    }

    [Theory]
    [InlineData("""
        [Page] public class AList : ListPage<A>, IOnNewRecord<B>
        {
            public System.Threading.Tasks.Task OnNewRecordAsync(B r, B? p, PageContext c) => System.Threading.Tasks.Task.CompletedTask;
            protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); }
        }
        """, "DF0200", "but its table is A")]
    [InlineData("""
        [Page] public class ABox : FactBoxPage<A>, IOnOpenPage
        {
            public System.Threading.Tasks.Task OnOpenPageAsync(OpenPageContext c) => System.Threading.Tasks.Task.CompletedTask;
            protected override void Build(FactBoxBuilder<A> box) { box.Field(a => a.No); }
        }
        """, "DF0200", "only runs on a list")]
    [InlineData("""
        [Page] public class ACard : CardPage<A>
        {
            public void Pick(A a) { }
            protected override void Build(CardBuilder<A> card) { card.Group("G", g => { g.Field(a => a.No); g.Field(a => a.Name).AssistEdit(nameof(Pick)); }); }
        }
        """, "DF0201", "has no method")]
    [InlineData("""
        [Page] public class ACard : CardPage<A>
        {
            public void Pick(A a, PageContext c) { }
            protected override void Build(CardBuilder<A> card) { card.Group("G", g => { g.Field(a => a.No); g.Field(a => a.Name).ReadOnly().AssistEdit(nameof(Pick)); }); }
        }
        """, "DF0201", "read-only")]
    [InlineData("""
        [Page] public class ACard : CardPage<A>
        {
            [PageState] public static bool Mode { get; set; }
            protected override void Build(CardBuilder<A> card) { card.Group("G", g => { g.Field(a => a.No); }); }
        }
        """, "DF0202", "cannot be static")]
    [InlineData("""
        [Page] public class ACard : CardPage<A>
        {
            [PageState] public bool Mode { get; private set; }
            protected override void Build(CardBuilder<A> card) { card.Group("G", g => { g.Field(a => a.No); }); }
        }
        """, "DF0202", "get and set")]
    [InlineData("""
        [Page] public class ACard : CardPage<A>
        {
            public string Show() => "";
            protected override void Build(CardBuilder<A> card) { card.Group("G", g => { g.Field(a => a.No); g.Field(a => a.Name).Visible(nameof(Show)); }); }
        }
        """, "DF0203", "has no method 'bool Show()'")]
    [InlineData("""
        [Page] public class ACard : CardPage<A>
        {
            public bool Can(B b) => true;
            protected override void Build(CardBuilder<A> card) { card.Group("G", g => { g.Field(a => a.No); g.Field(a => a.Name).Editable(nameof(Can)); }); }
        }
        """, "DF0203", "Editable(\"Can\")")]
    public void Rejects_bad_triggers_state_and_conditions(string page, string code, string message)
    {
        var source = """
            [Table("a")] public class A : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; [MaxLength(20), Field("name")] public string Name { get; set; } = ""; }
            [Table("b")] public class B : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
            """ + page;
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.triggersbad", source)));
        Assert.Contains(error.Errors, e => e.Code == code && e.Message.Contains(message));
    }

    [Fact]
    public void Compiles_triggers_state_and_method_conditions()
    {
        var model = MetadataCompiler.Compile(TriggersTestEnvironment.Assembly);
        var card = model.Pages.Single(p => p.ClrType.Name == "TicketCard");
        Assert.True(card.OnOpenPage && card.OnNewRecord && card.OnQueryClosePage);
        Assert.Equal("Advanced", Assert.Single(card.State).Name);
        var fields = card.Layout.Groups.Single().Fields;
        Assert.Equal("PickQueue", fields.Single(f => f.Property.Name == "Queue").AssistEdit!.Method);
        Assert.Equal("ShowSecret", fields.Single(f => f.Property.Name == "Secret").VisibleMethod!.Method);
    }

    private static async Task<TableEntity> Insert(TestSession session, TableEntity ticket)
        => (TableEntity)(await session.Tables().SaveAsync(session.Environment.Model.FindTable(ticket.GetType())!, ticket, null)).Entity;

    private static async Task<IReadOnlyList<TableEntity>> Rows(TestSession session, string page, params string[] filters)
    {
        dynamic list = await Invoke(session, nameof(TestSession.OpenListAsync), page, [filters]);
        return (IReadOnlyList<TableEntity>)list.Rows;
    }

    private static Task<object> OpenCard(TestSession session, string page, Guid id) => Invoke(session, nameof(TestSession.OpenCardAsync), page, [id, CancellationToken.None], typeof(Guid));
    private static Task<object> OpenNew(TestSession session, string page) => Invoke(session, nameof(TestSession.OpenNewAsync), page, [null, CancellationToken.None]);

    private static async Task<object> Invoke(TestSession session, string method, string page, object?[] arguments, Type? first = null)
    {
        var candidates = typeof(TestSession).GetMethods().Where(m => m.Name == method && m.IsGenericMethodDefinition && m.GetParameters().Length == arguments.Length);
        var definition = first is null ? candidates.Single() : candidates.Single(m => m.GetParameters()[0].ParameterType == first);
        var task = (Task)definition.MakeGenericMethod(TriggersTestEnvironment.Assembly.GetType(page)!).Invoke(session, arguments)!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
}

file static class TriggerSessionServices
{
    public static DotFoundry.Runtime.TableService Tables(this TestSession session)
        => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DotFoundry.Runtime.TableService>(session.Services);
}
