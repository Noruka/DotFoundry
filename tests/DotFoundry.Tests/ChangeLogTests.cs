using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.ChangeLog;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The change log: always on for PostgreSQL tables, entries written after the commit in a separate transaction, nothing
/// from rolled-back work, <c>[NoChangeLog]</c> to opt out, and the FactBox on the pages that declare it.
/// </summary>
public class ChangeLogTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        public enum Grade { Bronze, Silver, Gold }

        [Table("account")] public class Account : TableEntity, IComputedFields<Account>
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(100), Field("name")] public string Name { get; set; } = "";
            [Field("credit_limit")] public decimal CreditLimit { get; set; }
            [Field("grade")] public Grade Grade { get; set; }
            [Field("since")] public DateOnly? Since { get; set; }
            [MaxLength(50), Field("pin")] public string Pin { get; set; } = "";
            [NoChangeLog, Field("visits")] public int Visits { get; set; }
            [Computed, Field("note_count")] public int NoteCount { get; private set; }
            public static void Computed(ComputedBuilder<Account> c) => c.Field(x => x.NoteCount).Count<Note>((x, n) => n.AccountNo == x.No);
        }

        [Table("note")] public class Note : TableEntity
        {
            [Key, MaxLength(20), Field("account_no")] public string AccountNo { get; set; } = "";
            [Key, Field("line_no")] public int LineNo { get; set; }
        }

        [Table("telemetry", DataPerCompany = false), NoChangeLog] public class Telemetry : TableEntity
        {
            [Key, Field("id")] public int Id { get; set; }
            [MaxLength(50), Field("value")] public string Value { get; set; } = "";
        }

        [Table("region", DataPerCompany = false)] public class Region : TableEntity
        {
            [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
        }

        [Page, Caption("Account")] public class AccountCard : CardPage<Account>
        {
            protected override void Build(CardBuilder<Account> card)
            {
                card.Group("General", g => { g.Field(a => a.Name); g.Field(a => a.Pin).Control(FieldControl.Password); });
                card.ChangeLog();
            }
        }
        """;

    private const string ExtensionSource = """
        [ExtendsTable(typeof(Account), Name = "account_rating")] public class AccountRating : TableExtension<Account>
        {
            [Field("rating")] public int Rating { get; set; }
        }
        """;

    // ---- Metadatos ----

    [Fact]
    public void Every_stored_table_and_field_is_logged_unless_marked()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.changelog.meta", Source));
        var account = model.Tables.Single(t => t.Name == "account");
        Assert.True(account.IsChangeLogged);
        Assert.True(account.Field("Name").IsChangeLogged);
        Assert.False(account.Field("Visits").IsChangeLogged);
        Assert.False(account.Field("NoteCount").IsChangeLogged);
        Assert.False(account.Field("SystemModifiedAt").IsChangeLogged);
        Assert.False(model.Tables.Single(t => t.Name == "telemetry").IsChangeLogged);
        Assert.True(model.Pages.Single().Layout.ChangeLog);
    }

    [Fact]
    public void NoChangeLog_where_it_does_nothing_is_DF0281()
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.changelog.wk0281", """
            [Table("doc")] public class Doc : TableEntity, IComputedFields<Doc>
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [NoChangeLog, Computed] [Field("count")] public int Count { get; private set; }
                public static void Computed(ComputedBuilder<Doc> c) => c.Field(x => x.Count).Count<Doc>();
            }
            [Table("vdoc", Type = TableType.Virtual), NoChangeLog] public class VirtualDoc : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            }
            """)));
        Assert.Equal(2, error.Errors.Count(e => e.Code == MetadataErrorCodes.InvalidNoChangeLog));
    }

    [Fact]
    public void ChangeLog_on_a_page_without_a_change_log_is_DF0280()
    {
        foreach (var bad in new[]
        {
            // Excluded table.
            """
            [Table("doc"), NoChangeLog] public class Doc : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Page] public class DocCard : CardPage<Doc> { protected override void Build(CardBuilder<Doc> card) { card.Group("G", g => g.Field(d => d.No)); card.ChangeLog(); } }
            """,
            // Virtual table.
            """
            [Table("doc", Type = TableType.Virtual)] public class Doc : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            public sealed class DocSource : TableSource<Doc> { public override System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Doc>> ReadAsync(TableSourceQuery query, System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<Doc>>([]); }
            [Page] public class Docs : ListPage<Doc> { protected override void Build(ListBuilder<Doc> list) { list.Column(d => d.No); list.ChangeLog(); } }
            """,
        })
        {
            var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.changelog.wk0280", bad)));
            Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidChangeLogPart);
        }
    }

    [Fact]
    public void Values_are_written_in_invariant_format()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.changelog.format", Source));
        var account = model.Tables.Single(t => t.Name == "account");
        Assert.Equal("1234.5", ChangeLogValues.Format(account.Field("CreditLimit"), 1234.5m));
        Assert.Equal("2026-11-20", ChangeLogValues.Format(account.Field("Since"), new DateOnly(2026, 11, 20)));
        Assert.Equal("Gold", ChangeLogValues.Format(account.Field("Grade"), 2));
        Assert.Null(ChangeLogValues.Format(account.Field("Since"), null));
        // A field that a page shows as a password never leaves its value in the log.
        Assert.Equal(ChangeLogValues.Masked, ChangeLogValues.Format(model, account.Field("Pin"), "1234"));
    }

    // ---- With PostgreSQL ----

    [Fact]
    public async Task Insert_modify_and_delete_leave_entries_after_the_commit_and_nothing_when_rolled_back()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, DynamicAssembly.Compile("t.changelog.db", Source));
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var changeLog = session.ServiceProvider.GetRequiredService<IChangeLog>();
        var model = production.Models.Current;
        var account = model.Tables.Single(t => t.Name == "account");

        var row = EntityTools.New(account);
        account.Field("No").SetValue(row, "A1");
        account.Field("Name").SetValue(row, "Contoso");
        account.Field("Pin").SetValue(row, "1234");
        await tables.SaveAsync(account, row, null);
        var saved = await tables.FindAsync(account, row.SystemId);

        // Modify: one entry per changed field; Visits is excluded and the PIN is masked.
        account.Field("Name").SetValue(saved!.Entity, "Contoso Ltd.");
        account.Field("CreditLimit").SetValue(saved.Entity, 5000m);
        account.Field("Visits").SetValue(saved.Entity, 3);
        account.Field("Pin").SetValue(saved.Entity, "9999");
        await tables.SaveAsync(account, saved.Entity, saved.Version);

        // A rolled-back transaction leaves nothing.
        var again = await tables.FindAsync(account, row.SystemId);
        await Assert.ThrowsAsync<PlatformException>(() => tables.InTransactionAsync<int>(async () =>
        {
            account.Field("Name").SetValue(again!.Entity, "Never");
            await tables.SaveAsync(account, again.Entity, again.Version);
            throw new PlatformException("Undo.");
        }));

        await changeLog.FlushAsync();
        var history = await changeLog.HistoryAsync(row);
        Assert.Equal(ChangeLogType.Insertion, history[^1].Type);
        var modifications = history.Where(h => h.Type == ChangeLogType.Modification).ToList();
        Assert.Equal(["credit_limit", "name", "pin"], modifications.Select(m => m.Field).Order());
        var name = modifications.Single(m => m.Field == "name");
        Assert.Equal(("Contoso", "Contoso Ltd.", "Name"), (name.OldValue, name.NewValue, name.FieldCaption));
        Assert.Equal(("0", "5000"), (modifications.Single(m => m.Field == "credit_limit").OldValue, modifications.Single(m => m.Field == "credit_limit").NewValue));
        Assert.Equal((ChangeLogValues.Masked, ChangeLogValues.Masked), (modifications.Single(m => m.Field == "pin").OldValue, modifications.Single(m => m.Field == "pin").NewValue));
        Assert.All(history, h => Assert.Equal((ChangeLogOrigin.User, "DEV"), (h.Origin, h.UserCode)));
        Assert.DoesNotContain(history, h => h.NewValue == "Never");

        // Delete keeps a snapshot of the row; the entry stores the company, the key and the table.
        await tables.DeleteAsync(account, [row.SystemId]);
        await changeLog.FlushAsync();
        await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        var deletion = await context.Set<ChangeLogEntry>().SingleAsync(e => e.RecordId == row.SystemId && e.TypeOfChange == ChangeLogType.Deletion);
        Assert.Equal(("Main", "No=A1", account.QualifiedName), (deletion.Company, deletion.PrimaryKey, deletion.TableName));
        Assert.Equal("Contoso Ltd.", deletion.Snapshot!.RootElement.GetProperty("name").GetString());
        Assert.Equal(ChangeLogValues.Masked, deletion.Snapshot.RootElement.GetProperty("pin").GetString());
        Assert.False(deletion.Snapshot.RootElement.TryGetProperty("visits", out _));
        // All entries of one save share the transaction.
        var insertion = await context.Set<ChangeLogEntry>().Where(e => e.RecordId == row.SystemId && e.TypeOfChange == ChangeLogType.Modification).Select(e => e.TransactionId).Distinct().CountAsync();
        Assert.Equal(1, insertion);
    }

    [Fact]
    public async Task Excluded_tables_shared_tables_and_table_extensions()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = PlatformServices.Build(pg, clock, DynamicAssembly.Compile("t.changelog.ext", Source + ExtensionSource));
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var changeLog = session.ServiceProvider.GetRequiredService<IChangeLog>();
        var model = production.Models.Current;

        var telemetry = model.Tables.Single(t => t.Name == "telemetry");
        var probe = EntityTools.New(telemetry);
        telemetry.Field("Id").SetValue(probe, 1);
        await tables.SaveAsync(telemetry, probe, null);

        var region = model.Tables.Single(t => t.Name == "region");
        var north = EntityTools.New(region);
        region.Field("Code").SetValue(north, "N");
        await tables.SaveAsync(region, north, null);

        var account = model.Tables.Single(t => t.Name == "account");
        var row = EntityTools.New(account);
        account.Field("No").SetValue(row, "A2");
        await tables.SaveAsync(account, row, null);
        var saved = await tables.FindAsync(account, row.SystemId);
        var rating = account.Extensions.Single().Fields.Single(f => f.Property.Name == "Rating");
        rating.SetValue(saved!.Entity, 4);
        await tables.SaveAsync(account, saved.Entity, saved.Version);

        await changeLog.FlushAsync();
        await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        var entries = await context.Set<ChangeLogEntry>().ToListAsync();
        Assert.DoesNotContain(entries, e => e.TableName == telemetry.QualifiedName);
        Assert.Equal(string.Empty, entries.Single(e => e.RecordId == north.SystemId).Company);
        // The extension's field is a change of the extended row, prefixed with the extension's schema.
        var extension = entries.Single(e => e.RecordId == row.SystemId && e.TypeOfChange == ChangeLogType.Modification);
        Assert.Equal((account.QualifiedName, $"{rating.Owner.Schema}.rating", "0", "4"), (extension.TableName, extension.FieldName, extension.OldValue, extension.NewValue));
        Assert.Single(entries, e => e.RecordId == row.SystemId && e.TypeOfChange == ChangeLogType.Insertion);
        var history = await changeLog.HistoryAsync(saved.Entity);
        Assert.Equal("Rating", history.First().FieldCaption);
    }

    [Fact]
    public async Task Entries_cannot_be_changed_from_the_app_and_old_ones_go_with_the_retention()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, DynamicAssembly.Compile("t.changelog.retention", Source));
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var queue = provider.GetRequiredService<ChangeLogQueue>();
        var model = production.Models.Current;
        var entryTable = model.Table(typeof(ChangeLogEntry));

        var old = new ChangeLogItem { ChangedAt = clock.GetUtcNow().AddDays(-400), TableName = "x.y", Type = ChangeLogType.Insertion, PrimaryKey = "Id=1" };
        var recent = new ChangeLogItem { ChangedAt = clock.GetUtcNow().AddDays(-10), TableName = "x.y", Type = ChangeLogType.Insertion, PrimaryKey = "Id=2" };
        await queue.EnqueueAsync(new ChangeLogBatch(production.ConnectionString, [old, recent]));
        await queue.FlushAsync();

        var entries = await tables.ListAsync(entryTable, new());
        Assert.Equal(2, entries.Items.Count(e => ((ChangeLogEntry)e).TableName == "x.y"));
        await Assert.ThrowsAsync<PlatformException>(() => tables.DeleteAsync(entryTable, [old.EntryId]));

        // 365 days by default: the one from 400 days ago is removed.
        var removed = await provider.GetRequiredService<ChangeLogRetention>().CleanAsync(production);
        Assert.Equal(1, removed);
        entries = await tables.ListAsync(entryTable, new());
        Assert.Equal([recent.EntryId], entries.Items.Cast<ChangeLogEntry>().Where(e => e.TableName == "x.y").Select(e => e.EntryId));
    }

    [Fact]
    public async Task A_batch_for_an_environment_that_no_longer_exists_is_dropped_without_failing()
    {
        pg.SkipIfUnavailable();
        var queue = new ChangeLogQueue(new ChangeLogOptions(), NullLogger<ChangeLogQueue>.Instance);
        var missing = new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = pg.DatabaseName + "_gone" }.ConnectionString;
        await queue.EnqueueAsync(new ChangeLogBatch(missing, [new ChangeLogItem { TableName = "x.y" }]));
        await queue.FlushAsync();
        Assert.False(queue.HasPending);
    }

    [Fact]
    public async Task Logging_adds_little_to_a_bulk_save()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = PlatformServices.Build(pg, clock, DynamicAssembly.Compile("t.changelog.bulk", Source));
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        await using var session = PlatformServices.Session(provider, production, "Main");
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        var changeLog = session.ServiceProvider.GetRequiredService<IChangeLog>();
        var account = production.Models.Current.Tables.Single(t => t.Name == "account");

        // 2,000 rows in one save: capture happens in memory and the write is a separate COPY.
        await using (var context = await factory.CreateDbContextAsync())
        {
            for (var i = 0; i < 2000; i++)
            {
                var row = EntityTools.New(account);
                account.Field("No").SetValue(row, $"B{i:0000}");
                account.Field("Name").SetValue(row, $"Bulk {i}");
                context.Add(row);
            }
            await context.SaveChangesAsync();
        }
        var watch = Stopwatch.StartNew();
        await changeLog.FlushAsync();
        watch.Stop();
        await using (var context = await factory.CreateDbContextAsync())
            Assert.Equal(2000, await context.Set<ChangeLogEntry>().CountAsync(e => e.TableName == account.QualifiedName && e.TypeOfChange == ChangeLogType.Insertion));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Writing 2000 entries took {watch.Elapsed}.");
    }
}
