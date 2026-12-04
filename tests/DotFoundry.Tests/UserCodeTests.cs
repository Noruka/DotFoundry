using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Northwind.Helpdesk;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Campos de usuario (<c>[UserCode]</c>) y el filtro <c>%me</c>.</summary>
public class UserCodeCompilerTests
{
    [Fact]
    public void User_code_is_only_allowed_on_a_text_field_without_relation()
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.usercode", """
            [Table("thing")] public class Thing : TableEntity
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [UserCode, Field("owner")] public int Owner { get; set; }
            }
            """)));
        Assert.Equal(MetadataErrorCodes.InvalidUserCode, Assert.Single(error.Errors).Code);

        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.usercode", """
            [Table("thing")] public class Thing : TableEntity
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [UserCode, Field("owner")] public string? Owner { get; set; }
            }
            """));
        var owner = model.Tables.Single().Field("Owner");
        Assert.True(owner.IsUserCode);
        Assert.Equal(FieldControl.Lookup, FieldControls.Default(owner));
    }

    [Fact]
    public void Me_is_the_code_of_the_user_who_filters()
    {
        var now = DateTimeOffset.UtcNow;
        using (FilterExpression.ForUser("EVA"))
        {
            Assert.Equal(new FilterTerm(FilterComparison.Equal, "EVA"), FilterExpression.Parse("%me", typeof(string), now));
            Assert.IsType<FilterAny>(FilterExpression.Parse("%ME|ADMIN", typeof(string), now));
        }
        // Sin usuario (un cliente M2M o un proceso), «%me» no coincide con ningún código.
        var nobody = Assert.IsType<FilterTerm>(FilterExpression.Parse("%me", typeof(string), now));
        Assert.Equal(FilterComparison.Equal, nobody.Comparison);
        Assert.NotEqual("EVA", nobody.Value);
    }
}

public class UserCodeRuntimeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private sealed class Person(string code) : ICurrentUser
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public string DisplayName => code.ToLowerInvariant() + "@northwind.example";
        public ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity("Test"));
        public IReadOnlyCollection<string> Roles => [];
        public string? UserCode => code;
    }

    private sealed class Directory : IUserDirectory
    {
        private static readonly PlatformUser[] Users = [new("ADMIN", "Administrator", "admin@dotfoundry.local"), new("EVA", "Eva Ruiz", "eva@northwind.example")];

        public Task<IReadOnlyList<PlatformUser>> SearchAsync(string? text, int skip, int take, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<PlatformUser>>(Users.Where(u => text is null || u.Code.Contains(text, StringComparison.OrdinalIgnoreCase)).Skip(skip).Take(take).ToList());

        public Task<PlatformUser?> FindAsync(string code, CancellationToken cancellationToken = default)
            => Task.FromResult(Users.FirstOrDefault(u => string.Equals(u.Code, code.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Agents_are_linked_to_users_and_my_tickets_filter_by_the_signed_in_user()
    {
        pg.SkipIfUnavailable();
        var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), services =>
        {
            services.AddScoped<ICurrentUser>(_ => new Person("EVA"));
            services.AddSingleton<IUserDirectory, Directory>();
        }, SampleExtensionsCompilerTests.Assemblies);
        await using var _ = provider;
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        await using var session = PlatformServices.Session(provider, production, "Main");
        var model = production.Models.Current;
        var agents = model.FindTable(typeof(Agent))!;
        var tickets = model.FindTable(typeof(Ticket))!;
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var events = session.ServiceProvider.GetRequiredService<EventDispatcher>();

        // El campo de usuario guarda el código del directorio, en mayúsculas; un código que no existe se rechaza.
        var found = (await tables.ListAsync(agents, new ListQuery { Filters = [new ListFilter("Code", ListOperator.Equals, "EVA")] })).Items.Single();
        var record = (await tables.FindAsync(agents, found.SystemId))!;
        var eva = (Agent)record.Entity;
        Assert.Null(eva.UserCode);
        var invalid = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(eva, agents.Field("UserCode"), "nobody"));
        Assert.Contains("not a user", invalid.Message);
        await events.ValidateAsync(eva, agents.Field("UserCode"), "eva");
        Assert.Equal("EVA", eva.UserCode);
        await tables.SaveAsync(agents, eva, record.Version);

        // «My tickets»: %me sobre el usuario del agente (un calculado) es el usuario que consulta.
        var mine = await tables.ListAsync(tickets, new ListQuery { Filters = [ListFilter.Of("AgentUser", "%me")] });
        Assert.Equal("Cannot export the monthly report", ((Ticket)Assert.Single(mine.Items)).Subject);
        Assert.Contains(model.FindPage(typeof(TicketList).FullName!)!.Layout.Views, v => v.Caption == "My tickets");

        // «Assign to me» busca el agente por el código de usuario.
        var other = (Ticket)(await tables.ListAsync(tickets, new ListQuery { Filters = [new ListFilter("Subject", ListOperator.Equals, "Question about invoices")] })).Items.Single();
        var page = model.FindPage(typeof(TicketList).FullName!)!;
        await session.ServiceProvider.GetRequiredService<PageActionRunner>().RunAsync(page, page.FindAction("AssignToMe")!, ActionTarget.Rows(tickets, [other.SystemId]));
        Assert.Equal(2, (await tables.ListAsync(tickets, new ListQuery { Filters = [ListFilter.Of("AgentUser", "%me")] })).Total);
    }
}
