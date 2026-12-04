using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Multiempresa: las tablas por empresa llevan la empresa en la clave y se filtran por la empresa de la sesión.</summary>
public class CompanyScopingTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(ExtensionCatalog).Assembly, typeof(Customer).Assembly);

    [Fact]
    public void Per_company_tables_get_the_company_field_in_their_key()
    {
        var customer = Model.Table(typeof(Customer));
        Assert.True(customer.DataPerCompany);
        var company = Assert.IsType<FieldMetadata>(customer.CompanyField);
        Assert.Equal(MetadataCompiler.CompanyFieldName, company.Name);
        Assert.True(company.IsSystem);
        Assert.Equal(MetadataCompiler.CompanyNameMaxLength, company.MaxLength);
        // La empresa encabeza la clave: el mismo «No.» puede existir en dos empresas.
        Assert.Equal(["company_name", "no"], customer.PrimaryKey.Select(f => f.Name));

        // Las tablas de sistema son comunes al entorno: sin columna de empresa.
        var packages = Model.Table(typeof(ExtensionPackage));
        Assert.False(packages.DataPerCompany);
        Assert.Null(packages.CompanyField);
        Assert.DoesNotContain(packages.Fields, f => f.Name == MetadataCompiler.CompanyFieldName);
        Assert.Equal(["system_id"], packages.PrimaryKey.Select(f => f.Name));

        // Una tabla por empresa sin clave propia sigue usando SystemId (ya es único) y lleva la empresa como columna.
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.notes", """
            [Table("note")] public class Note : TableEntity { [Field("text")] public string Text { get; set; } = ""; }
            """));
        var note = Assert.Single(model.Tables);
        Assert.Equal(["system_id"], note.PrimaryKey.Select(f => f.Name));
        Assert.NotNull(note.CompanyField);
    }

    [Fact]
    public async Task Rows_belong_to_the_session_company_and_other_companies_do_not_see_them()
    {
        pg.SkipIfUnavailable();
        await using (var setup = pg.CreateContext(Model, company: null))
            await pg.Synchronizer(setup).SynchronizeAsync();

        // Cada contexto inserta en su empresa; el mismo «No.» en dos empresas no choca.
        await using (var main = pg.CreateContext(Model, company: "Main"))
        {
            main.Add(new Customer { No = "C001", Name = "Main only" });
            main.Add(new Customer { No = "C002", Name = "Main two" });
            await main.SaveChangesAsync();
        }
        await using (var second = pg.CreateContext(Model, company: "Second"))
        {
            second.Add(new Customer { No = "C001", Name = "Second only" });
            await second.SaveChangesAsync();
        }

        await using (var main = pg.CreateContext(Model, company: "Main"))
        {
            var rows = await main.Set<Customer>().OrderBy(c => c.No).ToListAsync();
            Assert.Equal(["Main only", "Main two"], rows.Select(r => r.Name));
            Assert.All(rows, r => Assert.Equal("Main", r.CompanyName));
            // La consulta sin tipo de la UI genérica también va filtrada.
            Assert.Equal(2, await main.Query(Model.Table(typeof(Customer))).CountAsync());
        }
        await using (var second = pg.CreateContext(Model, company: "Second"))
        {
            var row = Assert.Single(await second.Set<Customer>().ToListAsync());
            Assert.Equal("Second only", row.Name);
        }
        // Sin empresa en la sesión (un job de plataforma) se ve todo y no se puede insertar sin decir la empresa.
        await using (var all = pg.CreateContext(Model, company: null))
        {
            Assert.Equal(3, await all.Set<Customer>().CountAsync());
            all.Add(new Customer { No = "C009", Name = "Nobody" });
            await Assert.ThrowsAsync<PlatformException>(() => all.SaveChangesAsync());
            all.ChangeTracker.Clear();
            all.Add(new Customer { No = "C009", Name = "Explicit", CompanyName = "Second" });
            await all.SaveChangesAsync();
            Assert.Equal(2, await all.Set<Customer>().CountAsync(c => c.CompanyName == "Second"));
        }
    }
}
