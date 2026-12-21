using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Northwind.Projects;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Dialogs;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Dialogs;
using DotFoundry.Tables;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Northwind Projects installed alone: its "Copy tasks from…" lookup and its "Project details" modal card.</summary>
public sealed class ProjectsLookupEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension<Project>();
}

/// <summary>An extension compiled in the test with tooltips, an about text, lookups and modal cards, and their errors.</summary>
public sealed class LookupsTestEnvironment : DotFoundryTestEnvironment
{
    public const string Source = """
        [Table("ticket")] public class Ticket : TableEntity
        {
            [Key, MaxLength(20)] public string No { get; set; } = "";
            [MaxLength(60), ToolTip("What went wrong, in a few words.")] public string Title { get; set; } = "";
            public bool Closed { get; set; }
            [MaxLength(20)] public string MergedInto { get; set; } = "";
        }

        [Page(AboutText = "Tickets reported by customers.")] public class TicketCard : CardPage<Ticket>
        {
            protected override void Build(CardBuilder<Ticket> card) => card.Group("General", g =>
            {
                g.Field(t => t.No); g.Field(t => t.Title).ToolTip("Shown to the customer."); g.Field(t => t.Closed); g.Field(t => t.MergedInto);
            });

            [PageAction("Merge")]
            public async System.Threading.Tasks.Task Merge(Ticket ticket, ActionContext<Ticket> context)
            {
                var target = await context.LookupAsync<TicketList, Ticket>(new System.Collections.Generic.Dictionary<string, string> { ["Closed"] = "No", ["No"] = "<>" + ticket.No });
                if (target is null) return;
                ticket.MergedInto = target.No;
                ticket.Closed = true;
                target.Title += " (merged)";
            }

            [PageAction("Close several")]
            public async System.Threading.Tasks.Task CloseSeveral(ActionContext<Ticket> context)
            {
                var picked = await context.LookupManyAsync<Ticket>();
                foreach (var ticket in picked) ticket.Closed = true;
                context.Message(string.Join(",", System.Linq.Enumerable.Select(picked, t => t.No)));
            }

            [PageAction("Bad filter")]
            public System.Threading.Tasks.Task BadFilter(ActionContext<Ticket> context)
                => context.LookupAsync<Ticket>(new System.Collections.Generic.Dictionary<string, string> { ["Nope"] = "x" });

            [PageAction("Review")]
            public async System.Threading.Tasks.Task Review(Ticket ticket, ActionContext<Ticket> context)
            {
                if (await context.RunModalAsync<TicketCard, Ticket>(ticket)) context.Message(ticket.Title);
            }

            [PageAction("Review unsaved")]
            public System.Threading.Tasks.Task ReviewUnsaved(Ticket ticket, ActionContext<Ticket> context)
            {
                ticket.Title = "Changed";
                return context.RunModalAsync<TicketCard, Ticket>(ticket);
            }
        }

        [Page] public class TicketList : ListPage<Ticket>
        {
            protected override void Build(ListBuilder<Ticket> list)
            {
                list.Column(t => t.No); list.Column(t => t.Title); list.Column(t => t.Closed).ToolTip("Closed tickets are kept for a year.");
            }
        }

        [Page, ApiPage(Publisher = "kit", Group = "support", EntityName = "ticket", EntitySetName = "tickets")]
        public class TicketApi : ApiPage<Ticket>
        {
            protected override void Build(ApiBuilder<Ticket> api) { api.Field(t => t.No); api.Field(t => t.Title); }
        }

        [DotFoundry.Security.PermissionSet("CARD-ONLY", "Card only")]
        public class CardOnly : DotFoundry.Security.PermissionSetDefinition
        {
            protected override void Build(DotFoundry.Security.PermissionSetBuilder p) => p.Table<Ticket>(DotFoundry.Security.TablePermission.All).Page<TicketCard>();
        }
        """;

    public static readonly System.Reflection.Assembly Assembly = DynamicAssembly.Compile("kit.lookups", Source, "Kit.Lookups");

    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension(Assembly);
}

/// <summary>
/// Field tooltips and page about texts (compiled, overridden by a page, translatable and published in <c>$metadata</c>),
/// and lookups and modal cards from code: picking, cancelling, the caller's unit of work, reloading and <c>DF0581</c>–<c>DF0584</c>.
/// </summary>
public class FieldHelpAndLookupTests(ProjectsLookupEnvironment projects, LookupsTestEnvironment env)
    : IClassFixture<ProjectsLookupEnvironment>, IClassFixture<LookupsTestEnvironment>
{
    [Fact]
    public void Tooltips_and_about_texts_are_compiled_and_a_page_can_override_a_tooltip()
    {
        var model = MetadataCompiler.Compile(LookupsTestEnvironment.Assembly);
        var ticket = model.Tables.Single(t => t.Name == "ticket");
        Assert.Equal("What went wrong, in a few words.", ticket.Fields.Single(f => f.Key == "Title").ToolTip);
        Assert.Null(ticket.Fields.Single(f => f.Key == "No").ToolTip);

        var card = model.Pages.Single(p => p.ClrType.Name == "TicketCard");
        Assert.Equal("Tickets reported by customers.", card.AboutText);
        Assert.Equal("Shown to the customer.", card.Layout.Groups.Single().Fields.Single(f => f.Property.Name == "Title").ToolTip);
        var list = model.Pages.Single(p => p.ClrType.Name == "TicketList");
        Assert.Null(list.AboutText);
        Assert.Equal("Closed tickets are kept for a year.", list.Layout.Columns.Single(c => c.Property.Name == "Closed").ToolTip);

        var texts = TranslatableTexts.Of(model, LookupsTestEnvironment.Assembly).ToList();
        Assert.Contains("What went wrong, in a few words.", texts);
        Assert.Contains("Shown to the customer.", texts);
        Assert.Contains("Closed tickets are kept for a year.", texts);
        Assert.Contains("Tickets reported by customers.", texts);
    }

    [Fact]
    public void The_api_metadata_describes_the_fields_with_their_tooltips()
    {
        var csdl = ApiModel.For(MetadataCompiler.Compile(LookupsTestEnvironment.Assembly), "kit", "support", "v1.0")!.Csdl();
        Assert.Contains("What went wrong, in a few words.", csdl);
        Assert.Contains("Org.OData.Core.V1.Description", csdl);
    }

    [Fact]
    public void The_samples_tooltips_and_about_text_reach_the_metadata()
    {
        var model = MetadataCompiler.Compile(typeof(Project).Assembly);
        Assert.StartsWith("The hours agreed with the client", model.Table(typeof(Project)).Fields.Single(f => f.Key == nameof(Project.BudgetHours)).ToolTip);
        Assert.StartsWith("A project with its plan", model.Pages.Single(p => p.ClrType == typeof(ProjectCard)).AboutText);
    }

    [Fact]
    public async Task Copy_tasks_from_picks_a_project_in_a_dialog_and_copies_its_tasks()
    {
        projects.SkipIfUnavailable();
        await using var session = projects.Admin;
        var source = await session.InsertAsync(new Project { Code = "LK-SRC", Name = "Source" });
        var target = await session.InsertAsync(new Project { Code = "LK-DST", Name = "Target" });
        await session.InsertAsync(new ProjectTask { ProjectCode = "LK-SRC", Title = "Design", EstimateHours = 8 });
        await session.InsertAsync(new ProjectTask { ProjectCode = "LK-SRC", Title = "Build", EstimateHours = 16 });
        var card = await session.OpenCardAsync<ProjectCard>(target);

        // Without a user in front (like the API) the question fails and says what it was.
        var noUser = await Assert.ThrowsAnyAsync<Exception>(() => card.InvokeAsync(nameof(ProjectCard.CopyTasks)));
        Assert.Contains(DialogErrors.NoUser, noUser.Message);
        Assert.Contains("Select project", noUser.Message);

        session.Answer([null]);
        Assert.Empty((await card.InvokeAsync(nameof(ProjectCard.CopyTasks))).Messages);
        Assert.Empty(await session.ListAsync<ProjectTask>(t => t.ProjectCode == "LK-DST"));

        session.Answer(source);
        var copied = await card.InvokeAsync(nameof(ProjectCard.CopyTasks));
        Assert.Equal("2 tasks copied from Source.", Assert.Single(copied.Messages));
        Assert.Equal(["Build", "Design"], (await session.ListAsync<ProjectTask>(t => t.ProjectCode == "LK-DST")).Select(t => t.Title).Order());
        Assert.Equal(16, (await session.FindAsync<ProjectTask>(t => t.ProjectCode == "LK-DST" && t.Title == "Build"))!.EstimateHours);
    }

    [Fact]
    public async Task Project_details_opens_the_project_card_modally_and_reports_only_on_ok()
    {
        projects.SkipIfUnavailable();
        await using var session = projects.Admin;
        await session.InsertAsync(new Project { Code = "LK-MOD", Name = "Modal" });
        var task = await session.InsertAsync(new ProjectTask { ProjectCode = "LK-MOD", Title = "Check" });
        var card = await session.OpenCardAsync<TaskCard>(task);

        session.Answer(false, true);
        Assert.Empty((await card.InvokeAsync(nameof(TaskCard.ProjectDetails))).Messages);
        Assert.Equal("Project Modal saved.", Assert.Single((await card.InvokeAsync(nameof(TaskCard.ProjectDetails))).Messages));
        Assert.Equal(["Project Card", "Project Card"], session.Asked.TakeLast(2));
    }

    [Fact]
    public async Task A_lookup_reads_the_picked_row_in_the_action_and_its_changes_are_saved()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        await Insert(session, "LM-1", "Printer down");
        var other = await Insert(session, "LM-2", "No paper");
        var card = await OpenCard(session, "TicketCard", (await Find(session, "LM-1")).SystemId);

        session.Answer(other);
        await (Task)card.InvokeAsync("Merge", null, null, CancellationToken.None);
        var merged = await Find(session, "LM-1");
        Assert.Equal("LM-2", Get(merged, "MergedInto"));
        Assert.True((bool)Get(merged, "Closed")!);
        Assert.Equal("No paper (merged)", Get(await Find(session, "LM-2"), "Title"));
    }

    [Fact]
    public async Task LookupMany_uses_the_tables_list_and_returns_every_picked_row()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var first = await Insert(session, "LN-1", "One");
        var second = await Insert(session, "LN-2", "Two");
        await Insert(session, "LN-3", "Three");
        var card = await OpenCard(session, "TicketCard", first.SystemId);

        session.Answer(new List<TableEntity> { first, second });
        TestActionResult closed = await card.InvokeAsync("CloseSeveral", null, null, CancellationToken.None);
        Assert.Equal("LN-1,LN-2", Assert.Single(closed.Messages));
        Assert.True((bool)Get(await Find(session, "LN-1"), "Closed")!);
        Assert.True((bool)Get(await Find(session, "LN-2"), "Closed")!);
        Assert.False((bool)Get(await Find(session, "LN-3"), "Closed")!);
    }

    [Fact]
    public async Task A_filter_on_an_unknown_field_an_unsaved_record_and_a_list_the_user_cannot_open_are_refused()
    {
        env.SkipIfUnavailable();
        await using (var admin = env.Admin)
            await Insert(admin, "LE-1", "Errors");
        await using var session = env.Admin;
        var id = (await Find(session, "LE-1")).SystemId;
        var card = await OpenCard(session, "TicketCard", id);
        session.Answer(true, true);
        var unknown = await Assert.ThrowsAnyAsync<Exception>(() => (Task)card.InvokeAsync("BadFilter", null, null, CancellationToken.None));
        Assert.Contains(DialogErrors.UnknownLookupField, unknown.Message);
        var unsaved = await Assert.ThrowsAnyAsync<Exception>(() => (Task)card.InvokeAsync("ReviewUnsaved", null, null, CancellationToken.None));
        Assert.Contains(DialogErrors.UnsavedModalRecord, unsaved.Message);
        // Nothing was asked: both were refused before the dialog.
        Assert.Empty(session.Asked);

        await using var cardOnly = env.Session("CARD", null, "CARD-ONLY");
        var limited = await OpenCard(cardOnly, "TicketCard", id);
        cardOnly.Answer([null]);
        var denied = await Assert.ThrowsAnyAsync<Exception>(() => (Task)limited.InvokeAsync("Merge", null, null, CancellationToken.None));
        Assert.Contains(DialogErrors.DialogPageDenied, denied.Message);
    }

    [Fact]
    public async Task What_the_user_saves_on_the_modal_card_is_reloaded_into_the_callers_record()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var ticket = await Insert(session, "LR-1", "Before");
        var card = await OpenCard(session, "TicketCard", ticket.SystemId);
        var table = env.Model.FindTable(ticket.GetType())!;
        var factory = session.Services.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        session.Services.GetRequiredService<DialogPresenter>().Attach(new EditingSurface(async id =>
        {
            // The card in the dialog saves in its own unit of work while the action waits.
            await using var db = await factory.CreateDbContextAsync();
            var row = await db.Query(table).FirstAsync(r => r.SystemId == id);
            row.GetType().GetProperty("Title")!.SetValue(row, "Edited in the dialog");
            await db.SaveChangesAsync();
        }));

        TestActionResult result = await card.InvokeAsync("Review", null, null, CancellationToken.None);
        Assert.Equal("Edited in the dialog", Assert.Single(result.Messages));
    }

    private sealed class EditingSurface(Func<Guid, Task> edit) : IDialogSurface
    {
        public Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>?> PickAsync(PageMetadata page, IReadOnlyList<ListFilter> filters, bool many, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>?> PickTemporaryAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, bool many, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void ShowProgress(ProgressDialog progress) => throw new NotSupportedException();

        public async Task<bool> RunModalAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken)
        {
            await edit(systemId);
            return true;
        }
    }

    private static async Task<TableEntity> Insert(TestSession session, string no, string title)
    {
        var ticket = (TableEntity)Activator.CreateInstance(LookupsTestEnvironment.Assembly.GetType("Ticket")!)!;
        ticket.GetType().GetProperty("No")!.SetValue(ticket, no);
        ticket.GetType().GetProperty("Title")!.SetValue(ticket, title);
        var table = session.Environment.Model.FindTable(ticket.GetType())!;
        return (TableEntity)(await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().SaveAsync(table, ticket, null)).Entity;
    }

    private static async Task<TableEntity> Find(TestSession session, string no)
    {
        var table = session.Environment.Model.FindTable(LookupsTestEnvironment.Assembly.GetType("Ticket")!)!;
        var page = await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().ListAsync(table,
            new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, no)], Take = 1 }, count: false);
        return Assert.Single(page.Items);
    }

    private static object? Get(object row, string property) => row.GetType().GetProperty(property)!.GetValue(row);

    private static async Task<dynamic> OpenCard(TestSession session, string page, Guid id)
    {
        var method = typeof(TestSession).GetMethods().Single(m => m.Name == nameof(TestSession.OpenCardAsync) && m.IsGenericMethodDefinition
            && m.GetParameters() is [{ ParameterType: var first }, _] && first == typeof(Guid));
        var task = (Task)method.MakeGenericMethod(LookupsTestEnvironment.Assembly.GetType(page)!).Invoke(session, [id, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
}
