using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Files;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Storage;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Environment files: <c>[Media]</c> fields, record attachments, download with permissions, deletion with the record,
/// orphan cleanup and both stores (local disk always; S3 against a compatible service if <c>DOTFOUNDRY_TEST_S3</c> is
/// set, for example <c>http://localhost:5055</c> with moto or MinIO).
/// </summary>
public class FileStorageTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("doc")] public class Doc : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Media, Field("logo")] public Guid? Logo { get; set; }
        }

        [Page, Caption("Doc")] public class DocCard : CardPage<Doc>
        {
            protected override void Build(CardBuilder<Doc> card)
            {
                card.Group("General", g => g.Field(d => d.Logo).Control(FieldControl.Image));
                card.Attachments();
            }

            // Inside an action, the attachment is part of its transaction: if the action fails, it is not recorded.
            [PageAction("Attach note")]
            public async System.Threading.Tasks.Task AttachNote(Doc doc, DotFoundry.Files.IFileStorage files)
                => await files.AttachAsync(doc, "note.txt", "text/plain", new System.IO.MemoryStream(new byte[] { 104, 105 }));

            [PageAction("Attach and fail")]
            public async System.Threading.Tasks.Task AttachAndFail(Doc doc, DotFoundry.Files.IFileStorage files)
            {
                await files.AttachAsync(doc, "lost.txt", null, new System.IO.MemoryStream(new byte[] { 1 }));
                throw new PlatformException("Not this time.");
            }
        }
        """;

    [Fact]
    public void Media_fields_are_Guid_references_shown_as_files_or_images()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.media", Source));
        var logo = model.Tables.Single(t => t.Name == "doc").Field("Logo");
        Assert.True(logo.IsMedia);
        Assert.Equal(FieldControl.File, FieldControls.Default(logo));
        Assert.True(model.Pages.Single().Layout.Attachments);

        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.mediabad", """
            [Table("doc")] public class Doc : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [Media, Field("text")] public string? Text { get; set; }
                [Media, Field("required")] public Guid Required { get; set; }
            }
            """)));
        Assert.Equal(2, error.Errors.Count(e => e.Code == MetadataErrorCodes.InvalidMedia));

        var control = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.mediactl", """
            [Table("doc")] public class Doc : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [Media, Field("logo")] public Guid? Logo { get; set; }
            }
            [Page] public class DocCard : CardPage<Doc>
            {
                protected override void Build(CardBuilder<Doc> card) => card.Group("G", g => g.Field(d => d.Logo).Control(FieldControl.Number));
            }
            """)));
        Assert.Contains(control.Errors, e => e.Code == MetadataErrorCodes.InvalidControl);
    }

    [Fact]
    public async Task The_local_store_keeps_objects_under_their_keys_and_copies_and_empties_prefixes()
    {
        var root = Path.Combine(Path.GetTempPath(), "dotfoundry-tests", "local-" + Guid.NewGuid().ToString("N"));
        var store = new LocalDiskBlobStore(root);
        try
        {
            await BlobStoreContract(store);
            await Assert.ThrowsAsync<StorageException>(() => store.PutAsync("env/../escape", new MemoryStream([1]), 1, "application/octet-stream"));
            Assert.Null(await store.DownloadUriAsync("env/a/files/x", "x.txt", "text/plain"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task The_S3_store_works_against_an_S3_compatible_service()
    {
        var serviceUrl = Environment.GetEnvironmentVariable("DOTFOUNDRY_TEST_S3");
        Assert.SkipWhen(string.IsNullOrEmpty(serviceUrl), "Set DOTFOUNDRY_TEST_S3 (http://host:port of an S3-compatible service) to test the S3 store.");
        var options = new S3StorageOptions { ServiceUrl = serviceUrl, AccessKey = "test", SecretKey = "test", Bucket = "dotfoundry-" + Guid.NewGuid().ToString("N")[..12], Prefix = "tenant/" };
        using (var admin = new AmazonS3Client(new BasicAWSCredentials("test", "test"), new AmazonS3Config { ServiceURL = serviceUrl, ForcePathStyle = true, AuthenticationRegion = "us-east-1" }))
            await admin.PutBucketAsync(options.Bucket);
        using var store = new S3BlobStore(options);
        await BlobStoreContract(store);

        // The download is a signed link to the service itself, with the original name.
        await store.PutAsync("env/a/files/report", new MemoryStream("content"u8.ToArray()), 7, "text/plain");
        var link = await store.DownloadUriAsync("env/a/files/report", "Report ñ.txt", "text/plain");
        Assert.NotNull(link);
        using var http = new HttpClient();
        var response = await http.GetAsync(link);
        Assert.True(response.IsSuccessStatusCode, $"GET {link} -> {(int)response.StatusCode}");
        Assert.Equal("content", await response.Content.ReadAsStringAsync());
    }

    /// <summary>What every store must satisfy.</summary>
    internal static async Task BlobStoreContract(IBlobStore store)
    {
        await store.PutAsync("env/a/files/one", new MemoryStream("one"u8.ToArray()), 3, "text/plain");
        await store.PutAsync("env/a/files/two", new MemoryStream("two"u8.ToArray()), 3, "text/plain");
        await store.PutAsync("env/ab/files/other", new MemoryStream("more"u8.ToArray()), 4, "text/plain");

        await using (var read = await store.OpenReadAsync("env/a/files/one"))
        using (var reader = new StreamReader(read!))
            Assert.Equal("one", await reader.ReadToEndAsync());
        Assert.Null(await store.OpenReadAsync("env/a/files/missing"));
        // "env/a/" does not include "env/ab/".
        Assert.Equal(["env/a/files/one", "env/a/files/two"], (await store.ListAsync("env/a/").ToListAsync()).Select(b => b.Key).Order());

        Assert.Equal(2, await store.CopyPrefixAsync("env/a/", "env/c/"));
        Assert.Equal(["env/c/files/one", "env/c/files/two"], (await store.ListAsync("env/c/").ToListAsync()).Select(b => b.Key).Order());
        await store.DeleteAsync("env/a/files/one");
        Assert.Equal(["env/a/files/two"], (await store.ListAsync("env/a/").ToListAsync()).Select(b => b.Key));
        Assert.Equal(2, await store.DeletePrefixAsync("env/c/"));
        Assert.Empty(await store.ListAsync("env/c/").ToListAsync());
        Assert.Single(await store.ListAsync("env/ab/").ToListAsync());
        await store.DeletePrefixAsync("env/a/");
        await store.DeletePrefixAsync("env/ab/");
    }

    [Fact]
    public void Uploads_are_limited_to_2_GB_by_default()
        => Assert.Equal(2L * 1024 * 1024 * 1024, new StorageOptions().MaxFileSize);

    [Theory]
    [InlineData("application/pdf", true)]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg; charset=binary", true)]
    [InlineData("image/svg+xml", false)]
    [InlineData("text/html", false)]
    [InlineData("application/octet-stream", false)]
    public void Only_pdf_and_raster_images_are_shown_inline(string contentType, bool inline)
    {
        Assert.Equal(inline, FilePreviews.CanPreview(contentType));
        Assert.StartsWith("inline;", S3BlobStore.ContentDisposition("invoice ñ.pdf", inline: true));
        Assert.StartsWith("attachment;", S3BlobStore.ContentDisposition("invoice ñ.pdf"));
    }

    [Fact]
    public void A_preview_needs_a_media_field_DF0322()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.preview", Source + """
            [Page] public class Docs : ListPage<Doc> { protected override void Build(ListBuilder<Doc> list) { list.Column(d => d.No); list.Preview(d => d.Logo); } }
            [Page] public class DocPreview : CardPage<Doc> { protected override void Build(CardBuilder<Doc> card) => card.Group("G", g => g.Field(d => d.Logo).Control(FieldControl.Preview)); }
            """));
        Assert.NotNull(model.Pages.Single(p => p.ClrType.Name == "Docs").Layout.Preview!.Field);
        foreach (var bad in new[]
        {
            """[Page] public class Bad : ListPage<Doc> { protected override void Build(ListBuilder<Doc> list) { list.Column(d => d.No); list.Preview(d => d.No); } }""",
            """[Page] public class Bad : CardPage<Doc> { protected override void Build(CardBuilder<Doc> card) => card.Group("G", g => g.Field(d => d.No).Control(FieldControl.Preview)); }""",
        })
        {
            var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.preview.bad", Source + bad))).Errors.Single();
            Assert.Equal(MetadataErrorCodes.InvalidPreview, error.Code);
        }
    }

    [Fact]
    public async Task Attachments_and_media_files_are_stored_downloaded_deleted_with_their_record_and_cleaned_up()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = PlatformServices.Build(pg, clock, DynamicAssembly.Compile("t.files", Source));
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var files = session.ServiceProvider.GetRequiredService<FileStorage>();
        var blobs = provider.GetRequiredService<IBlobStore>();
        var model = production.Models.Current;
        var docTable = model.Tables.Single(t => t.Name == "doc");

        var doc = EntityTools.New(docTable);
        docTable.Field("No").SetValue(doc, "D1");
        await tables.SaveAsync(docTable, doc, null);
        doc = (await tables.ListAsync(docTable, new())).Items.Single();

        // Attachments: two files, with their type inferred from the name when missing, their size and their hash.
        var first = await files.AttachAsync(doc, @"C:\fakepath\invoice.pdf", null, new MemoryStream("%PDF-1.7"u8.ToArray()));
        Assert.Equal("invoice.pdf", first.FileName);
        Assert.Equal("application/pdf", first.ContentType);
        Assert.Equal(8, first.Size);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("%PDF-1.7"u8.ToArray())), first.Sha256);
        var second = await files.AttachAsync(doc, "photo.png", "image/png", new MemoryStream([137, 80, 78, 71]));
        Assert.True(second.IsImage);
        Assert.Equal([first.Id, second.Id], (await files.AttachmentsAsync(doc)).Select(f => f.Id));
        var download = await files.DownloadAsync(first.Id);
        Assert.Null(download!.Redirect); // local disk: the content goes through the application
        using (var reader = new StreamReader(download.Content!))
            Assert.Equal("%PDF-1.7", await reader.ReadToEndAsync());
        Assert.Equal($"files/{first.Id}", files.DownloadUrl(first.Id));   // relative to the base: goes under the environment prefix

        // Inline view: a PDF or an image is shown; anything else is downloaded even if inline is requested.
        Assert.True((await files.DownloadAsync(first.Id, inline: true))!.Inline);
        Assert.False((await files.DownloadAsync(first.Id, inline: false))!.Inline);
        Assert.Equal($"files/{first.Id}?inline=1", files.PreviewUrl(first.Id));

        // Another company does not see this company's files.
        await using (var other = PlatformServices.Session(provider, production, "Other"))
            Assert.Null(await other.ServiceProvider.GetRequiredService<FileStorage>().FindAsync(first.Id));

        // Deleting an attachment deletes its row and its object.
        await files.DeleteAsync(second.Id);
        Assert.Null(await files.FindAsync(second.Id));
        Assert.Null(await blobs.OpenReadAsync(FileStorage.KeyOf(production.DatabaseName, second.Id)));

        // From a page action.
        var runner = session.ServiceProvider.GetRequiredService<DotFoundry.Runtime.Actions.PageActionRunner>();
        var card = model.Pages.Single(p => p.Table == docTable);
        await runner.RunAsync(card, card.FindAction("AttachNote")!, DotFoundry.Runtime.Actions.ActionTarget.Rows(docTable, [doc.SystemId]));
        await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(card, card.FindAction("AttachAndFail")!, DotFoundry.Runtime.Actions.ActionTarget.Rows(docTable, [doc.SystemId])));
        Assert.Equal(["invoice.pdf", "note.txt"], (await files.AttachmentsAsync(doc)).Select(f => f.FileName));

        // A file of a [Media] field: uploaded as the field's file and the row stores its identifier.
        var logo = await files.SaveAsync("logo.svg", "image/svg+xml", new MemoryStream("<svg/>"u8.ToArray()), docTable.ClrType, "Logo");
        Assert.False((await files.DownloadAsync(logo.Id, inline: true))!.Inline); // an SVG is never shown inline
        var replaced = await files.SaveAsync("old-logo.svg", "image/svg+xml", new MemoryStream("<svg/>"u8.ToArray()), docTable.ClrType, "Logo");
        await Assert.ThrowsAsync<PlatformException>(() => files.SaveAsync("x.txt", null, new MemoryStream([1]), docTable.ClrType, "No"));
        var found = await tables.FindAsync(docTable, doc.SystemId);
        docTable.Field("Logo").SetValue(found!.Entity, logo.Id);
        await tables.SaveAsync(docTable, found.Entity, found.Version);

        // Too large.
        var limited = new FileStorage(session.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>>(), 
            EnvironmentFileStores.Single(blobs, production.DatabaseName, 4));
        await Assert.ThrowsAsync<PlatformException>(() => limited.AttachAsync(doc, "big.bin", null, new MemoryStream(new byte[5])));

        // Without permission to modify the table nothing is attached; without read permission nothing is downloaded.
        var readOnly = new FileStorage(session.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>>(), 
            EnvironmentFileStores.Single(blobs, production.DatabaseName), new OnlyPermissions(TablePermission.None));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.AttachAsync(doc, "a.txt", null, new MemoryStream([1])));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.DownloadAsync(first.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.DeleteAsync(first.Id));

        // An object without a row (an upload whose transaction rolled back).
        var stray = FileStorage.KeyOf(production.DatabaseName, Guid.CreateVersion7());
        await blobs.PutAsync(stray, new MemoryStream([1]), 1, "application/octet-stream");

        // Cleanup respects recent files...
        var cleanup = provider.GetRequiredService<StorageCleanup>();
        Assert.Equal(new StorageCleanupResult(0, 0, 0), await cleanup.CleanAsync(production));
        // ...and after the grace period deletes the field file no row references and the object without a row.
        clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(new StorageCleanupResult(0, 1, 3), await cleanup.CleanAsync(production)); // the replaced logo, the loose object and "lost.txt"
        Assert.Null(await files.FindAsync(replaced.Id));
        Assert.NotNull(await files.FindAsync(logo.Id));
        Assert.Null(await blobs.OpenReadAsync(stray));

        // Deleting the record deletes its attachments in the same transaction; its logo loses its reference and cleanup
        // collects it.
        await tables.DeleteAsync(docTable, [doc.SystemId]);
        Assert.Null(await files.FindAsync(first.Id));
        clock.Advance(TimeSpan.FromHours(25));
        var last = await cleanup.CleanAsync(production);
        Assert.Equal((0, 1, 3), (last.Attachments, last.MediaFiles, last.Objects)); // the logo and the two attachments
        Assert.Empty(await blobs.ListAsync(FileStorage.EnvironmentPrefix(production.DatabaseName)).ToListAsync());
    }

    private const string SubscriberSource = """
        [Table("inbox")] public class Inbox : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Media, Field("pdf")] public Guid? Pdf { get; set; }
            [Field("fail")] public bool Fail { get; set; }
        }

        // Like a PDF arriving through the API: an after-insert subscriber stores the file.
        public class InboxEvents
        {
            [DotFoundry.Events.EventSubscriber(typeof(Inbox), DotFoundry.Events.TableEvent.OnAfterInsert)]
            public async System.Threading.Tasks.Task Store(Inbox row, DotFoundry.Files.IFileStorage files, System.Threading.CancellationToken cancellationToken)
            {
                row.Pdf = (await files.SaveAsync("doc.pdf", "application/pdf", new System.IO.MemoryStream(new byte[] { 37, 80, 68, 70 }), typeof(Inbox), nameof(Inbox.Pdf), cancellationToken)).Id;
                await files.AttachAsync(row, "copy.pdf", "application/pdf", new System.IO.MemoryStream(new byte[] { 37, 80, 68, 70 }), cancellationToken);
                if (row.Fail) throw new PlatformException("Rejected.");
            }
        }
        """;

    [Fact]
    public async Task A_subscriber_stores_files_in_the_transaction_of_the_save()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), DynamicAssembly.Compile("t.files.sub", SubscriberSource));
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var files = session.ServiceProvider.GetRequiredService<FileStorage>();
        var inbox = production.Models.Current.Tables.Single(t => t.Name == "inbox");
        var blobs = provider.GetRequiredService<IBlobStore>();
        try
        {
            // An already closed extension execution (like the one a table source opens when described) does not stay
            // current.
            await using (var context = session.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>>().CreateDbContext())
                await DotFoundry.Runtime.Extensibility.ExtensionExecution.Begin(context, session.ServiceProvider, null).DisposeAsync();
            Assert.Null(DotFoundry.Runtime.Extensibility.ExtensionExecution.Current);

            var row = EntityTools.New(inbox);
            inbox.Field("No").SetValue(row, "I1");
            await tables.SaveAsync(inbox, row, null);
            var saved = (await tables.ListAsync(inbox, new())).Items.Single();
            var pdf = (Guid?)inbox.Field("Pdf").GetValue(saved);
            Assert.NotNull(pdf);
            Assert.NotNull(await files.FindAsync(pdf.Value));
            Assert.Equal(["copy.pdf"], (await files.AttachmentsAsync(saved)).Select(f => f.FileName));

            // If the subscriber fails, neither the row nor its files remain: they share the transaction.
            var failing = EntityTools.New(inbox);
            inbox.Field("No").SetValue(failing, "I2");
            inbox.Field("Fail").SetValue(failing, true);
            await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(inbox, failing, null));
            Assert.Single((await tables.ListAsync(inbox, new())).Items);
            Assert.Empty(await files.AttachmentsAsync(failing));
        }
        finally
        {
            // The store is shared by all tests: without this, the other tests' cleanup would count these objects.
            await blobs.DeletePrefixAsync(FileStorage.EnvironmentPrefix(production.DatabaseName));
        }
    }

    /// <summary>Fixed permissions on any table.</summary>
    private sealed class OnlyPermissions(TablePermission granted) : IPermissions
    {
        public bool Can(Type entityType, TablePermission permission) => (granted & permission) == permission;
        public bool CanRun(Type pageType) => true;
        public bool IsSuper => false;
        public void Require(Type entityType, TablePermission permission)
        {
            if (!Can(entityType, permission)) throw new PermissionDeniedException($"Denied: {entityType.Name}.");
        }
        public void RequireRun(Type pageType) { }
    }
}
