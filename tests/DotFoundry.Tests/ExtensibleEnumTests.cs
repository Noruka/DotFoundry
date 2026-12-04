#pragma warning disable EF1002, EF1003 // el esquema y los valores salen de los metadatos de la prueba
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;
using DotFoundry.UI.Services;

namespace DotFoundry.Tests;

/// <summary>
/// Enumerados extensibles (punto 2.2 del repaso, 13/11/2026 y 20/11/2026): <see cref="ExtensibleEnum{T}"/> con los valores que
/// le añaden otras extensiones (<see cref="ExtendsEnumAttribute"/>), guardado por ordinal, filtros, API, valores desconocidos
/// e implementaciones por valor; códigos <c>DF0170</c>–<c>DF0175</c>.
/// </summary>
public class ExtensibleEnumTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    // La tabla y el enumerado de la extensión base; las pruebas que la amplían compilan otro ensamblado que la referencia.
    private const string Base = """
        public interface IShipping { string Carrier(); }
        public sealed class Walk : IShipping { public string Carrier() => "walk"; }
        public sealed class Truck : IShipping { public string Carrier() => "truck"; }
        public sealed class Lost : IShipping { public string Carrier() => "lost"; }

        [Implements(typeof(IShipping), Default = typeof(Walk), UnknownValue = typeof(Lost))]
        public sealed class ShipmentMethod : ExtensibleEnum<ShipmentMethod>
        {
            [Caption("Pickup")] public static readonly ShipmentMethod Pickup = Value(0);
            [Caption("Courier"), Style(FieldStyle.Favorable), Implementation(typeof(Truck))] public static readonly ShipmentMethod Courier = Value(1);
            [Obsoleted(ObsoleteState.Pending)] public static readonly ShipmentMethod Pigeon = Value(2);
        }

        [Table("order")] public class Order : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
            [Field("method")] public ShipmentMethod Method { get; set; } = ShipmentMethod.Pickup;
            [Field("fallback")] public ShipmentMethod? Fallback { get; set; }
        }
        """;

    private const string Drones = """
        public sealed class Flight : IShipping { public string Carrier() => "drone"; }

        [ExtendsEnum(typeof(ShipmentMethod))]
        public static class DroneShipping
        {
            [Caption("Drone"), Style(FieldStyle.Ambiguous), Implementation(typeof(Flight))] public static readonly ShipmentMethod Drone = ShipmentMethod.Value(50000);
            public static readonly ShipmentMethod DeliveryRobot = ShipmentMethod.Value(50001);
        }
        """;

    /// <summary>La extensión base y, si se pide, otra que le añade valores, cargadas como las carga el catálogo.</summary>
    private static (Assembly Base, Assembly? Drones) Load(string id, bool withDrones = true, string extra = "")
    {
        var image = DynamicAssembly.CompileBytes(id, Base, assemblyName: $"{id}.Base");
        var assembly = DynamicAssembly.Load(image, $"{id}.Base");
        if (!withDrones) return (assembly, null);
        var context = new ResolvingLoadContext(assembly);
        var drones = context.LoadFromStream(new MemoryStream(DynamicAssembly.CompileBytes($"{id}.drones", Drones + extra, assemblyName: $"{id}.Drones", references: [image])));
        return (assembly, drones);
    }

    private static Type Method(Assembly assembly) => assembly.GetType("ShipmentMethod")!;

    private static object Value(Type type, string name) => type.GetField(name)!.GetValue(null)!;

    [Fact]
    public void Values_are_unique_instances_named_after_their_field()
    {
        var type = Method(Load("t.enum1", withDrones: false).Base);
        var courier = (IExtensibleEnum)Value(type, "Courier");
        Assert.Equal(1, courier.Ordinal);
        Assert.Equal("Courier", courier.Name);
        Assert.Equal("Courier", courier.ToString());
        Assert.Equal("Courier", courier.Caption);
        Assert.Equal(FieldStyle.Favorable, courier.Style);
        Assert.False(courier.IsUnknown);
        Assert.Equal("Courier", courier.Field!.Name);
        Assert.Same(courier, Value(type, "Courier"));
        Assert.True(ExtensibleEnums.IsExtensible(type));
        Assert.False(ExtensibleEnums.IsExtensible(typeof(DayOfWeek)));
        Assert.Equal("Delivery Robot", ExtensibleEnums.Words("DeliveryRobot"));

        var unknown = ExtensibleEnums.Unknown(type, 77);
        Assert.True(unknown.IsUnknown);
        Assert.Equal("77", unknown.Name);
        Assert.Equal("77", unknown.Caption);
        Assert.Null(unknown.Field);
    }

    [Fact]
    public void The_model_joins_the_values_of_every_installed_extension()
    {
        var (baseAssembly, drones) = Load("t.enum2");
        var model = MetadataCompiler.Compile(baseAssembly, drones!);
        var type = Method(baseAssembly);
        var values = model.Enum(type);
        Assert.True(values.IsExtensible);
        Assert.False(values.IsFlags);
        Assert.Equal(["Pickup", "Courier", "Pigeon", "Drone", "DeliveryRobot"], values.Values.Select(v => v.Name));
        Assert.Equal(["Pickup", "Courier", "Drone", "DeliveryRobot"], values.Selectable.Select(v => v.Name));
        Assert.Equal("t.enum2.drones", values.FindOrdinal(50000)!.Extension!.Id);
        Assert.Equal("t.enum2", values.FindOrdinal(0)!.Extension!.Id);
        Assert.Equal("Delivery Robot", values.FindOrdinal(50001)!.Caption);
        Assert.True(values.HasStyles);

        var field = model.Tables.Single(t => t.Name == "order").Field("Method");
        Assert.Same(values, field.Enum);
        Assert.Same(values, model.Tables.Single(t => t.Name == "order").Field("Fallback").Enum);

        // Por nombre, caption u ordinal, sin distinguir mayúsculas; un ordinal sin nombre es un valor desconocido, siempre el mismo.
        var drone = Value(drones!.GetType("DroneShipping")!, "Drone");
        Assert.Same(drone, values.Parse("drone"));
        Assert.Same(drone, values.Parse("50000"));
        Assert.Same(Value(type, "Courier"), values.Parse("COURIER"));
        Assert.Null(values.Parse("Teleport"));
        var unknown = (IExtensibleEnum)values.FromOrdinal(9);
        Assert.True(unknown.IsUnknown);
        Assert.Same(unknown, values.FromOrdinal(9));
        Assert.Same(unknown, values.Parse("9"));
        Assert.Equal("9", values.NameOf(unknown));

        // Sin la extensión que lo añade, el mismo ordinal no tiene nombre: el modelo de cada entorno lleva lo suyo.
        var alone = MetadataCompiler.Compile(baseAssembly);
        Assert.Equal(3, alone.Enum(type).Values.Count);
        Assert.True(((IExtensibleEnum)alone.Enum(type).FromOrdinal(50000)).IsUnknown);
    }

    [Theory]
    [InlineData("public class Loose : ExtensibleEnum<Loose> { public static readonly Loose A = Value(0); }", MetadataErrorCodes.InvalidEnumValue)]
    [InlineData("public sealed class Mutable : ExtensibleEnum<Mutable> { public static Mutable A = Value(0); }", MetadataErrorCodes.InvalidEnumValue)]
    [InlineData("public sealed class Empty : ExtensibleEnum<Empty> { public static readonly Empty? A = null; }", MetadataErrorCodes.InvalidEnumValue)]
    [InlineData("public sealed class Shared : ExtensibleEnum<Shared> { public static readonly Shared A = Value(0); public static readonly Shared B = A; }", MetadataErrorCodes.InvalidEnumValue)]
    [InlineData("public sealed class Twice : ExtensibleEnum<Twice> { public static readonly Twice A = Value(0); public static readonly Twice B = Value(0); }", MetadataErrorCodes.DuplicateEnumOrdinal)]
    [InlineData("[ExtendsEnum(typeof(Lane))] public class NotStatic { public static readonly Lane B = Lane.Value(1); }", MetadataErrorCodes.InvalidEnumExtension)]
    [InlineData("[ExtendsEnum(typeof(System.DayOfWeek))] public static class Closed { }", MetadataErrorCodes.InvalidEnumExtension)]
    [InlineData("public interface IRule { } [Implements(typeof(IRule))] public sealed class Ruled : ExtensibleEnum<Ruled> { public static readonly Ruled A = Value(0); }", MetadataErrorCodes.InvalidEnumImplementation)]
    [InlineData("public interface IRule { } public abstract class Base : IRule { } [Implements(typeof(IRule))] public sealed class Ruled : ExtensibleEnum<Ruled> { [Implementation(typeof(Base))] public static readonly Ruled A = Value(0); }", MetadataErrorCodes.InvalidEnumImplementation)]
    [InlineData("public interface IRule { } [Implements(typeof(IRule), Default = typeof(string))] public sealed class Ruled : ExtensibleEnum<Ruled> { public static readonly Ruled A = Value(0); }", MetadataErrorCodes.InvalidEnumImplementation)]
    public void Wrong_declarations_are_errors(string code, string expected)
    {
        var assembly = DynamicAssembly.Compile("t.enum3", $$"""
            public sealed class Lane : ExtensibleEnum<Lane> { public static readonly Lane A = Value(0); }
            [Table("thing")] public class Thing : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; [Field("lane")] public Lane Lane { get; set; } = Lane.A; }
            {{code}}
            """);
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors, e => e.Code == expected);
    }

    [Fact]
    public void Two_extensions_cannot_take_the_same_ordinal_or_name()
    {
        var (baseAssembly, drones) = Load("t.enum4", extra: """
            [ExtendsEnum(typeof(ShipmentMethod))]
            public static class Clash
            {
                public static readonly ShipmentMethod Rocket = ShipmentMethod.Value(1);
                public static readonly ShipmentMethod Pickup = ShipmentMethod.Value(60000);
            }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(baseAssembly, drones!)).Errors;
        var ordinal = Assert.Single(errors, e => e.Code == MetadataErrorCodes.DuplicateEnumOrdinal);
        Assert.Contains("Rocket", ordinal.Message);
        Assert.Contains("t.enum4", ordinal.Message);
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.DuplicateEnumName && e.Message.Contains("Pickup"));
    }

    [Fact]
    public void A_kanban_column_that_no_installed_extension_declares_is_WK0175()
    {
        var assembly = DynamicAssembly.Compile("t.enum5", """
            public sealed class Lane : ExtensibleEnum<Lane> { public static readonly Lane Open = Value(0); public static readonly Lane Done = Value(1); }
            [Table("thing")] public class Thing : TableEntity
            {
                [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
                [Field("name")] public string Name { get; set; } = "";
                [Field("lane")] public Lane Lane { get; set; } = Lane.Open;
            }
            [Page] public class Board : KanbanPage<Thing>
            {
                protected override void Build(KanbanBuilder<Thing> k)
                    => k.Column(t => t.Lane).Columns(Lane.Open, (Lane)ExtensibleEnums.Unknown(typeof(Lane), 40)).Title(t => t.Name);
            }
            """);
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors, e => e.Code == MetadataErrorCodes.UnknownEnumValue);
    }

    [Fact]
    public void Implementations_come_from_the_value_the_default_or_the_unknown_value()
    {
        var (baseAssembly, drones) = Load("t.enum6");
        var model = MetadataCompiler.Compile(baseAssembly, drones!);
        var type = Method(baseAssembly);
        var contract = baseAssembly.GetType("IShipping")!;
        string Carrier(object value) => (string)contract.GetMethod("Carrier")!.Invoke(Implementation(model, value, contract), null)!;

        Assert.Equal("walk", Carrier(Value(type, "Pickup")));
        Assert.Equal("truck", Carrier(Value(type, "Courier")));
        Assert.Equal("drone", Carrier(Value(drones!.GetType("DroneShipping")!, "Drone")));
        Assert.Equal("walk", Carrier(Value(drones.GetType("DroneShipping")!, "DeliveryRobot")));
        Assert.Equal("lost", Carrier(model.Enum(type).FromOrdinal(123)));
    }

    [Fact]
    public void Implementations_are_created_with_dependency_injection_and_an_unknown_value_without_one_is_an_error()
    {
        var assembly = DynamicAssembly.Compile("t.enum7", """
            public sealed class Clock { public string Now => "noon"; }
            public interface IGreeting { string Say(); }
            public sealed class Timed(Clock clock) : IGreeting { public string Say() => clock.Now; }
            [Implements(typeof(IGreeting), Default = typeof(Timed))]
            public sealed class Mood : ExtensibleEnum<Mood> { public static readonly Mood Happy = Value(0); }
            [Table("thing")] public class Thing : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; [Field("mood")] public Mood Mood { get; set; } = Mood.Happy; }
            """);
        var model = MetadataCompiler.Compile(assembly);
        var type = assembly.GetType("Mood")!;
        var contract = assembly.GetType("IGreeting")!;
        var services = new ServiceCollection().AddSingleton(assembly.GetType("Clock")!).BuildServiceProvider();
        var greeting = Implementation(model, Value(type, "Happy"), contract, services);
        Assert.Equal("noon", contract.GetMethod("Say")!.Invoke(greeting, null));

        var error = Assert.Throws<TargetInvocationException>(() => Implementation(model, model.Enum(type).FromOrdinal(5), contract, services));
        Assert.IsType<PlatformException>(error.InnerException);
        Assert.Contains("is not installed in this environment", error.InnerException!.Message);
    }

    private static object Implementation(MetadataModel model, object value, Type contract, IServiceProvider? services = null)
    {
        var implementations = new EnumImplementations(model, services ?? ExtensionExecution.EmptyHost);
        return typeof(EnumImplementations).GetMethod(nameof(EnumImplementations.Get))!.MakeGenericMethod(contract).Invoke(implementations, [value])!;
    }

    [Fact]
    public void Enum_values_lists_the_environment_values()
    {
        var assembly = DynamicAssembly.Compile("t.enum8", """
            public sealed class Lane : ExtensibleEnum<Lane> { public static readonly Lane Open = Value(0); [Obsoleted(ObsoleteState.Pending)] public static readonly Lane Old = Value(1); }
            [Table("thing")] public class Thing : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; [Field("lane")] public Lane Lane { get; set; } = Lane.Open; }
            public static class Probe
            {
                public static string All(IEnumValues values) => string.Join(",", values.All<Lane>());
                public static string Parse(IEnumValues values, string text) => values.TryParse<Lane>(text, out var lane) ? lane.Name : "-";
                public static bool Unknown(IEnumValues values) => values.FromOrdinal<Lane>(9).IsUnknown;
            }
            """);
        var values = new EnumValues(MetadataCompiler.Compile(assembly));
        var probe = assembly.GetType("Probe")!;
        Assert.Equal("Open", probe.GetMethod("All")!.Invoke(null, [values]));
        Assert.Equal("Old", probe.GetMethod("Parse")!.Invoke(null, [values, "old"]));
        Assert.Equal("-", probe.GetMethod("Parse")!.Invoke(null, [values, "nope"]));
        Assert.Equal(true, probe.GetMethod("Unknown")!.Invoke(null, [values]));
    }

    [Fact]
    public void Filters_and_the_interface_use_the_environment_values()
    {
        var (baseAssembly, drones) = Load("t.enum9");
        var model = MetadataCompiler.Compile(baseAssembly, drones!);
        var order = model.Tables.Single(t => t.Name == "order");
        var field = order.Field("Method");
        var drone = Value(drones!.GetType("DroneShipping")!, "Drone");

        var node = FilterExpression.Parse("Courier|drone", field.ClrType, field.Enum, DateTimeOffset.UtcNow);
        Assert.NotNull(node);
        Assert.Null(Record.Exception(() => FilterExpression.Validate("50001", field.ClrType, field.Enum)));
        var error = Assert.Throws<FilterSyntaxException>(() => FilterExpression.Parse("Teleport", field.ClrType, field.Enum, DateTimeOffset.UtcNow));
        Assert.Contains("Drone", error.Message);
        Assert.Same(drone, TableQuery.Convert("Drone", field.ClrType, field.Enum));
        Assert.Same(drone, TableQuery.Convert(50000L, field.ClrType, field.Enum));

        Assert.Equal("Drone", FieldDisplay.Text(drone));
        Assert.Equal("Delivery Robot", FieldDisplay.Text(field.Enum!.FindOrdinal(50001)!.Value));
        Assert.Equal(BlazorBlueprint.Primitives.Filtering.FilterFieldType.Enum, FieldDisplay.FilterType(field));
        Assert.Equal(["Pickup", "Courier", "Drone", "DeliveryRobot"], FieldDisplay.Options(field).Select(o => o.Value));
        Assert.Equal("Drone", FieldDisplay.Options(field)[2].Text);
        Assert.Equal(DotFoundry.Pages.FieldControl.Select, FieldControls.Default(field));
        var layout = new DotFoundry.Pages.PageFieldLayout(field.Property, null, DotFoundry.Pages.FieldControl.Badge, null, null, false);
        Assert.Equal(FieldStyle.Ambiguous, FieldDisplay.Style(layout, null, drone));
    }

    [Fact]
    public void The_api_publishes_the_values_as_an_edm_enum_and_reads_them_by_name()
    {
        var (baseAssembly, drones) = Load("t.enum10", extra: """
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "shop", EntityName = "order", EntitySetName = "orders")]
            public class OrderApi : DotFoundry.Pages.ApiPage<Order>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Order> api) { api.Field(o => o.No); api.Field(o => o.Method); }
            }
            """);
        var model = MetadataCompiler.Compile(baseAssembly, drones!);
        var api = ApiModel.For(model, "acme", "shop", "v1.0")!;
        var enumType = api.Edm.SchemaElements.OfType<Microsoft.OData.Edm.IEdmEnumType>().Single(e => e.Name == "shipmentMethod" || e.Name == "ShipmentMethod");
        Assert.Equal(["Pickup", "Courier", "Pigeon", "Drone", "DeliveryRobot"], enumType.Members.Select(m => m.Name));
        Assert.Equal(50000, enumType.Members.Single(m => m.Name == "Drone").Value.Value);

        var property = api.Sets["orders"].Page.Api!.Fields.Single(f => f.Name == "method");
        var drone = Value(drones!.GetType("DroneShipping")!, "Drone");
        Assert.Same(drone, ApiJson.Read(JsonDocument.Parse("\"Drone\"").RootElement, property));
        var invalid = Assert.Throws<FieldValidationException>(() => ApiJson.Read(JsonDocument.Parse("\"Pigeon\"").RootElement, property));
        Assert.Contains("DeliveryRobot", invalid.Message);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            ApiJson.Write(writer, "method", drone);
            writer.WriteEndObject();
        }
        Assert.Equal("{\"method\":\"Drone\"}", Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Same(drone, ApiQuery.Literal("Drone", property.Field.ClrType, property.Field.Enum));
    }

    [Fact]
    public async Task Values_are_stored_as_their_ordinal_and_queried_with_linq_and_filters()
    {
        pg.SkipIfUnavailable();
        var (baseAssembly, drones) = Load("acme.enumdb");
        var model = MetadataCompiler.Compile(baseAssembly, drones!);
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var order = model.Tables.Single(t => t.Name == "order");
        var type = Method(baseAssembly);
        var drone = Value(drones!.GetType("DroneShipping")!, "Drone");
        var courier = Value(type, "Courier");
        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        await service.SaveAsync(order, Row(order, ("No", "O1")), null);
        await service.SaveAsync(order, Row(order, ("No", "O2"), ("Method", courier), ("Fallback", drone)), null);
        await service.SaveAsync(order, Row(order, ("No", "O3"), ("Method", drone)), null);

        await using (var context = pg.CreateContext(model))
        {
            var columns = await context.Database.SqlQueryRaw<string>(
                "SELECT data_type || ':' || is_nullable || ':' || column_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'acme_enumdb' AND table_name = 'order' AND column_name IN ('method', 'fallback') ORDER BY column_name").ToListAsync();
            Assert.Equal(["integer:YES:fallback", "integer:NO:method"], columns);
            var stored = await context.Database.SqlQueryRaw<int>("SELECT method AS \"Value\" FROM acme_enumdb.\"order\" ORDER BY no").ToListAsync();
            Assert.Equal([0, 1, 50000], stored);
        }

        async Task<string[]> Orders(string property, string filter)
            => [.. (await service.ListAsync(order, new ListQuery { Filters = [ListFilter.Of(property, filter)], Sort = [new ListSort("No")] })).Items.Select(i => (string)order.Field("No").GetValue(i)!)];

        Assert.Equal(["O3"], await Orders("Method", "Drone"));
        Assert.Equal(["O2", "O3"], await Orders("Method", "courier|50000"));
        Assert.Equal(["O1", "O2"], await Orders("Method", "<>Drone"));
        Assert.Equal(["O2"], await Orders("Fallback", "Drone"));
        Assert.Equal(["O1", "O3"], await Orders("Fallback", "''"));
        Assert.Equal(["O2", "O3"], (await service.ListAsync(order, new ListQuery { Filters = [new ListFilter("Method", ListOperator.NotEquals, "Pickup")], Sort = [new ListSort("No")] }))
            .Items.Select(i => (string)order.Field("No").GetValue(i)!));

        // Lo que se lee es la misma instancia que declara el campo, así que == compara valores (también en LINQ).
        var read = await service.FindAsync(order, (await service.ListAsync(order, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "O3")] })).Items.Single().SystemId);
        Assert.Same(drone, order.Field("Method").GetValue(read!.Entity));
        var query = typeof(ExtensibleEnumTests).GetMethod(nameof(CountWhere), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(order.ClrType, type);
        await using (var context = pg.CreateContext(model))
        {
            Assert.Equal(1, query.Invoke(null, [context, order.Field("Method").Property, drone]));
            Assert.Equal(1, query.Invoke(null, [context, order.Field("Method").Property, courier]));
            Assert.Equal(0, query.Invoke(null, [context, order.Field("Method").Property, Value(type, "Pigeon")]));
        }

        // Desinstalada la extensión de los drones, la fila sigue ahí con un valor desconocido que se lee y se vuelve a guardar igual.
        var alone = MetadataCompiler.Compile(baseAssembly);
        var aloneOrder = alone.Tables.Single(t => t.Name == "order");
        var aloneService = new TableService(new Factory(pg, alone), TimeProvider.System);
        var row = await aloneService.FindAsync(aloneOrder, read.Entity.SystemId);
        var unknown = (IExtensibleEnum)aloneOrder.Field("Method").GetValue(row!.Entity)!;
        Assert.True(unknown.IsUnknown);
        Assert.Equal(50000, unknown.Ordinal);
        Assert.Equal("50000", FieldDisplay.Text(unknown));
        Assert.Equal(["O3"], [.. (await aloneService.ListAsync(aloneOrder, new ListQuery { Filters = [ListFilter.Of("Method", "50000")] })).Items.Select(i => (string)aloneOrder.Field("No").GetValue(i)!)]);
        aloneOrder.Field("Fallback").Property.SetValue(row.Entity, courier);
        await aloneService.SaveAsync(aloneOrder, row.Entity, row.Version);
        await using (var context = pg.CreateContext(alone))
            Assert.Equal(50000, await context.Database.SqlQueryRaw<int>("SELECT method AS \"Value\" FROM acme_enumdb.\"order\" WHERE no = 'O3'").SingleAsync());
    }

    private static int CountWhere<TEntity, TEnum>(PlatformDbContext context, PropertyInfo property, TEnum value) where TEntity : TableEntity
    {
        var row = System.Linq.Expressions.Expression.Parameter(typeof(TEntity), "row");
        var body = System.Linq.Expressions.Expression.Equal(System.Linq.Expressions.Expression.Property(row, property), System.Linq.Expressions.Expression.Constant(value, typeof(TEnum)));
        return context.Set<TEntity>().Count(System.Linq.Expressions.Expression.Lambda<Func<TEntity, bool>>(body, row));
    }

    private static TableEntity Row(TableMetadata table, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(table);
        foreach (var (property, value) in values)
            table.Field(property).Property.SetValue(entity, value);
        return entity;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }

    private sealed class ResolvingLoadContext(Assembly dependency) : System.Runtime.Loader.AssemblyLoadContext("enums", isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == dependency.GetName().Name ? dependency : null;
    }
}
