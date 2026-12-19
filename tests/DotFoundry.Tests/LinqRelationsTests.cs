using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Relations declared with <see cref="ITableRelations{TEntity}"/>: any target field (unique or not), composite foreign
/// keys completed by the row, <c>Where</c> parts that are not simple comparisons, lookup-only relations, branches added by
/// a table extension, and DF0185–DF0187.
/// </summary>
public class LinqRelationsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Source = """
        namespace Lr;
        using System.Linq;

        public sealed class LineType : ExtensibleEnum<LineType>
        {
            public static readonly LineType Item = Value(0);
            public static readonly LineType Resource = Value(1);
            public static readonly LineType Text = Value(2);
        }

        [Table("item"), Caption("Item"), Index(nameof(SearchName))]
        public class Item : TableEntity
        {
            [Key, MaxLength(10)] public string No { get; set; } = "";
            [MaxLength(30)] public string SearchName { get; set; } = "";
            [MaxLength(10)] public string Category { get; set; } = "";
            public bool Blocked { get; set; }
        }

        [Table("item_variant"), Caption("Item Variant")]
        public class ItemVariant : TableEntity
        {
            [Key, MaxLength(10)] public string ItemNo { get; set; } = "";
            [Key, MaxLength(10)] public string Code { get; set; } = "";
        }

        [Table("resource"), Caption("Resource")]
        public class Resource : TableEntity
        {
            [Key, MaxLength(10)] public string No { get; set; } = "";
        }

        [Table("line"), Caption("Line")]
        public class Line : TableEntity, ITableRelations<Line>
        {
            [Key, AutoIncrement] public int EntryNo { get; set; }
            public LineType Type { get; set; } = LineType.Item;
            [MaxLength(10)] public string? No { get; set; }
            [MaxLength(10)] public string? VariantCode { get; set; }
            [MaxLength(30)] public string? SearchName { get; set; }
            [MaxLength(10)] public string? Hint { get; set; }
            [MaxLength(10)] public string? Category { get; set; }

            public static void Relations(RelationBuilder<Line> r)
            {
                r.Field(x => x.No).When(x => x.Type == LineType.Item).To<Item>()
                    .Where((x, i) => !i.Blocked && (i.Category == "A" || new[] { "B", "C" }.Contains(i.Category))).Extensible();
                r.Field(x => x.VariantCode).To<ItemVariant>(v => v.Code).Where((x, v) => v.ItemNo == x.No).OnDelete(RelationDelete.SetNull);
                r.Field(x => x.SearchName).To<Item>(i => i.SearchName);
                r.Field(x => x.Hint).To<Item>().LookupOnly();
                r.Field(x => x.Category).To<Item>(i => i.Category).OnDelete(RelationDelete.None);
            }
        }

        [ExtendsTable(typeof(Line), Name = "line_resource")]
        public class LineResource : TableExtension<Line>, ITableRelations<LineResource>
        {
            [MaxLength(10)] public string Note { get; set; } = "";

            public static void Relations(RelationBuilder<LineResource> r)
                => r.Base<Line>().Field(x => x.No).When(x => x.Type == LineType.Resource).To<Resource>();
        }
        """;

    private static readonly Assembly Package = DynamicAssembly.Compile("t.lr", Source, "Lr");
    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static TableMetadata Items => Model.Tables.Single(t => t.Name == "item");
    private static TableMetadata Variants => Model.Tables.Single(t => t.Name == "item_variant");
    private static TableMetadata Resources => Model.Tables.Single(t => t.Name == "resource");
    private static TableMetadata Lines => Model.Tables.Single(t => t.Name == "line");

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TableEntity Row(TableMetadata table, params (string Field, object? Value)[] values)
    {
        var row = EntityTools.New(table);
        foreach (var (field, value) in values) table.Field(field).SetValue(row, value);
        return row;
    }

    private static object Type(string name) => Package.GetType("Lr.LineType")!.GetField(name)!.GetValue(null)!;

    private async Task SeedAsync()
    {
        await using var db = pg.CreateContext(Model);
        await db.Database.ExecuteSqlRawAsync("delete from t_lr.line; delete from t_lr.item_variant; delete from t_lr.item; delete from t_lr.resource");
        db.Add(Row(Items, ("No", "I1"), ("SearchName", "BOLT"), ("Category", "A")));
        db.Add(Row(Items, ("No", "I2"), ("SearchName", "BOLT"), ("Category", "B")));
        db.Add(Row(Items, ("No", "I3"), ("SearchName", "NUT"), ("Category", "Z")));
        db.Add(Row(Items, ("No", "I4"), ("SearchName", "SCREW"), ("Category", "A"), ("Blocked", true)));
        db.Add(Row(Variants, ("ItemNo", "I1"), ("Code", "RED")));
        db.Add(Row(Variants, ("ItemNo", "I2"), ("Code", "BLUE")));
        db.Add(Row(Resources, ("No", "R1")));
        await db.SaveChangesAsync();
    }

    private async Task<string> SaveLineAsync(params (string Field, object? Value)[] values)
    {
        await using var db = pg.CreateContext(Model);
        db.Add(Row(Lines, values));
        try
        {
            await db.SaveChangesAsync();
            return "ok";
        }
        catch (FieldValidationException e)
        {
            return $"{e.FieldName}: {e.Message}";
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23503" } fk)
        {
            return $"fk {fk.ConstraintName}";
        }
    }

    [Fact]
    public void The_model_resolves_targets_keys_and_branches()
    {
        var no = Lines.Field("No");
        Assert.True(no.HasConditionalRelations);
        Assert.Equal([Items, Resources], no.Relations.Select(r => r.Table));
        var item = no.Relations[0];
        Assert.Equal("Blocked=False", item.Filters.Single().ToString());
        Assert.NotNull(item.Residual);
        Assert.Equal([Lines.Field("Type")], item.WhenFields);

        var variant = Lines.Field("VariantCode").Relation!;
        Assert.True(variant.IsUnique);
        Assert.True(variant.HasForeignKey);
        Assert.False(variant.IsChecked);
        Assert.Equal([(Lines.Field("No"), Variants.Field("ItemNo"))], variant.KeyFields);

        var search = Lines.Field("SearchName").Relation!;
        Assert.False(search.IsUnique);
        Assert.False(search.HasForeignKey);
        Assert.True(search.IsChecked);
        Assert.True(search.ChecksDelete);

        var hint = Lines.Field("Hint").Relation!;
        Assert.False(hint.HasForeignKey);
        Assert.False(hint.IsChecked);
        Assert.False(Lines.Field("Category").Relation!.ChecksDelete);

        Assert.Equal(["No", "SearchName", "Category"], Lines.CheckedRelations.Select(f => f.Property.Name));
        Assert.Equal(["No", "SearchName"], Items.ConditionalReferences.Where(r => r.Relation.ChecksDelete).Select(r => r.Field.Property.Name));

        var line = Row(Lines, ("Type", Type("Resource")));
        Assert.Same(no.Relations[1], RelationChecks.RelationFor(no, line));
        Lines.Field("Type").SetValue(line, Type("Text"));
        Assert.Null(RelationChecks.RelationFor(no, line));

        // Category has no index: every save reads the item table for it.
        Assert.Contains(Model.Warnings, w => w.Code == MetadataErrorCodes.UnindexedRelationTarget && w.Message.Contains("Item.Category"));
        Assert.DoesNotContain(Model.Warnings, w => w.Message.Contains("Item.SearchName"));
    }

    [Fact]
    public void The_dropdown_gets_the_simple_filters_and_the_rest_as_a_condition()
    {
        var relation = Lines.Field("No").Relations[0];
        var line = Row(Lines, ("Type", Type("Item")));
        Assert.Equal([new ListFilter("Blocked", ListOperator.IsFalse)], RelationChecks.TargetFilters(relation, line));
        var condition = RelationChecks.TargetCondition(relation, line)!;
        var parameter = System.Linq.Expressions.Expression.Parameter(Items.ClrType, "e");
        var test = System.Linq.Expressions.Expression.Lambda(condition(parameter, null), parameter).Compile();
        bool Accepts(string category) => (bool)test.DynamicInvoke(Row(Items, ("Category", category)))!;
        Assert.True(Accepts("A"));
        Assert.True(Accepts("C"));
        Assert.False(Accepts("Z"));

        var variant = Lines.Field("VariantCode").Relation!;
        Assert.Equal([new ListFilter("ItemNo", ListOperator.Equals, "I1")], RelationChecks.TargetFilters(variant, Row(Lines, ("No", "I1"))));
        Assert.Equal([new ListFilter("ItemNo", ListOperator.IsEmpty)], RelationChecks.TargetFilters(variant, Row(Lines)));
    }

    [Fact]
    public async Task Saving_checks_any_field_and_the_whole_where()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Item")), ("No", "I1")));
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Item")), ("No", "I2")));
        Assert.Equal("No: Item 'I3' does not meet the filter Blocked=No, (Category=A or Category in (B, C)).", await SaveLineAsync(("Type", Type("Item")), ("No", "I3")));
        Assert.StartsWith("No: Item 'I4' does not meet the filter Blocked=No", await SaveLineAsync(("Type", Type("Item")), ("No", "I4")));
        // The branch a table extension added.
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Resource")), ("No", "R1")));
        Assert.Equal("No: 'I1' does not exist in Resource.", await SaveLineAsync(("Type", Type("Resource")), ("No", "I1")));
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Text")), ("No", "anything")));

        // Not unique: some row with that value is enough.
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Text")), ("SearchName", "BOLT")));
        Assert.Equal("SearchName: 'WASHER' does not exist in Item.", await SaveLineAsync(("Type", Type("Text")), ("SearchName", "WASHER")));

        // Composite foreign key: the variant must exist for the line's item.
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Item")), ("No", "I1"), ("VariantCode", "RED")));
        Assert.Equal("fk fk_line_variant_code", await SaveLineAsync(("Type", Type("Item")), ("No", "I2"), ("VariantCode", "RED")));

        // Lookup only: nothing is checked.
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Text")), ("Hint", "NOPE")));
    }

    [Fact]
    public async Task Deleting_the_last_row_with_a_referenced_value_is_blocked()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Text")), ("SearchName", "BOLT"), ("Category", "Z")));
        var tables = new TableService(new Factory(pg, Model), TimeProvider.System);
        async Task<Guid> IdAsync(string no)
        {
            await using var db = pg.CreateContext(Model);
            return (await db.Query(Items).AsNoTracking().FirstAsync(i => ((string)EF.Property<string>(i, "No")) == no)).SystemId;
        }
        // I1 and I2 share BOLT: deleting one keeps the reference valid; the last one is blocked.
        Assert.Equal(1, await tables.DeleteAsync(Items, [await IdAsync("I1")]));
        var error = await Assert.ThrowsAsync<PlatformException>(async () => await tables.DeleteAsync(Items, [await IdAsync("I2")]));
        Assert.Equal("The row cannot be deleted because Line rows still refer to it (Search Name).", error.Message);
        // Category uses OnDelete None: I3 (the only Z) can go.
        Assert.Equal(1, await tables.DeleteAsync(Items, [await IdAsync("I3")]));

        // Changing the value of the last row that has it is blocked the same way.
        await using var change = pg.CreateContext(Model);
        var last = await change.Query(Items).FirstAsync(i => ((string)EF.Property<string>(i, "No")) == "I2");
        Items.Field("SearchName").SetValue(last, "BOLTS");
        await Assert.ThrowsAsync<PlatformException>(() => change.SaveChangesAsync());
    }

    [Fact]
    public async Task The_composite_foreign_key_only_empties_the_relation_field()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        Assert.Equal("ok", await SaveLineAsync(("Type", Type("Item")), ("No", "I1"), ("VariantCode", "RED")));
        await using var db = pg.CreateContext(Model);
        var definition = await Scalar(db, "select pg_get_constraintdef(oid) from pg_constraint where conname = 'fk_line_variant_code'");
        Assert.Contains("FOREIGN KEY (company_name, no, variant_code) REFERENCES t_lr.item_variant(company_name, item_no, code)", definition);
        Assert.Contains("ON DELETE SET NULL (variant_code)", definition);
        await db.Database.ExecuteSqlRawAsync("delete from t_lr.item_variant where code = 'RED'");
        Assert.Equal("I1:", await Scalar(db, "select no || ':' || coalesce(variant_code, '') from t_lr.line where variant_code is null and no = 'I1'"));
    }

    private static async Task<string?> Scalar(PlatformDbContext db, string sql)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (string?)await command.ExecuteScalarAsync();
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
