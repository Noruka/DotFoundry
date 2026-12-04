#pragma warning disable EF1002, EF1003 // el esquema y los valores salen de los metadatos de la prueba
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Propiedades de campo de la tabla (12/11/2026): <c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c>,
/// <c>[DecimalPlaces]</c> y <c>[BlankZero]</c> (<c>DF0130</c>–<c>DF0134</c>), comprobadas al validar y al guardar desde cualquier camino.
/// </summary>
public class FieldRulesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("item")] public class Item : TableEntity
        {
            [Key, MaxLength(10), NotBlank, Field("no")] public string No { get; set; } = "";
            [MaxLength(5), NotBlank, Field("name")] public string Name { get; set; } = "";
            [MaxLength(30), Field("city")] public string? City { get; set; }
            [DecimalPlaces(2, 2), MinValue(0), BlankZero, Field("price")] public decimal Price { get; set; }
            [MinValue(1), MaxValue(31), Field("day")] public int Day { get; set; } = 1;
            [DecimalPlaces(0, 5), MaxValue("100"), Field("discount")] public decimal Discount { get; set; }
            [MinValue("2020-01-01"), Field("since")] public System.DateOnly? Since { get; set; }
        }

        [ExtendsTable(typeof(Item), Name = "item_color")] public class ItemColor : TableExtension<Item>
        {
            [MaxLength(3), Field("color")] public string Color { get; set; } = "";
        }
        """;

    private static TableMetadata Item(MetadataModel model) => model.Tables.Single(t => t.Name == "item" && !t.IsExtension);

    [Fact]
    public void The_compiler_reads_the_rules_with_limits_in_the_field_type()
    {
        var table = Item(MetadataCompiler.Compile(DynamicAssembly.Compile("t.rules1", Source)));
        Assert.Equal(5, table.Field("Name").MaxLength);
        Assert.True(table.Field("Name").NotBlank);
        Assert.Equal(0m, table.Field("Price").MinValue);
        Assert.Equal(new FieldDecimals(2, 2), table.Field("Price").DecimalPlaces);
        Assert.True(table.Field("Price").BlankZero);
        Assert.Equal(1, table.Field("Day").MinValue);
        Assert.Equal(31, table.Field("Day").MaxValue);
        Assert.Equal(100m, table.Field("Discount").MaxValue);
        Assert.Equal(new DateOnly(2020, 1, 1), table.Field("Since").MinValue);
        Assert.Equal("#,##0.00###", new FieldDecimals(2, 5).Format);
        Assert.Equal("0.00###", new FieldDecimals(2, 5).InputFormat);
        Assert.Equal("#,##0", new FieldDecimals(0, 0).Format);
    }

    [Theory]
    [InlineData("[MaxLength(10), Field(\"x\")] public int X { get; set; }", MetadataErrorCodes.InvalidMaxLength)]
    [InlineData("[MaxLength(0), Field(\"x\")] public string X { get; set; } = \"\";", MetadataErrorCodes.InvalidMaxLength)]
    [InlineData("[MinValue(0), Field(\"x\")] public string X { get; set; } = \"\";", MetadataErrorCodes.InvalidValueLimit)]
    [InlineData("[MinValue(1.5), Field(\"x\")] public int X { get; set; }", MetadataErrorCodes.InvalidValueLimit)]
    [InlineData("[MaxValue(\"abc\"), Field(\"x\")] public decimal X { get; set; }", MetadataErrorCodes.InvalidValueLimit)]
    [InlineData("[MinValue(10), MaxValue(5), Field(\"x\")] public int X { get; set; }", MetadataErrorCodes.InvalidValueLimit)]
    [InlineData("[DecimalPlaces(2, 2), Field(\"x\")] public int X { get; set; }", MetadataErrorCodes.InvalidDecimalPlaces)]
    [InlineData("[DecimalPlaces(3, 2), Field(\"x\")] public decimal X { get; set; }", MetadataErrorCodes.InvalidDecimalPlaces)]
    [InlineData("[NotBlank, Field(\"x\")] public int X { get; set; }", MetadataErrorCodes.InvalidFieldRule)]
    [InlineData("[BlankZero, Field(\"x\")] public string X { get; set; } = \"\";", MetadataErrorCodes.InvalidFieldRule)]
    public void Rules_on_the_wrong_type_or_with_wrong_values_are_errors(string property, string code)
    {
        var assembly = DynamicAssembly.Compile("t.rules2", $$"""
            [Table("thing")] public class Thing : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; {{property}} }
            """);
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors, e => e.Code == code);
    }

    [Fact]
    public void A_page_range_outside_the_table_limits_is_WK0134()
    {
        var assembly = DynamicAssembly.Compile("t.rules3", Source + """
            [Page] public class ItemCard : DotFoundry.Pages.CardPage<Item>
            {
                protected override void Build(DotFoundry.Pages.CardBuilder<Item> card)
                    => card.Group("General", g => g.Field(i => i.Day).Control(DotFoundry.Pages.FieldControl.Slider).Range(0, 31));
            }
            """);
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors, e => e.Code == MetadataErrorCodes.PageRangeOutsideTable);
    }

    [Fact]
    public void Apply_rounds_and_rejects_with_the_business_central_messages()
    {
        var table = Item(MetadataCompiler.Compile(DynamicAssembly.Compile("t.rules4", Source)));
        Assert.Equal("ABCDE", FieldRules.Apply(table.Field("Name"), "ABCDE"));
        var tooLong = Assert.Throws<FieldValidationException>(() => FieldRules.Apply(table.Field("Name"), "ABCDEF"));
        Assert.Equal("Name", tooLong.FieldName);
        Assert.Equal("The length of the string is 6, but it must be less than or equal to 5 characters. Value: ABCDEF", tooLong.Message);
        Assert.Equal("Name must have a value.", Assert.Throws<FieldValidationException>(() => FieldRules.Apply(table.Field("Name"), "  ")).Message);
        Assert.Null(FieldRules.Apply(table.Field("City"), null));

        Assert.Equal(12.35m, FieldRules.Apply(table.Field("Price"), 12.345m));
        Assert.Equal(0m, FieldRules.Apply(table.Field("Price"), 0m));
        Assert.Contains("too small", Assert.Throws<FieldValidationException>(() => FieldRules.Apply(table.Field("Price"), -1m)).Message);
        Assert.Contains("too large", Assert.Throws<FieldValidationException>(() => FieldRules.Apply(table.Field("Day"), 32)).Message);
        Assert.Equal(31, FieldRules.Apply(table.Field("Day"), 31));
        Assert.Throws<FieldValidationException>(() => FieldRules.Apply(table.Field("Discount"), 100.00001m));
        Assert.Equal(100m, FieldRules.Apply(table.Field("Discount"), 100.000004m));
        Assert.Throws<FieldValidationException>(() => FieldRules.Apply(table.Field("Since"), new DateOnly(2019, 12, 31)));
        Assert.Null(FieldRules.Apply(table.Field("Since"), null));
    }

    [Fact]
    public async Task Saving_from_any_path_checks_the_rules_before_postgres()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.rules5", Source));
        var table = Item(model);
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var service = new TableService(new Factory(pg, model), TimeProvider.System);

        // Como la ficha o la API: el error es del campo y no se escribe nada.
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => service.SaveAsync(table, Row(table, "I1", "TOOLONG"), null));
        Assert.Equal("Name", error.FieldName);
        Assert.Empty((await service.ListAsync(table, new ListQuery())).Items);

        // Los decimales se redondean al guardar.
        var row = Row(table, "I1", "Bolt");
        table.Field("Price").SetValue(row, 1.005m);
        var saved = await service.SaveAsync(table, row, null);
        Assert.Equal(1.01m, table.Field("Price").GetValue((await service.FindAsync(table, saved.Entity.SystemId))!.Entity));

        // Desde código (IDataContext / SaveChanges): el interceptor lo comprueba también, en la fila y en su extensión.
        await using (var context = pg.CreateContext(model))
        {
            var item = Row(table, "I2", "Nut");
            table.Field("Day").SetValue(item, 40);
            context.Add(item);
            Assert.Equal("Day", (await Assert.ThrowsAsync<FieldValidationException>(() => context.SaveChangesAsync())).FieldName);
        }
        await using (var context = pg.CreateContext(model))
        {
            var item = Row(table, "I3", "Nut");
            var color = table.Extensions.Single().ClrType;
            var extension = (TableExtension)Activator.CreateInstance(color)!;
            color.GetProperty("Color")!.SetValue(extension, "Green");
            item.AttachExtension(extension);
            context.Add(item);
            Assert.Equal("ItemColor.Color", (await Assert.ThrowsAsync<FieldValidationException>(() => context.SaveChangesAsync())).FieldName);
        }
    }

    [Fact]
    public async Task An_old_row_that_breaks_a_new_rule_can_still_change_its_other_fields()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.rules6", Source));
        var table = Item(model);
        await using (var context = pg.CreateContext(model))
        {
            await pg.Synchronizer(context).SynchronizeAsync();
            // Una fila de antes de [NotBlank]: el nombre en blanco, escrito por SQL.
            await context.Database.ExecuteSqlRawAsync(
                $"INSERT INTO \"{table.Schema}\".item (company_name, no, name, price, day, discount, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) " +
                $"VALUES ('{PostgresFixture.Company}', 'OLD', '', 0, 1, 0, gen_random_uuid(), now(), '{Guid.Empty}', now(), '{Guid.Empty}')");
        }
        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var old = (await service.ListAsync(table, new ListQuery())).Items.Single();
        var found = (await service.FindAsync(table, old.SystemId))!;
        table.Field("City").SetValue(found.Entity, "Oslo");
        var changed = await service.SaveAsync(table, found.Entity, found.Version);

        // Tocar el campo que incumple la regla sí la comprueba.
        table.Field("Name").SetValue(changed.Entity, " ");
        Assert.Equal("Name", (await Assert.ThrowsAsync<FieldValidationException>(() => service.SaveAsync(table, changed.Entity, changed.Version))).FieldName);
    }

    [Fact]
    public async Task A_text_longer_than_its_column_is_a_readable_error_not_postgres_22001()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.rules7", Source));
        var table = Item(model);
        await using (var context = pg.CreateContext(model))
        {
            await pg.Synchronizer(context).SynchronizeAsync();
            // Una columna más corta que su [MaxLength] (alguien la cambió a mano): FieldRules la deja pasar y PostgreSQL no.
            await context.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table.Schema}\".item ALTER COLUMN city TYPE varchar(3)");
        }
        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var row = Row(table, "I1", "Bolt");
        table.Field("City").SetValue(row, "Bergen");
        var error = await Assert.ThrowsAsync<PlatformException>(() => service.SaveAsync(table, row, null));
        Assert.IsNotType<FieldValidationException>(error);
        Assert.Equal("A text value is too long for its field in Item.", error.Message);

        // Con un valor que sí supera su [MaxLength], el error va al campo.
        table.Field("Name").SetValue(row, "TOOLONG");
        Assert.Equal("Name", Assert.IsType<FieldValidationException>(TableService.TooLong(table, row)).FieldName);
    }

    private static TableEntity Row(TableMetadata table, string no, string name)
    {
        var row = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        table.Field("No").SetValue(row, no);
        table.Field("Name").SetValue(row, name);
        return row;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
