using Microsoft.Extensions.DependencyInjection;
using Northwind.Bookings;
using Northwind.Crm;
using Northwind.Projects;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Planning;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Calendario, kanban y Gantt (punto 5): su declaración y validación al compilar (DF0089–DF0091).</summary>
public class PlanningCompilerTests
{
    private const string Thing = """
        public enum Lane { [Style(FieldStyle.Favorable)] Open, Closed }
        [Table("thing")] public class Thing : TableEntity
        {
            [Key, Field("no")] public string No { get; set; } = "";
            [Field("name")] public string Name { get; set; } = "";
            [Field("lane")] public Lane Lane { get; set; }
            [Field("day")] public DateOnly Day { get; set; }
            [Field("until")] public DateOnly? Until { get; set; }
            [Field("at")] public TimeOnly At { get; set; }
            [Field("moment")] public DateTime Moment { get; set; }
            [Field("minutes")] public int Minutes { get; set; }
            [Field("parent")] public string? Parent { get; set; }
            [Field("parent_no")] public int ParentNo { get; set; }
        }
        """;

    private static MetadataModel Compile(string pages) => MetadataCompiler.Compile(DynamicAssembly.Compile("t.planning", Thing + pages));

    private static void AssertError(string code, string pages)
    {
        var error = Assert.Throws<MetadataException>(() => Compile(pages));
        Assert.Contains(error.Errors, e => e.Code == code);
    }

    [Fact]
    public void The_three_pages_compile_with_their_layouts()
    {
        var model = Compile("""
            [Page(UsageCategory.Tasks)] public class Cal : CalendarPage<Thing>
            { protected override void Build(CalendarBuilder<Thing> c) => c.Start(t => t.Day, t => t.At).Duration(t => t.Minutes).Title(t => t.Name).Color(t => t.Lane).View(CalendarView.Month).Hours(6, 20).Slots(15); }
            [Page] public class Board : KanbanPage<Thing>
            { protected override void Build(KanbanBuilder<Thing> k) { k.Column(t => t.Lane).Limit(Lane.Closed, 3).Title(t => t.Name).Order(t => t.Minutes); k.Badge(t => t.Day); } }
            [Page] public class Plan : GanttPage<Thing>
            { protected override void Build(GanttBuilder<Thing> g) => g.Start(t => t.Day).End(t => t.Until).Progress(t => t.Minutes).Parent(t => t.Parent).Title(t => t.Name).Scale(GanttScale.Month); }
            """);
        var calendar = model.Pages.Single(p => p.ClrType.Name == "Cal");
        Assert.Equal(PageKind.Calendar, calendar.Kind);
        Assert.Equal("At", calendar.Layout.Calendar!.StartTime!.Name);
        Assert.Equal((6, 20, 15), (calendar.Layout.Calendar.StartHour, calendar.Layout.Calendar.EndHour, calendar.Layout.Calendar.SlotMinutes));
        Assert.Same(calendar.Layout.Calendar.Common, calendar.Layout.Planning);
        var board = model.Pages.Single(p => p.ClrType.Name == "Board");
        Assert.Equal(PageKind.Kanban, board.Kind);
        Assert.Equal(3, board.Layout.Kanban!.Limits.Single().Value);
        Assert.Equal(FieldControl.Badge, Assert.Single(board.Layout.Kanban.Badges).Control);
        var plan = model.Pages.Single(p => p.ClrType.Name == "Plan");
        Assert.Equal(PageKind.Gantt, plan.Kind);
        // Con Parent, la clave de las tareas es la clave primaria (texto, como el padre).
        Assert.Equal("No", MetadataCompiler.GanttKey(plan.Table, plan.Layout.Gantt!)!.Property.Name);
    }

    [Theory]
    [InlineData("c.Start(t => t.Name).Title(t => t.Name)")]
    [InlineData("c.Start(t => t.Day).End(t => t.Moment).Title(t => t.Name)")]
    [InlineData("c.Start(t => t.Day, t => t.At).End(t => t.Until).Title(t => t.Name)")]
    public void A_calendar_needs_dates_it_can_place(string build)
        => AssertError(MetadataErrorCodes.InvalidCalendar, $$"""
            [Page] public class Cal : CalendarPage<Thing> { protected override void Build(CalendarBuilder<Thing> c) => {{build}}; }
            """);

    [Theory]
    [InlineData("k.Column(t => t.Name).Title(t => t.Name)")]
    [InlineData("k.Column(t => t.Lane).Columns(\"Nope\").Title(t => t.Name)")]
    [InlineData("k.Column(t => t.Lane).Order(t => t.Name).Title(t => t.Name)")]
    public void A_board_needs_columns_it_can_list(string build)
        => AssertError(MetadataErrorCodes.InvalidKanban, $$"""
            [Page] public class Board : KanbanPage<Thing> { protected override void Build(KanbanBuilder<Thing> k) => {{build}}; }
            """);

    [Theory]
    [InlineData("g.Start(t => t.Day).End(t => t.Moment).Title(t => t.Name)")]
    [InlineData("g.Start(t => t.Day).End(t => t.Until).Progress(t => t.Name).Title(t => t.Name)")]
    [InlineData("g.Start(t => t.Day).End(t => t.Until).Parent(t => t.ParentNo).Title(t => t.Name)")]
    public void A_gantt_needs_dates_and_keys_that_match(string build)
        => AssertError(MetadataErrorCodes.InvalidGantt, $$"""
            [Page] public class Plan : GanttPage<Thing> { protected override void Build(GanttBuilder<Thing> g) => {{build}}; }
            """);
}

/// <summary>Calendario, kanban y Gantt sobre las muestras: mover pasa por las mismas validaciones que la ficha.</summary>
public class PlanningRuntimeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static async Task<(ServiceProvider Provider, EnvironmentRuntime Environment)> StartAsync(PostgresFixture pg)
    {
        var provider = PlatformServices.Build(pg, TimeProvider.System, SampleExtensionsCompilerTests.Assemblies);
        var registry = await PlatformServices.StartAsync(provider);
        return (provider, registry.Environments.Single(e => e.Name == "production"));
    }

    /// <summary>Una empresa nueva por prueba: la instalación por empresa la siembra y las pruebas no se pisan.</summary>
    private static async Task<AsyncServiceScope> CompanyAsync(ServiceProvider provider, EnvironmentRuntime environment, string company)
    {
        await using (var admin = PlatformServices.Session(provider, environment, company: null))
            await admin.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync(company, company);
        return PlatformServices.Session(provider, environment, company);
    }

    private static PageMetadata Page<T>(EnvironmentRuntime environment) => environment.Models.Current.FindPage(typeof(T).FullName!)!;

    private static async Task<T> SingleAsync<T>(TableService tables, EnvironmentRuntime environment, string field, object value) where T : TableEntity
        => (T)(await tables.ListAsync(environment.Models.Current.FindTable(typeof(T))!, new ListQuery { Filters = [new ListFilter(field, ListOperator.Equals, value)] })).Items.Single();

    [Fact]
    public async Task Moving_a_booking_saves_it_through_the_availability_check()
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync(pg);
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, environment, "PlanCal");
        var planning = session.ServiceProvider.GetRequiredService<PlanningService>();
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var page = Page<BookingCalendar>(environment);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var data = await planning.CalendarAsync(page, today, today.AddDays(1));
        Assert.Equal(3, data.Items.Count);
        Assert.Contains(data.Resources, r => r.Id == "ROOM-A" && r.Title != "ROOM-A");
        var interview = data.Items.Single(i => ((Booking)i.Entity).CustomerName == "Contoso interview");
        Assert.Equal(new DateTimeOffset(today.ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero), interview.Start);
        Assert.Equal("ROOM-A", interview.Resource);

        // Una hora más tarde, en el mismo recurso: inicio y fin cambian.
        var later = interview.Start.AddHours(1);
        await planning.MoveAsync(page, interview.Entity.SystemId, later, later.AddHours(1), "ROOM-A");
        var moved = await SingleAsync<Booking>(tables, environment, nameof(Booking.SystemId), interview.Entity.SystemId);
        Assert.Equal((new TimeOnly(16, 0), new TimeOnly(17, 0)), (moved.StartTime, moved.EndTime));

        // Encima de la otra reunión de la sala: el suscriptor de disponibilidad lo rechaza y la fila no cambia.
        var review = data.Items.Single(i => ((Booking)i.Entity).CustomerName == "Northwind sprint review");
        await Assert.ThrowsAsync<PlatformException>(() => planning.MoveAsync(page, interview.Entity.SystemId, review.Start, review.End, "ROOM-A"));
        moved = await SingleAsync<Booking>(tables, environment, nameof(Booking.SystemId), interview.Entity.SystemId);
        Assert.Equal(new TimeOnly(16, 0), moved.StartTime);

        // Un hueco da los valores por defecto de la ficha nueva.
        var defaults = PlanningService.NewDefaults(page, later, "ROOM-A");
        Assert.Equal([today, new TimeOnly(16, 0), "ROOM-A"], defaults.Select(d => d.Value));
    }

    [Fact]
    public async Task Dropping_a_card_validates_the_column_respects_limits_and_renumbers()
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync(pg);
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, environment, "PlanBoard");
        var planning = session.ServiceProvider.GetRequiredService<PlanningService>();
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var page = Page<TaskBoard>(environment);

        var columns = await planning.KanbanAsync(page);
        Assert.Equal(["To do", "In progress", "In review", "Done"], columns.Select(c => c.Caption));
        Assert.Equal([2, 1, 0, 1], columns.Select(c => c.Total));
        Assert.Equal(5, columns[2].Limit);
        var todo = columns[0].Cards.Cast<ProjectTask>().ToList();
        Assert.Equal(["Migrate content", "Launch"], todo.Select(t => t.Title));
        Assert.All(todo, t => Assert.NotNull(t.StartDate));

        // Launch espera a dos tareas sin terminar: el suscriptor del estado rechaza la columna.
        var launch = todo[1];
        await Assert.ThrowsAsync<FieldValidationException>(() => planning.MoveCardAsync(page, launch.SystemId, TaskState.InProgress, [launch.SystemId, columns[1].Cards[0].SystemId]));

        // Migrate content no espera a nadie: pasa a «In progress», delante de Build pages, y la columna se renumera.
        var content = todo[0];
        await planning.MoveCardAsync(page, content.SystemId, TaskState.InProgress, [content.SystemId, columns[1].Cards[0].SystemId]);
        columns = await planning.KanbanAsync(page);
        Assert.Equal(["Migrate content", "Build pages"], columns[1].Cards.Cast<ProjectTask>().Select(t => t.Title));
        Assert.Equal([10, 20], columns[1].Cards.Cast<ProjectTask>().Select(t => t.BoardOrder));

        // «In review» admite cinco: con cinco dentro, la sexta no entra.
        var table = environment.Models.Current.FindTable(typeof(ProjectTask))!;
        for (var i = 0; i < 5; i++)
            await tables.SaveAsync(table, new ProjectTask { ProjectCode = "WEB-2026", Title = $"Review {i}", State = TaskState.Review }, null);
        var full = await Assert.ThrowsAsync<PlatformException>(() => planning.MoveCardAsync(page, content.SystemId, TaskState.Review, [content.SystemId]));
        Assert.Contains("full", full.Message);
    }

    [Fact]
    public async Task Moving_a_bar_changes_the_dates_and_dependencies_go_to_their_table()
    {
        pg.SkipIfUnavailable();
        var (provider, environment) = await StartAsync(pg);
        await using var _ = provider;
        await using var session = await CompanyAsync(provider, environment, "PlanGantt");
        var planning = session.ServiceProvider.GetRequiredService<PlanningService>();
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var page = Page<ProjectGantt>(environment);

        var data = await planning.GanttAsync(page);
        Assert.Equal(4, data.Tasks.Count);
        Assert.Equal(3, data.Links.Count);
        Assert.True(data.CanCreateLinks && data.CanDeleteLinks);
        var content = data.Tasks.Single(t => ((ProjectTask)t.Entity).Title == "Migrate content");
        var task = (ProjectTask)content.Entity;
        // El fin de un día entero es exclusivo: la barra acaba al empezar el día siguiente a la fecha.
        Assert.Equal(new DateTimeOffset(task.DueDate!.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), content.End);

        // Una semana más tarde, con el avance a la mitad.
        await planning.ChangeTaskAsync(page, task.SystemId, content.Start.AddDays(7), content.End.AddDays(7), 0.5);
        var moved = await SingleAsync<ProjectTask>(tables, environment, nameof(ProjectTask.SystemId), task.SystemId);
        Assert.Equal((task.StartDate!.Value.AddDays(7), task.DueDate.Value.AddDays(7), 50), (moved.StartDate, moved.DueDate, moved.PercentComplete));

        // Empezar después de la fecha: la validación de la tabla lo rechaza.
        await Assert.ThrowsAsync<FieldValidationException>(() => planning.ChangeTaskAsync(page, task.SystemId, content.End.AddDays(30), content.End.AddDays(31), null));

        // Dependencias: una nueva va a TaskDependency; al revés de una que existe, el suscriptor la rechaza.
        var pages = data.Tasks.Single(t => ((ProjectTask)t.Entity).Title == "Build pages").Entity;
        var design = data.Tasks.Single(t => ((ProjectTask)t.Entity).Title == "Design system").Entity;
        var link = await planning.AddDependencyAsync(page, moved, pages);
        Assert.Equal(4, (await planning.GanttAsync(page)).Links.Count);
        await Assert.ThrowsAsync<PlatformException>(() => planning.AddDependencyAsync(page, pages, design));
        await planning.RemoveDependencyAsync(page, link.SystemId);
        Assert.Equal(3, (await planning.GanttAsync(page)).Links.Count);
    }
}
