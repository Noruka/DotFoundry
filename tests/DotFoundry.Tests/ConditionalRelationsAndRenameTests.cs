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
/// Conditional and filtered relations, and renaming records: the relation that applies to each row, the check on save
/// and delete, renaming with <c>ON UPDATE CASCADE</c> foreign keys and the conditional relations that follow it, and
/// errors DF0180–DF0184.
/// </summary>
public class ConditionalRelationsAndRenameTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Source = """
        namespace Rel;
        using System.Threading;
        using System.Threading.Tasks;

        public enum PartyType { None, Customer, Vendor }

        [Table("customer"), Caption("Customer")]
        public class Customer : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
            [Field("blocked")] public bool Blocked { get; set; }
            [MaxLength(10), Field("group_code")] public string GroupCode { get; set; } = "";
        }

        [Table("vendor"), Caption("Vendor")]
        public class Vendor : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";

            public override async Task OnRenameAsync(IDataContext data, CancellationToken cancellationToken)
            {
                var old = await data.OriginalAsync(this, cancellationToken);
                if (No == "STOP") throw new PlatformException("Not that name.");
                data.Add(new RenameLog { Text = old!.No + "->" + No });
            }
        }

        [Table("rename_log")]
        public class RenameLog : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [MaxLength(40), Field("text")] public string Text { get; set; } = "";
        }

        [Table("entry"), Caption("Entry")]
        public class Entry : TableEntity, ITableRelations<Entry>
        {
            public static void Relations(RelationBuilder<Entry> r)
            {
                r.Field(x => x.PartyNo).When(x => x.PartyType == PartyType.Customer).To<Customer>().Where(c => !c.Blocked);
                r.Field(x => x.PartyNo).When(x => x.PartyType == PartyType.Vendor).To<Vendor>();
                r.Field(x => x.CustomerNo).To<Customer>().Where((x, c) => c.GroupCode == x.GroupCode);
            }

            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [Field("party_type")] public PartyType PartyType { get; set; }

            [MaxLength(10), Field("party_no")]
            public string? PartyNo { get; set; }

            [MaxLength(10), Field("group_code")] public string GroupCode { get; set; } = "";

            [MaxLength(10), Field("customer_no")]
            public string? CustomerNo { get; set; }
        }
        """;

    private static readonly Assembly Package = DynamicAssembly.Compile("t.rel", Source, "Rel");
    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static TableMetadata Customers => Model.Tables.Single(t => t.Name == "customer");
    private static TableMetadata Vendors => Model.Tables.Single(t => t.Name == "vendor");
    private static TableMetadata Entries => Model.Tables.Single(t => t.Name == "entry");
    private static TableMetadata Logs => Model.Tables.Single(t => t.Name == "rename_log");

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

    private static object PartyType(string name) => Enum.Parse(Package.GetType("Rel.PartyType")!, name);

    private async Task SeedAsync()
    {
        await using var db = pg.CreateContext(Model);
        await db.Database.ExecuteSqlRawAsync("delete from t_rel.entry; delete from t_rel.customer; delete from t_rel.vendor; delete from t_rel.rename_log");
        db.Add(Row(Customers, ("No", "C1"), ("GroupCode", "G1")));
        db.Add(Row(Customers, ("No", "C2"), ("GroupCode", "G2")));
        db.Add(Row(Customers, ("No", "CB"), ("Blocked", true)));
        db.Add(Row(Vendors, ("No", "V1")));
        db.Add(Row(Vendors, ("No", "C1")));
        await db.SaveChangesAsync();
    }

    private async Task<string> SaveEntryAsync(string type, string? partyNo, string group = "", string? customerNo = null)
    {
        await using var db = pg.CreateContext(Model);
        db.Add(Row(Entries, ("PartyType", PartyType(type)), ("PartyNo", partyNo), ("GroupCode", group), ("CustomerNo", customerNo)));
        try
        {
            await db.SaveChangesAsync();
            return "ok";
        }
        catch (FieldValidationException e)
        {
            return $"{e.FieldName}: {e.Message}";
        }
    }

    private async Task<List<string>> EntriesAsync()
    {
        await using var db = pg.CreateContext(Model);
        var rows = await db.Query(Entries).AsNoTracking().ToListAsync();
        return [.. rows.Select(r => $"{Entries.Field("PartyType").GetValue(r)}:{Entries.Field("PartyNo").GetValue(r)}:{Entries.Field("CustomerNo").GetValue(r)}").Order()];
    }

    [Fact]
    public void The_model_has_conditional_and_filtered_relations()
    {
        var party = Entries.Field("PartyNo");
        Assert.Null(party.Relation);
        Assert.True(party.HasConditionalRelations);
        Assert.Equal([Customers, Vendors], party.Relations.Select(r => r.Table));
        Assert.All(party.Relations, r => Assert.False(r.HasForeignKey));
        Assert.Equal([Entries.Field("PartyType")], party.Relations[0].WhenFields);
        Assert.Equal("Blocked=False", party.Relations[0].Filters.Single().ToString());

        var customer = Entries.Field("CustomerNo");
        Assert.NotNull(customer.Relation);
        Assert.True(customer.Relation!.HasForeignKey);
        Assert.Equal("GroupCode=FIELD(GroupCode)", customer.Relation.Filters.Single().ToString());
        Assert.Equal(["PartyNo", "CustomerNo"], Entries.CheckedRelations.Select(f => f.Property.Name));
        Assert.DoesNotContain(Entries.Relations, f => f.Property.Name == "PartyNo");

        Assert.Equal([party], Customers.ConditionalReferences.Select(r => r.Field));
        Assert.Equal([party], Vendors.ConditionalReferences.Select(r => r.Field));
        Assert.True(Customers.AllowRename);
        Assert.False(Entries.AllowRename);
        Assert.False(Logs.AllowRename);

        var entry = Row(Entries, ("PartyType", PartyType("Vendor")));
        Assert.Same(party.Relations[1], RelationChecks.RelationFor(party, entry));
        Entries.Field("PartyType").SetValue(entry, PartyType("None"));
        Assert.Null(RelationChecks.RelationFor(party, entry));
    }

    [Theory]
    [InlineData("r.Field(x => x.Ref).When(x => x.Name.Length > 1).To<C>();", MetadataErrorCodes.InvalidRelationCondition)]
    [InlineData("r.Field(x => x.Ref).When(x => x.Ref == \"X\").To<C>();", MetadataErrorCodes.InvalidRelationCondition)]
    [InlineData("r.Field(x => x.Ref).When(x => x.Kind.ToString() == \"A\").To<C>();", MetadataErrorCodes.InvalidRelationCondition)]
    [InlineData("r.Field(x => x.Ref).When(x => x.Calc != \"\").To<C>();", MetadataErrorCodes.InvalidRelationCondition)]
    [InlineData("r.Field(x => x.Ref).To<C>().Where((x, c) => c.Name.ToUpper() == x.Name);", MetadataErrorCodes.InvalidRelationFilter)]
    [InlineData("r.Field(x => x.Ref).To<C>().Where((x, c) => Check(c));", MetadataErrorCodes.InvalidRelationFilter)]
    [InlineData("r.Field(x => x.Ref).To<C>(); r.Field(x => x.Ref).To<D>();", MetadataErrorCodes.AmbiguousRelations)]
    [InlineData("r.Field(x => x.Ref).When(x => x.Kind == K.A).To<C>().OnDelete(RelationDelete.Cascade);", MetadataErrorCodes.InvalidConditionalRelation)]
    [InlineData("r.Field(x => x.Ref).To<C>(c => c.Name).OnDelete(RelationDelete.SetNull);", MetadataErrorCodes.InvalidConditionalRelation)]
    [InlineData("r.Field(x => x.Ref).To<C>().OnDelete(RelationDelete.None);", MetadataErrorCodes.InvalidConditionalRelation)]
    [InlineData("r.Field(x => x.Ref);", MetadataErrorCodes.InvalidRelationDeclaration)]
    [InlineData("r.Field(x => x.Calc).To<C>();", MetadataErrorCodes.InvalidRelationDeclaration)]
    [InlineData("r.Field(x => x.Name).To<C>();", MetadataErrorCodes.InvalidRelationDeclaration)]
    [InlineData("r.Field(x => x.Ref).To<C>().Extensible();", MetadataErrorCodes.InvalidAddedRelation)]
    [InlineData("r.Base<C>().Field(x => x.Name).When(x => x.No == \"A\").To<D>();", MetadataErrorCodes.InvalidRelationDeclaration)]
    public void Wrong_relations_are_reported(string relations, string code)
    {
        var source = $$"""
            public enum K { A, B }
            [Table("c")] public class C : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; }
            [Table("d")] public class D : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; }
            [Table("t")] public class T : TableEntity, ITableRelations<T>
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [Field("kind")] public K Kind { get; set; }
                [Field("amount")] public decimal Amount { get; set; }
                [MaxLength(10), Field("name"), TableRelation(typeof(D))] public string Name { get; set; } = "";
                [MaxLength(10), Field("ref")] public string? Ref { get; set; }
                public string Calc => Name + "!";
                private static bool Check(C c) => c.No != "";
                public static void Relations(RelationBuilder<T> r) { {{relations}} }
            }
            """;
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.relbad", source))).Errors;
        Assert.Contains(errors, e => e.Code == code);
    }

    [Theory]
    [InlineData("[Table(\"t\", AllowRename = true)] public class T : TableEntity { [Key, AutoIncrement, Field(\"no\")] public int No { get; set; } }")]
    [InlineData("[Table(\"t\", AllowRename = true)] public class T : TableEntity { [Field(\"name\")] public string Name { get; set; } = \"\"; }")]
    [InlineData("[Table(\"t\", AllowRename = true)] public class T : SetupTable { [Field(\"name\")] public string Name { get; set; } = \"\"; }")]
    public void AllowRename_on_a_table_that_cannot_be_renamed_is_DF0184(string source)
    {
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.renbad", source))).Errors;
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidAllowRename);
        // Unless requested, the record is simply not renamed.
        var quiet = MetadataCompiler.Compile(DynamicAssembly.Compile("t.renok", source.Replace(", AllowRename = true", "")));
        Assert.False(quiet.Tables.Single(t => t.Name == "t").AllowRename);
        var off = MetadataCompiler.Compile(DynamicAssembly.Compile("t.renoff", "[Table(\"t\", AllowRename = false)] public class T : TableEntity { [Key, Field(\"no\")] public string No { get; set; } = \"\"; }"));
        Assert.False(off.Tables.Single().AllowRename);
    }

    [Fact]
    public async Task Saving_checks_the_relation_that_applies_and_its_filter()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        Assert.Equal("ok", await SaveEntryAsync("Customer", "C1"));
        Assert.Equal("ok", await SaveEntryAsync("Vendor", "V1"));
        // Without an active relation, any value is accepted.
        Assert.Equal("ok", await SaveEntryAsync("None", "ANYTHING"));
        Assert.Equal("PartyNo: 'V1' does not exist in Customer.", await SaveEntryAsync("Customer", "V1"));
        Assert.Equal("PartyNo: Customer 'CB' does not meet the filter Blocked=No.", await SaveEntryAsync("Customer", "CB"));
        Assert.Equal("PartyNo: 'C2' does not exist in Vendor.", await SaveEntryAsync("Vendor", "C2"));
        // The filter uses another field of the row; the foreign key still checks existence.
        Assert.Equal("ok", await SaveEntryAsync("None", null, "G1", "C1"));
        Assert.Equal("CustomerNo: Customer 'C2' does not meet the filter Group Code=G1.", await SaveEntryAsync("None", null, "G1", "C2"));

        // On modify, only if the field or something its relation depends on changes.
        await using var db = pg.CreateContext(Model);
        var entry = await db.Query(Entries).FirstAsync(e => ((string?)EF.Property<string>(e, "PartyNo")) == "V1");
        Entries.Field("PartyType").SetValue(entry, PartyType("Customer"));
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => db.SaveChangesAsync());
        Assert.Equal("PartyNo", error.FieldName);
    }

    [Fact]
    public async Task Validating_a_field_from_code_checks_the_relation_before_assigning()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        await using var db = pg.CreateContext(Model);
        db.FieldValidation = Runtime.Extensibility.CodeFieldValidation.Instance;
        var entry = Row(Entries, ("PartyType", PartyType("Customer")));
        var field = Entries.Field("PartyNo");
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => Runtime.Extensibility.CodeFieldValidation.Instance.ValidateAsync(db, entry, field, "CB", CancellationToken.None));
        Assert.Contains("does not meet the filter", error.Message);
        Assert.Null(field.GetValue(entry));
        await Runtime.Extensibility.CodeFieldValidation.Instance.ValidateAsync(db, entry, field, "C1", CancellationToken.None);
        Assert.Equal("C1", field.GetValue(entry));
    }

    [Fact]
    public async Task A_row_referenced_by_a_conditional_relation_cannot_be_deleted()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        Assert.Equal("ok", await SaveEntryAsync("Vendor", "C1"));
        var tables = new TableService(new Factory(pg, Model), TimeProvider.System);
        await using (var db = pg.CreateContext(Model))
        {
            // Customer C1 is not referenced: the entry points to vendor C1.
            var c1 = await db.Query(Customers).AsNoTracking().FirstAsync(c => ((string)EF.Property<string>(c, "No")) == "C1");
            Assert.Equal(1, await tables.DeleteAsync(Customers, [c1.SystemId]));
        }
        await using (var db = pg.CreateContext(Model))
        {
            var v1 = await db.Query(Vendors).AsNoTracking().FirstAsync(c => ((string)EF.Property<string>(c, "No")) == "C1");
            var error = await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(Vendors, [v1.SystemId]));
            Assert.Equal("The row cannot be deleted because Entry rows still refer to it (Party No).", error.Message);
        }
    }

    [Fact]
    public async Task Renaming_changes_the_key_and_the_rows_that_refer_to_it()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        Assert.Equal("ok", await SaveEntryAsync("Customer", "C1", "G1", "C1"));
        Assert.Equal("ok", await SaveEntryAsync("Vendor", "C1"));
        Assert.Equal("ok", await SaveEntryAsync("None", "C1"));

        await using (var db = pg.CreateContext(Model))
        {
            var customer = await db.Query(Customers).FirstAsync(c => ((string)EF.Property<string>(c, "No")) == "C1");
            var before = db.Entry(customer).Property<uint>("xmin").CurrentValue;
            await db.Data.RenameAsync(customer, "C9");
            Assert.Equal("C9", Customers.Field("No").GetValue(customer));
            Assert.Equal(EntityState.Unchanged, db.Entry(customer).State);
            Assert.NotEqual(before, db.Entry(customer).Property<uint>("xmin").CurrentValue);
            // The row is still tracked with its new version: it can keep changing.
            Customers.Field("GroupCode").SetValue(customer, "G1");
            await db.SaveChangesAsync();
        }
        // The foreign key carries CustomerNo; the conditional relation carries the customer entry's PartyNo (only).
        Assert.Equal(["Customer:C9:C9", "None:C1:", "Vendor:C1:"], await EntriesAsync());

        // Already exists / the table cannot be renamed / the hook prevents it.
        await using (var db = pg.CreateContext(Model))
        {
            var customer = await db.Query(Customers).FirstAsync(c => ((string)EF.Property<string>(c, "No")) == "C9");
            var exists = await Assert.ThrowsAsync<PlatformException>(() => db.Data.RenameAsync(customer, "C2"));
            Assert.Equal("Customer 'C2' already exists.", exists.Message);
            Assert.Equal("C9", Customers.Field("No").GetValue(customer));
            var entry = await db.Query(Entries).FirstAsync();
            var notAllowed = await Assert.ThrowsAsync<PlatformException>(() => db.Data.RenameAsync(entry, 99));
            Assert.Equal("Entry cannot be renamed.", notAllowed.Message);
        }
    }

    [Fact]
    public async Task OnRename_sees_the_old_key_and_can_stop_it_and_the_table_service_checks_the_version()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        var tables = new TableService(new Factory(pg, Model), TimeProvider.System);
        TableRecord record;
        await using (var db = pg.CreateContext(Model))
        {
            var vendor = await db.Query(Vendors).AsNoTracking().FirstAsync(c => ((string)EF.Property<string>(c, "No")) == "V1");
            record = (await tables.FindAsync(Vendors, vendor.SystemId))!;
        }
        var renamed = await tables.RenameAsync(Vendors, record.Entity.SystemId, record.Version, ["V2"]);
        Assert.Equal("V2", Vendors.Field("No").GetValue(renamed.Entity));
        Assert.NotEqual(record.Version, renamed.Version);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => tables.RenameAsync(Vendors, record.Entity.SystemId, record.Version, ["V3"]));
        var stopped = await Assert.ThrowsAsync<PlatformException>(() => tables.RenameAsync(Vendors, record.Entity.SystemId, renamed.Version, ["STOP"]));
        Assert.Equal("Not that name.", stopped.Message);

        await using var check = pg.CreateContext(Model);
        Assert.Equal(["V1->V2"], (await check.Query(Logs).AsNoTracking().ToListAsync()).Select(l => (string)Logs.Field("Text").GetValue(l)!));
        Assert.Equal(["C1", "V2"], (await check.Query(Vendors).AsNoTracking().ToListAsync()).Select(v => (string)Vendors.Field("No").GetValue(v)!).Order());
    }

    [Fact]
    public async Task Foreign_keys_cascade_updates_and_old_ones_are_rebuilt()
    {
        pg.SkipIfUnavailable();
        await using var db = pg.CreateContext(Model);
        const string query = "select confupdtype::text from pg_constraint where conname = 'fk_entry_customer_no'";
        Assert.Equal("c", await Scalar(db, query));
        // A foreign key from before renaming (without ON UPDATE CASCADE) is rebuilt on synchronization.
        await db.Database.ExecuteSqlRawAsync("""
            alter table t_rel.entry drop constraint fk_entry_customer_no;
            alter table t_rel.entry add constraint fk_entry_customer_no foreign key (company_name, customer_no) references t_rel.customer (company_name, no) on delete restrict;
            """);
        Assert.Equal("a", await Scalar(db, query));
        var plan = await pg.Synchronizer(db).PlanAsync();
        Assert.Contains(plan.Changes, i => i.Description.Contains("fk_entry_customer_no"));
        await pg.Synchronizer(db).SynchronizeAsync();
        Assert.Equal("c", await Scalar(db, query));
        var after = await pg.Synchronizer(db).PlanAsync();
        Assert.DoesNotContain(after.Changes, i => i.Description.Contains("foreign key"));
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
