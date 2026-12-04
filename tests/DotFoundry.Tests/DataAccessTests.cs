using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Acceso a datos del código de extensión (Shiruka, 15/10/2026): las consultas de <see cref="IDataContext"/> ven los cambios
/// pendientes (punto 16 del plan SaaS), lectura por clave y ganchos de tabla que consultan otras
/// tablas (punto 10).
/// </summary>
public class DataAccessTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.data", """
        public enum Tier { Basic, Premium }

        [Table("plan")] public class Plan : TableEntity
        {
            [Key, MaxLength(20), Field("code"), Caption("Code")] public string Code { get; set; } = "";
            [Field("price")] public decimal Price { get; set; }
            [Field("active")] public bool Active { get; set; } = true;
        }

        [Table("tier_price")] public class TierPrice : TableEntity
        {
            [Key, Field("tier")] public Tier Tier { get; set; }
            [Key, MaxLength(20), Field("plan_code")] public string PlanCode { get; set; } = "";
            [Field("discount")] public decimal Discount { get; set; }
        }

        [Table("subscription")] public class Subscription : TableEntity
        {
            [Key, AutoIncrement, Field("no")] public int No { get; set; }
            [MaxLength(20), Field("plan_code")] public string PlanCode { get; set; } = "";
            [Field("tier")] public Tier Tier { get; set; }
            [Field("price")] public decimal Price { get; set; }

            public override async System.Threading.Tasks.Task OnInsertAsync(IDataContext data, System.Threading.CancellationToken cancellationToken)
            {
                var plan = await data.GetAsync<Plan>(PlanCode);
                if (!plan.Active) throw new FieldValidationException(nameof(PlanCode), "The plan is not sold.");
                var discount = await data.FindAsync<TierPrice>(Tier, PlanCode);
                Price = plan.Price - (discount?.Discount ?? 0);
            }

            public override async System.Threading.Tasks.Task OnValidateAsync(string fieldName, IDataContext data, System.Threading.CancellationToken cancellationToken)
            {
                if (fieldName == nameof(PlanCode)) Price = (await data.GetAsync<Plan>(PlanCode)).Price;
            }

            public override async System.Threading.Tasks.Task OnDeleteAsync(IDataContext data, System.Threading.CancellationToken cancellationToken)
            {
                if (await data.FindAsync<Plan>(PlanCode) is { Active: true })
                    throw new PlatformException("Cancel the subscription first.");
            }
        }
        """, assemblyName: "DataAccess"));

    private static Type Type(string name) => Model.Tables.Single(t => t.ClrType.Name == name).ClrType;
    private static object Premium => Enum.Parse(Table("Plan").ClrType.Assembly.GetType("Tier")!, "Premium");
    private static TableMetadata Table(string name) => Model.Tables.Single(t => t.ClrType.Name == name);

    private static TableEntity New(string name, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(Table(name));
        foreach (var (property, value) in values) Table(name).Field(property).SetValue(entity, value);
        return entity;
    }

    private static object? Get(TableEntity entity, string property) => entity.GetType().GetProperty(property)!.GetValue(entity);

    private async Task<PlatformDbContext> FreshAsync()
    {
        var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
        var schema = Table("Plan").Schema;
#pragma warning disable EF1002 // el esquema sale de los metadatos de la prueba
        await context.Database.ExecuteSqlRawAsync($"""delete from "{schema}".subscription; delete from "{schema}".tier_price; delete from "{schema}".plan;""");
#pragma warning restore EF1002
        return context;
    }

    // Llama a los métodos genéricos de IDataContext con un tipo que solo se conoce en tiempo de ejecución.
    private static IQueryable<TableEntity> Query(IDataContext data, string name)
        => (IQueryable<TableEntity>)typeof(IDataContext).GetMethod(nameof(IDataContext.Query), System.Type.EmptyTypes)!.MakeGenericMethod(Type(name)).Invoke(data, null)!;

    private static async Task<TableEntity?> FindAsync(IDataContext data, string name, params object?[] key)
    {
        var task = (Task)typeof(IDataContext).GetMethod(nameof(IDataContext.FindAsync))!.MakeGenericMethod(Type(name)).Invoke(data, [key])!;
        await task;
        return (TableEntity?)task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private static async Task<TableEntity> GetAsync(IDataContext data, string name, params object?[] key)
    {
        var task = (Task)typeof(IDataContext).GetMethod(nameof(IDataContext.GetAsync))!.MakeGenericMethod(Type(name)).Invoke(data, [key])!;
        await task;
        return (TableEntity)task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    [Fact]
    public async Task Queries_see_pending_changes_inside_the_transaction()
    {
        pg.SkipIfUnavailable();
        await using (await FreshAsync()) { }
        var factory = new Factory(pg, Model);
        await using (var scope = await UnitOfWorkScope.BeginAsync(factory))
        {
            var data = scope.Context.Data;
            data.Add(New("Plan", ("Code", "STARTER"), ("Price", 10m)));
            data.Add(New("Plan", ("Code", "PRO"), ("Price", 50m)));

            // Sin SaveChangesAsync: la consulta guarda lo pendiente antes de ejecutarse (síncrona y asíncrona).
            Assert.Equal(2, Query(data, "Plan").Count());
            var pro = await Query(data, "Plan").SingleAsync(p => EF.Property<string>(p, "Code") == "PRO");
            Table("Plan").Field("Active").SetValue(pro, false);
            Assert.Equal(1, await Query(data, "Plan").CountAsync(p => EF.Property<bool>(p, "Active")));
            Assert.Equal(["STARTER"], await Query(data, "Plan").Where(p => EF.Property<bool>(p, "Active")).Select(p => EF.Property<string>(p, "Code")).ToListAsync());
            // Borrado pendiente también.
            data.Remove(pro);
            Assert.Equal(1, Query(data, "Plan").AsNoTracking().Count());
            // Lo guardado así sigue en la transacción: sin completar el ámbito, nada llega a la base.
        }
        await using var check = pg.CreateContext(Model);
        Assert.Equal(0, await check.Query(Table("Plan")).CountAsync());
    }

    [Fact]
    public async Task Get_reads_by_key_with_the_business_central_message_and_Find_returns_null()
    {
        pg.SkipIfUnavailable();
        await using (var seed = await FreshAsync())
        {
            seed.Add(New("Plan", ("Code", "STARTER"), ("Price", 10m)));
            seed.Add(New("TierPrice", ("Tier", Premium), ("PlanCode", "STARTER"), ("Discount", 2m)));
            await seed.SaveChangesAsync();
        }
        await using var context = pg.CreateContext(Model);
        var data = context.Data;
        Assert.Equal(10m, Get(await GetAsync(data, "Plan", "STARTER"), "Price"));
        // Clave compuesta, con el enumerado como texto o como valor.
        Assert.Equal(2m, Get((await FindAsync(data, "TierPrice", "Premium", "STARTER"))!, "Discount"));
        Assert.Null(await FindAsync(data, "TierPrice", "Basic", "STARTER"));
        Assert.Null(await FindAsync(data, "Plan", "GOLD"));
        var error = await Assert.ThrowsAsync<PlatformException>(() => GetAsync(data, "Plan", "GOLD"));
        Assert.Equal("The Plan does not exist. Identification fields and values: Code='GOLD'", error.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => FindAsync(data, "TierPrice", "Basic"));
        // Una fila añadida y aún sin escribir se encuentra sin consultar (la ve también un gancho durante el guardado).
        var added = New("Plan", ("Code", "NEW"), ("Price", 1m));
        data.Add(added);
        Assert.Same(added, await FindAsync(data, "Plan", "NEW"));
    }

    [Fact]
    public async Task Table_hooks_read_other_tables_in_the_same_transaction()
    {
        pg.SkipIfUnavailable();
        await using (var seed = await FreshAsync())
        {
            seed.Add(New("Plan", ("Code", "STARTER"), ("Price", 10m)));
            seed.Add(New("Plan", ("Code", "OLD"), ("Price", 5m), ("Active", false)));
            seed.Add(New("TierPrice", ("Tier", Premium), ("PlanCode", "STARTER"), ("Discount", 3m)));
            await seed.SaveChangesAsync();
        }
        var tables = new TableService(new Factory(pg, Model), TimeProvider.System);
        var subscriptions = Table("Subscription");

        // OnInsertAsync lee el plan y el descuento del nivel.
        var basic = (await tables.SaveAsync(subscriptions, New("Subscription", ("PlanCode", "STARTER")), null)).Entity;
        Assert.Equal(10m, Get(basic, "Price"));
        var premium = (await tables.SaveAsync(subscriptions, New("Subscription", ("PlanCode", "STARTER"), ("Tier", Premium)), null)).Entity;
        Assert.Equal(7m, Get(premium, "Price"));
        // Un plan que no existe da el error de Get; uno inactivo, el del gancho.
        var missing = await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(subscriptions, New("Subscription", ("PlanCode", "GOLD")), null));
        Assert.Contains("The Plan does not exist", missing.Message);
        var inactive = await Assert.ThrowsAsync<FieldValidationException>(() => tables.SaveAsync(subscriptions, New("Subscription", ("PlanCode", "OLD")), null));
        Assert.Equal("PlanCode", inactive.FieldName);

        // OnValidateAsync con un IDataContext; sin él, consultar es un error claro.
        await using (var context = pg.CreateContext(Model))
        {
            var editing = New("Subscription");
            await EntityTools.ValidateAsync(editing, subscriptions.Field("PlanCode"), "OLD", context.Data);
            Assert.Equal(5m, Get(editing, "Price"));
            Assert.Throws<InvalidOperationException>(() => EntityTools.Validate(editing, subscriptions.Field("PlanCode"), "STARTER"));
            Assert.Equal("OLD", Get(editing, "PlanCode"));   // el rechazo devuelve el valor anterior
            Assert.True(EntityTools.ValidatesWithData(subscriptions.ClrType));
            Assert.False(EntityTools.ValidatesWithData(Table("Plan").ClrType));
        }

        // OnDeleteAsync consulta el plan: con el plan activo no se borra.
        var refused = await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(subscriptions, [basic.SystemId]));
        Assert.Equal("Cancel the subscription first.", refused.Message);
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
