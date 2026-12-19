using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Files;
using DotFoundry.Metadata;
using DotFoundry.Reporting;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Excel;
using DotFoundry.Runtime.Storage;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Excel from lists and copy company: the compiler (DF0257, DF0258), export and import (round trip, all or nothing,
/// validate only) and copying a company (rows, new SystemIds, rewritten relations, files, excluded tables, untouched
/// source and the event).
/// </summary>
public class ExcelAndCopyCompanyTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        public enum ItemKind { Goods, [Caption("Professional service")] Service }

        [Table("xl_item")] public class Item : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [Field("price")] public decimal Price { get; set; }
            [Field("kind")] public ItemKind Kind { get; set; }
            [Field("available_from")] public DateOnly? AvailableFrom { get; set; }
            [Field("blocked")] public bool Blocked { get; set; }
            [Media, Field("picture")] public Guid? Picture { get; set; }

            public override void OnValidate(string field)
            {
                if (field == nameof(Price) && Price < 0) throw new FieldValidationException(nameof(Price), "The price cannot be negative.");
            }
        }

        [Table("xl_note")] public class Note : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [TableRelation(typeof(Item)), MaxLength(20), Field("item_no")] public string ItemNo { get; set; } = "";
            [TableRelation(typeof(Item), nameof(TableEntity.SystemId)), Field("item_id")] public Guid? ItemId { get; set; }
            [MaxLength(100), Field("text")] public string Text { get; set; } = "";
        }

        [Table("xl_log", CopyWithCompany = false)] public class Log : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [MaxLength(100), Field("text")] public string Text { get; set; } = "";
        }

        [Table("xl_counter", DataPerCompany = false)] public class Counter : TableEntity
        {
            [Key, MaxLength(30), Field("company")] public string Company { get; set; } = "";
            [Field("copies")] public int Copies { get; set; }
        }

        [Page(UsageCategory.Lists), Caption("Items")] public class ItemList : ListPage<Item>
        {
            protected override void Build(ListBuilder<Item> list)
            {
                list.Column(i => i.No);
                list.Column(i => i.Name).Caption("Description");
                list.Column(i => i.Price);
                list.Column(i => i.Kind);
                list.Column(i => i.AvailableFrom);
                list.Column(i => i.Blocked).ReadOnly();
            }
        }

        [Page, Caption("Item")] public class ItemCard : CardPage<Item>
        {
            protected override void Build(CardBuilder<Item> card) => card.Group("General", g => g.Field(i => i.No));
        }

        [Page(ExcelExport = false), Caption("Notes")] public class NoteList : ListPage<Note>
        {
            protected override void Build(ListBuilder<Note> list) => list.Column(n => n.Text);
        }

        public class CopyEvents
        {
            [DotFoundry.Events.EventSubscriber]
            public void OnCompanyCopied(DotFoundry.Events.CompanyCopied copied, IDataContext data)
            {
                data.Add(new Counter { Company = copied.Target, Copies = System.Linq.Enumerable.Count(data.Query<Item>()) });
                foreach (var log in data.Query<Log>()) log.Text = "should not exist";
            }
        }
        """;

    private static readonly System.Reflection.Assembly Extension = DynamicAssembly.Compile("t.excel", Source);

    [Fact]
    public void Lists_offer_Excel_by_default_and_other_pages_cannot_ask_for_it()
    {
        var model = MetadataCompiler.Compile(Extension);
        var items = model.Pages.Single(p => p.ClrType.Name == "ItemList");
        Assert.True(items.ExcelExport);
        Assert.True(items.ExcelImport);
        Assert.False(model.Pages.Single(p => p.ClrType.Name == "ItemCard").ExcelExport);
        var notes = model.Pages.Single(p => p.ClrType.Name == "NoteList");
        Assert.False(notes.ExcelExport);
        Assert.True(notes.ExcelImport);
        Assert.False(model.Tables.Single(t => t.Name == "xl_log").CopyWithCompany);

        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.excelbad", """
            [Table("xb_item")] public class Item : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Table("xb_shared", DataPerCompany = false, CopyWithCompany = false)] public class Shared : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Table("xb_virtual", Type = TableType.Virtual, CopyWithCompany = false)] public class Virtual : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Page(ExcelExport = true)] public class ItemCard : CardPage<Item> { protected override void Build(CardBuilder<Item> card) => card.Group("G", g => g.Field(i => i.No)); }
            [Page(ExcelImport = true, Access = PageAccess.Public)] public class PublicItems : ListPage<Item> { protected override void Build(ListBuilder<Item> list) => list.Column(i => i.No); }
            [Page(ExcelImport = false)] public class Fine : ListPage<Item> { protected override void Build(ListBuilder<Item> list) => list.Column(i => i.No); }
            """))).Errors;
        Assert.Equal(2, errors.Count(e => e.Code == MetadataErrorCodes.InvalidExcelPage));
        Assert.Equal(2, errors.Count(e => e.Code == MetadataErrorCodes.InvalidCopyWithCompany));
    }

    [Fact]
    public void Copy_company_copies_referenced_tables_first_and_skips_the_excluded_ones()
    {
        var model = MetadataCompiler.Compile(Extension);
        var order = CompanyCopier.TablesToCopy(model).Select(t => t.Name).ToList();
        Assert.Contains("xl_item", order);
        Assert.True(order.IndexOf("xl_item") < order.IndexOf("xl_note"));
        Assert.DoesNotContain("xl_log", order);
        Assert.DoesNotContain("xl_counter", order);
    }

    private ServiceProvider Build() => PlatformServices.Build(pg, TimeProvider.System, services => services.AddSingleton<IExcelWorkbook, ExcelListWorkbook>(), Extension);

    private static TableEntity New(TableMetadata table, params (string Field, object? Value)[] values)
    {
        var entity = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        foreach (var (field, value) in values) table.Field(field).SetValue(entity, value);
        return entity;
    }

    private static object Kind(TableMetadata table, string name) => Enum.Parse(table.Field("Kind").ClrType, name);

    [Fact]
    public async Task A_list_exports_its_view_with_typed_cells_and_imports_it_back_all_or_nothing()
    {
        pg.SkipIfUnavailable();
        await using var provider = Build();
        var registry = await PlatformServices.StartAsync(provider);
        // A company of its own: the copy company test shares the database and writes to Main.
        await using (var setup = PlatformServices.Session(provider, registry.Default, "Main"))
            if ((await setup.ServiceProvider.GetRequiredService<CompanyService>().ListAsync()).All(c => c.Name != "Excel"))
                await setup.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Excel", null);
        await using var session = PlatformServices.Session(provider, registry.Default, "Excel");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var excel = session.ServiceProvider.GetRequiredService<ExcelListService>();
        var model = registry.Default.Models.Current;
        var page = model.Pages.Single(p => p.ClrType.Name == "ItemList");
        var items = page.Table;
        await tables.SaveAsync(items, New(items, ("No", "I1"), ("Name", "Chair"), ("Price", 12.5m), ("Kind", Kind(items, "Goods")), ("AvailableFrom", new DateOnly(2026, 1, 2))), null);
        await tables.SaveAsync(items, New(items, ("No", "I2"), ("Name", "Repair"), ("Price", 40m), ("Kind", Kind(items, "Service"))), null);
        await tables.SaveAsync(items, New(items, ("No", "I3"), ("Name", "Table"), ("Price", 99m), ("Blocked", true)), null);

        Assert.True(excel.CanExport(page));
        Assert.True(excel.CanImport(page));
        Assert.False(excel.CanExport(model.Pages.Single(p => p.ClrType.Name == "NoteList")));

        // The view: without the blocked item, sorted by price descending; the header is the page caption.
        var view = new ListQuery { Filters = [ListFilter.Of("Blocked", "No")], Sort = [new ListSort("Price", Descending: true)] };
        var file = await excel.ExportAsync(page, ExcelListService.Columns(page), view);
        Assert.Equal(2, file.Rows);
        Assert.EndsWith(".xlsx", file.FileName);
        using (var book = new XLWorkbook(new MemoryStream(file.Content)))
        {
            var sheet = book.Worksheet(1);
            Assert.Equal(["No", "Description", "Price", "Kind", "Available From", "Blocked"], Enumerable.Range(1, 6).Select(c => sheet.Cell(1, c).GetString()));
            Assert.Equal("I2", sheet.Cell(2, 1).GetString());
            Assert.Equal(40d, sheet.Cell(2, 3).Value.GetNumber());
            Assert.Equal("Professional service", sheet.Cell(2, 4).GetString());
            Assert.Equal(new DateTime(2026, 1, 2), sheet.Cell(3, 5).Value.GetDateTime());
            Assert.False(sheet.Cell(3, 6).Value.GetBoolean());
            Assert.Equal(XLWorksheetVisibility.VeryHidden, book.Worksheet(ExcelListWorkbook.MetadataSheet).Visibility);
        }

        // Round trip: one price changes, a row is added and another stays the same; columns are moved (_dotfoundry
        // matches them).
        byte[] edited;
        using (var book = new XLWorkbook(new MemoryStream(file.Content)))
        {
            var sheet = book.Worksheet(1);
            sheet.Cell(2, 3).Value = 45;
            sheet.Cell(4, 1).Value = "I4";
            sheet.Cell(4, 2).Value = "Lamp";
            sheet.Cell(4, 3).Value = "7.25";
            sheet.Cell(4, 4).Value = "Goods";
            sheet.Cell(4, 6).Value = true; // read-only in the list: ignored
            sheet.Column(2).InsertColumnsBefore(1);
            using var output = new MemoryStream();
            book.SaveAs(output);
            edited = output.ToArray();
        }
        var check = await excel.ImportAsync(page, edited, ExcelImportMode.AddAndUpdate, validateOnly: true);
        Assert.False(check.Written);
        Assert.Empty(check.Errors);
        Assert.Equal((1, 1, 1), (check.Added, check.Modified, check.Unchanged));
        Assert.Null((await tables.ListAsync(items, new ListQuery { Filters = [ListFilter.Of("No", "I4")] })).Items.SingleOrDefault());

        var imported = await excel.ImportAsync(page, edited, ExcelImportMode.AddAndUpdate);
        Assert.True(imported.Written);
        Assert.Equal((1, 1, 1), (imported.Added, imported.Modified, imported.Unchanged));
        var all = (await tables.ListAsync(items, new ListQuery { Sort = [new ListSort("No")] })).Items;
        Assert.Equal(45m, items.Field("Price").GetValue(all.Single(i => (string)items.Field("No").GetValue(i)! == "I2")));
        var lamp = all.Single(i => (string)items.Field("No").GetValue(i)! == "I4");
        Assert.Equal(7.25m, items.Field("Price").GetValue(lamp));
        Assert.Equal(false, items.Field("Blocked").GetValue(lamp));

        // One row with an error (negative price, OnValidate) and another with an unknown option: nothing is written.
        byte[] wrong;
        using (var book = new XLWorkbook(new MemoryStream(file.Content)))
        {
            var sheet = book.Worksheet(1);
            sheet.Cell(2, 3).Value = -1;
            sheet.Cell(3, 2).Value = "Renamed";
            sheet.Cell(4, 1).Value = "I5";
            sheet.Cell(4, 4).Value = "Nonsense";
            using var output = new MemoryStream();
            book.SaveAs(output);
            wrong = output.ToArray();
        }
        var failed = await excel.ImportAsync(page, wrong, ExcelImportMode.AddAndUpdate);
        Assert.False(failed.Written);
        Assert.Equal([2, 4], failed.Errors.Select(e => e.Row).Order());
        Assert.Contains(failed.Errors, e => e.Row == 2 && e.Column == "Price" && e.Message.Contains("negative"));
        Assert.Contains(failed.Errors, e => e.Row == 4 && e.Column == "Kind");
        Assert.Equal("Chair", items.Field("Name").GetValue((await tables.ListAsync(items, new ListQuery { Filters = [ListFilter.Of("No", "I1")] })).Items.Single()));
        Assert.NotNull(failed.ErrorFile);
        using (var book = new XLWorkbook(new MemoryStream(failed.ErrorFile!.Content)))
        {
            var sheet = book.Worksheet(1);
            Assert.Equal("Error", sheet.Cell(1, 7).GetString());
            Assert.Contains("negative", sheet.Cell(2, 7).GetString());
            Assert.Equal("", sheet.Cell(3, 7).GetString());
        }

        // "Add only" with an existing key: an error on its row.
        var duplicate = await excel.ImportAsync(page, file.Content, ExcelImportMode.AddOnly);
        Assert.False(duplicate.Written);
        Assert.Equal(2, duplicate.Errors.Count);

        // A workbook from another table is rejected.
        var notes = model.Pages.Single(p => p.ClrType.Name == "NoteList");
        var other = await excel.ExportTableAsync(notes.Table, "Notes", null, [new ExcelColumn(notes.Table.Field("Text"), "Text")], new ListQuery(), CancellationToken.None);
        await Assert.ThrowsAsync<PlatformException>(() => excel.ImportAsync(page, other.Content, ExcelImportMode.AddAndUpdate));

        // From code (IExcelExport): the list's columns and the filters.
        var exportByCode = typeof(IExcelExport).GetMethod(nameof(IExcelExport.ExportAsync))!.MakeGenericMethod(items.ClrType);
        var coded = await (Task<ExcelFile>)exportByCode.Invoke(session.ServiceProvider.GetRequiredService<IExcelExport>(),
            [new Dictionary<string, string> { ["Kind"] = "Service" }, null, CancellationToken.None])!;
        Assert.Equal(1, coded.Rows);
    }

    [Fact]
    public async Task Copy_company_copies_the_data_with_new_system_ids_rewritten_relations_and_files()
    {
        pg.SkipIfUnavailable();
        await using var provider = Build();
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        var model = environment.Models.Current;
        var items = model.Tables.Single(t => t.Name == "xl_item");
        var notes = model.Tables.Single(t => t.Name == "xl_note");
        var logs = model.Tables.Single(t => t.Name == "xl_log");
        Guid chairId, pictureId;
        await using (var main = PlatformServices.Session(provider, environment, "Main"))
        {
            var tables = main.ServiceProvider.GetRequiredService<TableService>();
            var files = main.ServiceProvider.GetRequiredService<FileStorage>();
            var picture = await files.SaveAsync("chair.png", "image/png", new MemoryStream([1, 2, 3]), items.ClrType, "Picture");
            pictureId = picture.Id;
            var chair = (await tables.SaveAsync(items, New(items, ("No", "C1"), ("Name", "Chair"), ("Picture", picture.Id)), null)).Entity;
            chairId = chair.SystemId;
            await files.AttachAsync(chair, "manual.txt", "text/plain", new MemoryStream([104, 105]));
            await tables.SaveAsync(notes, New(notes, ("ItemNo", "C1"), ("ItemId", chair.SystemId), ("Text", "Sturdy")), null);
            await tables.SaveAsync(logs, New(logs, ("Text", "Created")), null);
        }

        await using (var admin = PlatformServices.Session(provider, environment, "Main"))
        {
            var copier = admin.ServiceProvider.GetRequiredService<CompanyCopier>();
            await Assert.ThrowsAsync<PlatformException>(() => copier.StartAsync("Nowhere", "Copy", null));
            var started = await copier.StartAsync("Main", "Copy", "Copy of Main");
            Assert.Equal(CompanyStatus.Copying, started.Status);
            // While copying, it cannot be selected or opened.
            Assert.DoesNotContain(await admin.ServiceProvider.GetRequiredService<CompanyService>().ListAsync(), c => c.Name == "Copy");
            await copier.CopyAsync("Main", "Copy");
            await Assert.ThrowsAsync<PlatformException>(() => copier.StartAsync("Main", "Copy", null));
        }

        await using var copy = PlatformServices.Session(provider, environment, "Copy");
        var copyTables = copy.ServiceProvider.GetRequiredService<TableService>();
        var company = (await copy.ServiceProvider.GetRequiredService<CompanyService>().ListAsync()).Single(c => c.Name == "Copy");
        Assert.Equal(CompanyStatus.Active, company.Status);
        Assert.Equal("Copy of Main", company.DisplayName);
        Assert.Contains("Main", company.StatusMessage);

        var copiedChair = (await copyTables.ListAsync(items, new ListQuery())).Items.Single();
        Assert.NotEqual(chairId, copiedChair.SystemId);
        var copiedNote = (await copyTables.ListAsync(notes, new ListQuery())).Items.Single();
        Assert.Equal(copiedChair.SystemId, notes.Field("ItemId").GetValue(copiedNote));
        Assert.Equal("Sturdy", notes.Field("Text").GetValue(copiedNote));
        Assert.Empty((await copyTables.ListAsync(logs, new ListQuery())).Items);

        // Files: new copies with their content; the field and the attachment point to them.
        var copiedPicture = (Guid)items.Field("Picture").GetValue(copiedChair)!;
        Assert.NotEqual(pictureId, copiedPicture);
        var copyFiles = copy.ServiceProvider.GetRequiredService<FileStorage>();
        await using (var content = await copyFiles.OpenReadAsync(copiedPicture))
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer);
            Assert.Equal([1, 2, 3], buffer.ToArray());
        }
        Assert.Equal("manual.txt", (await copyFiles.AttachmentsAsync(copiedChair)).Single().FileName);

        // The CompanyCopied subscriber ran in the new company, in the same transaction.
        await using (var context = await copy.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
        {
            var counter = await context.Query(model.Tables.Single(t => t.Name == "xl_counter")).Cast<TableEntity>().SingleAsync();
            Assert.Equal(1, model.Tables.Single(t => t.Name == "xl_counter").Field("Copies").GetValue(counter));
        }

        // The source is unchanged.
        await using var main2 = PlatformServices.Session(provider, environment, "Main");
        var mainTables = main2.ServiceProvider.GetRequiredService<TableService>();
        Assert.Equal(chairId, (await mainTables.ListAsync(items, new ListQuery())).Items.Single().SystemId);
        Assert.Single((await mainTables.ListAsync(logs, new ListQuery())).Items);
        Assert.Equal(pictureId, items.Field("Picture").GetValue((await mainTables.ListAsync(items, new ListQuery())).Items.Single()));

        // A failed copy leaves the company as Failed and copies nothing; it can be deleted.
        await using (var admin = PlatformServices.Session(provider, environment, "Main"))
        {
            var copier = admin.ServiceProvider.GetRequiredService<CompanyCopier>();
            var companies = admin.ServiceProvider.GetRequiredService<CompanyService>();
            await using (var context = await admin.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
            {
                context.Add(new Company { Name = "Broken", DisplayName = "Broken", Status = CompanyStatus.Copying });
                await context.SaveChangesAsync();
            }
            await copier.CopyAsync("Nowhere", "Broken");
            await using (var context = await admin.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
                Assert.Equal(CompanyStatus.Failed, (await context.Set<Company>().SingleAsync(c => c.Name == "Broken")).Status);
            await companies.DeleteAsync("Broken");
            // Deleting the copy deletes the notes first and then the items they reference (foreign key between them).
            Assert.True(await companies.DeleteAsync("Copy") >= 2);
        }
    }
}
