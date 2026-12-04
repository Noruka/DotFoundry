using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Testing;

/// <summary>
/// Una sesión de prueba: un usuario con sus permisos en una empresa del entorno, como la sesión de una persona en la web.
/// Todo lo que hace (datos, eventos, jobs, páginas) pasa por los mismos servicios que en la plataforma: ganchos de tabla,
/// suscriptores, permisos, el filtro <c>%me</c> y los servicios de las extensiones.
/// </summary>
public sealed class TestSession : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    internal TestSession(DotFoundryTestEnvironment environment, AsyncServiceScope scope, TestIdentity identity, string company)
    {
        Environment = environment;
        _scope = scope;
        User = identity.User;
        Permissions = identity.Permissions;
        Company = company;
    }

    public DotFoundryTestEnvironment Environment { get; }

    /// <summary>El usuario de la sesión (<see cref="TestUser"/>).</summary>
    public ICurrentUser User { get; }

    /// <summary>Los permisos efectivos de la sesión: los de sus conjuntos, o todos.</summary>
    public IPermissions Permissions { get; }

    public string Company { get; }

    /// <summary>Los servicios de la plataforma en el ámbito de la sesión (<c>TableService</c>, <c>PageActionRunner</c>…), para lo que el kit no cubre.</summary>
    public IServiceProvider Services => _scope.ServiceProvider;

    internal EnvironmentRuntime Runtime => Environment.Runtime;
    internal MetadataModel Model => Runtime.Models.Current;
    internal TableService Tables => Services.GetRequiredService<TableService>();

    /// <summary>La tabla de <typeparamref name="TEntity"/> en el modelo instalado.</summary>
    public TableMetadata Table<TEntity>() where TEntity : TableEntity
        => Model.FindTable(typeof(TEntity)) ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{typeof(TEntity).Name}' is not a table of the installed extensions.");

    // ---- Datos ----

    /// <summary>
    /// Ejecuta código con <see cref="IDataContext"/> en una unidad de trabajo, como una acción o un job: ganchos, eventos y
    /// servicios de las extensiones incluidos. Se confirma al terminar; con excepción, se revierte y la excepción sigue.
    /// </summary>
    public async Task<TResult> RunAsync<TResult>(Func<IDataContext, Task<TResult>> work, CancellationToken cancellationToken = default)
    {
        using var me = FilterExpression.ForUser(User.UserCode);
        await using var scope = await UnitOfWorkScope.BeginAsync(Services.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), cancellationToken);
        await using var execution = ExtensionExecution.Begin(scope.Context, Services, Runtime.Services);
        var result = await work(scope.Context.Data);
        await scope.CompleteAsync(cancellationToken);
        return result;
    }

    public Task RunAsync(Func<IDataContext, Task> work, CancellationToken cancellationToken = default)
        => RunAsync<bool>(async data => { await work(data); return true; }, cancellationToken);

    /// <summary>Inserta una fila como la plataforma (permisos, numeración, <c>OnInsert</c> y suscriptores) y la devuelve con lo que se calculó.</summary>
    public async Task<TEntity> InsertAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        using var me = FilterExpression.ForUser(User.UserCode);
        var saved = await Tables.SaveAsync(Table<TEntity>(), entity, null, cancellationToken);
        return (TEntity)saved.Entity;
    }

    /// <summary>Inserta varias filas, una a una.</summary>
    public async Task InsertAsync<TEntity>(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        foreach (var entity in entities)
            await InsertAsync(entity, cancellationToken);
    }

    /// <summary>Las filas que cumplen la condición, leídas sin seguimiento (con los permisos de lectura de la sesión).</summary>
    public Task<List<TEntity>> ListAsync<TEntity>(Expression<Func<TEntity, bool>>? where = null, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        Permissions.Require(typeof(TEntity), TablePermission.Read);
        return RunAsync(data => (where is null ? data.Query<TEntity>() : data.Query<TEntity>().Where(where)).AsNoTracking().ToListAsync(cancellationToken), cancellationToken);
    }

    /// <summary>La única fila que cumple la condición, o null.</summary>
    public async Task<TEntity?> FindAsync<TEntity>(Expression<Func<TEntity, bool>> where, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => (await ListAsync(where, cancellationToken)).SingleOrDefault();

    /// <summary>La fila como la lee la ficha (con sus campos calculados), por su <see cref="TableEntity.SystemId"/>.</summary>
    public async Task<TEntity> GetAsync<TEntity>(Guid systemId, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => (TEntity)((await Tables.FindAsync(Table<TEntity>(), systemId, cancellationToken))?.Entity
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.RecordNotFound, $"No {typeof(TEntity).Name} with SystemId {systemId}."));

    // ---- Eventos y jobs ----

    /// <summary>Publica un evento de integración a sus suscriptores, en una unidad de trabajo, como <c>IEventPublisher</c>.</summary>
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
        => RunAsync(_ => Services.GetRequiredService<EventDispatcher>().PublishAsync(integrationEvent, cancellationToken), cancellationToken);

    /// <summary>Ejecuta ahora un job (<c>[Job]</c>) como lo haría la cola, en la empresa de la sesión (o en ninguna si no es por empresa).</summary>
    public async Task RunJobAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, CancellationToken cancellationToken = default) where TJob : IJob
    {
        var job = Model.Jobs.FirstOrDefault(j => j.ClrType == typeof(TJob))
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ExtensionInvalid, $"'{typeof(TJob).Name}' is not a [Job] of the installed extensions.");
        await Services.GetRequiredService<ExtensionJobRunner>().RunAsync(Runtime.Name, job.Id, job.PerCompany ? Company : null,
            parameters is null ? null : new Dictionary<string, string>(parameters), cancellationToken);
    }

    // ---- Preguntas al usuario (03/12/2026) ----

    private TestDialogs? _dialogs;

    /// <summary>
    /// Respuestas a las preguntas del código, en orden: <c>true</c>/<c>false</c> para <c>ConfirmAsync</c>; para un menú, la
    /// posición, el texto de la opción, un valor del enumerado o null (cancelar). Con respuestas, la sesión tiene un usuario
    /// delante (<c>GuiAllowed</c>); sin ellas, preguntar lanza <c>DF0204</c> como en la API.
    /// </summary>
    public TestDialogs Answer(params object?[] answers)
    {
        if (_dialogs is null)
        {
            _dialogs = new TestDialogs();
            Services.GetRequiredService<DotFoundry.Runtime.Dialogs.DialogPresenter>().Attach(_dialogs);
        }
        _dialogs.Enqueue(answers);
        return _dialogs;
    }

    /// <summary>Las preguntas que hizo el código (vacío si la prueba no dio respuestas).</summary>
    public IReadOnlyList<string> Asked => _dialogs?.Asked ?? [];

    // ---- Páginas ----

    /// <summary>IOnOpenPage de la página, como al abrirla en la interfaz; devuelve los filtros que pidió.</summary>
    private Task<IReadOnlyList<PageFilter>> OpenPageAsync(PageMetadata page, CancellationToken cancellationToken)
        => Services.GetRequiredService<DotFoundry.Runtime.Pages.PageTriggerRunner>().OpenAsync(page, cancellationToken);

    /// <summary>Abre la ficha de una fila, como al pulsarla en su lista.</summary>
    public Task<TestPage<TPage>> OpenCardAsync<TPage>(TableEntity record, CancellationToken cancellationToken = default) where TPage : PageDefinition
        => OpenCardAsync<TPage>(record.SystemId, cancellationToken);

    public async Task<TestPage<TPage>> OpenCardAsync<TPage>(Guid systemId, CancellationToken cancellationToken = default) where TPage : PageDefinition
    {
        var page = PageOf<TPage>(card: true);
        var test = new TestPage<TPage>(this, page);
        await OpenPageAsync(page, cancellationToken);
        await test.LoadCardAsync(systemId, cancellationToken);
        return test;
    }

    /// <summary>
    /// Abre una ficha nueva («New»), con los valores por defecto de C# y, si se dan, los de <paramref name="defaults"/>
    /// (como al abrirla desde una subpágina: el campo del enlace ya relleno). Una página de configuración se abre con su fila.
    /// </summary>
    public async Task<TestPage<TPage>> OpenNewAsync<TPage>(IReadOnlyDictionary<string, object?>? defaults = null, CancellationToken cancellationToken = default) where TPage : PageDefinition
    {
        var page = PageOf<TPage>(card: true);
        var test = new TestPage<TPage>(this, page);
        await OpenPageAsync(page, cancellationToken);
        await test.NewCardAsync(defaults?.Select(d => new ListFilter(d.Key, ListOperator.Equals, d.Value)).ToList(), cancellationToken);
        return test;
    }

    /// <summary>
    /// Abre una lista con filtros como los de su dirección: <c>"Blocked=Yes"</c>, <c>"Balance=&gt;1000"</c> (sintaxis de
    /// filtros). Se aplican también su <c>SourceTableView</c> y su orden.
    /// </summary>
    public async Task<TestPage<TPage>> OpenListAsync<TPage>(params string[] filters) where TPage : PageDefinition
    {
        var page = PageOf<TPage>(card: false);
        var test = new TestPage<TPage>(this, page);
        // Los filtros de IOnOpenPage: los ocultos se quedan fijos; los visibles, si la prueba no da otros.
        var opened = await OpenPageAsync(page, CancellationToken.None);
        test.SetFixed([.. opened.Where(f => f.Hidden).Select(f => ListFilter.Of(page.Table.FindField(f.Field)?.Key ?? f.Field, f.Filter))]);
        test.SetFilters(filters.Length > 0
            ? [.. filters.Select(f => ParseFilter(page.Table, f))]
            : [.. opened.Where(f => !f.Hidden).Select(f => ListFilter.Of(page.Table.FindField(f.Field)?.Key ?? f.Field, f.Filter))]);
        await test.RefreshAsync();
        return test;
    }

    internal PageMetadata PageOf<TPage>(bool card) where TPage : PageDefinition => PageOf(typeof(TPage), card);

    internal PageMetadata PageOf(Type pageType, bool card)
    {
        var page = Model.FindPage(pageType.FullName!)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{pageType.Name}' is not a page of the installed extensions (add its extension to the environment).");
        var isCard = page.Kind == PageKind.Card;
        var isList = page.Kind is PageKind.List or PageKind.ListPart;
        if (card ? !isCard : !isList)
            throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{pageType.Name}' is a {page.Kind} page: open it with {(isCard ? "OpenCardAsync/OpenNewAsync" : "OpenListAsync")}.");
        if (!Permissions.CanRun(page.ClrType))
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"User {User.UserCode} cannot open page '{page.Caption}'.");
        return page;
    }

    /// <summary><c>Campo=filtro</c>: el campo por su nombre (o <c>Extensión.Campo</c>) y el filtro con la sintaxis de filtros.</summary>
    internal static ListFilter ParseFilter(TableMetadata table, string text)
    {
        var equals = text.IndexOf('=');
        if (equals <= 0)
            throw new ArgumentException($"'{text}' is not a filter: write Field=filter, for example Blocked=Yes.", nameof(text));
        var name = text[..equals].Trim();
        var field = table.FindField(name) ?? table.AllFields.FirstOrDefault(f => f.Property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotOnPage, $"Table '{table.Caption}' has no field '{name}'.");
        return ListFilter.Of(field.Key, text[(equals + 1)..]);
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}
