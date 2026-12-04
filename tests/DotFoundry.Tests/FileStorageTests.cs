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
/// Archivos del entorno (punto 9 del plan SaaS): campos <c>[Media]</c>, adjuntos de un registro, descarga con permisos,
/// borrado con el registro, limpieza de huérfanos y los dos almacenes (disco local siempre; S3 contra un servicio
/// compatible si se define <c>DOTFOUNDRY_TEST_S3</c>, por ejemplo <c>http://localhost:5055</c> con moto o MinIO).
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

            // Dentro de una acción, el adjunto va en su transacción: si la acción falla, no queda registrado.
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
            Assert.Null(store.DownloadUri("env/a/files/x", "x.txt", "text/plain"));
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
        Assert.SkipWhen(string.IsNullOrEmpty(serviceUrl), "Define DOTFOUNDRY_TEST_S3 (http://host:puerto de un servicio compatible con S3) para probar el almacén S3.");
        var options = new S3StorageOptions { ServiceUrl = serviceUrl, AccessKey = "test", SecretKey = "test", Bucket = "dotfoundry-" + Guid.NewGuid().ToString("N")[..12], Prefix = "tenant/" };
        using (var admin = new AmazonS3Client(new BasicAWSCredentials("test", "test"), new AmazonS3Config { ServiceURL = serviceUrl, ForcePathStyle = true, AuthenticationRegion = "us-east-1" }))
            await admin.PutBucketAsync(options.Bucket);
        using var store = new S3BlobStore(options);
        await BlobStoreContract(store);

        // La descarga es un enlace firmado al propio servicio, con el nombre original.
        await store.PutAsync("env/a/files/report", new MemoryStream("informe"u8.ToArray()), 7, "text/plain");
        var link = store.DownloadUri("env/a/files/report", "Informe año.txt", "text/plain");
        Assert.NotNull(link);
        using var http = new HttpClient();
        var response = await http.GetAsync(link);
        Assert.True(response.IsSuccessStatusCode, $"GET {link} -> {(int)response.StatusCode}");
        Assert.Equal("informe", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Lo que cualquier almacén tiene que cumplir.</summary>
    private static async Task BlobStoreContract(IBlobStore store)
    {
        await store.PutAsync("env/a/files/one", new MemoryStream("uno"u8.ToArray()), 3, "text/plain");
        await store.PutAsync("env/a/files/two", new MemoryStream("dos"u8.ToArray()), 3, "text/plain");
        await store.PutAsync("env/ab/files/other", new MemoryStream("otro"u8.ToArray()), 4, "text/plain");

        await using (var read = await store.OpenReadAsync("env/a/files/one"))
        using (var reader = new StreamReader(read!))
            Assert.Equal("uno", await reader.ReadToEndAsync());
        Assert.Null(await store.OpenReadAsync("env/a/files/missing"));
        // «env/a/» no incluye «env/ab/».
        Assert.Equal(["env/a/files/one", "env/a/files/two"], (await store.ListAsync("env/a/").ToListAsync()).Select(b => b.Key).Order());

        Assert.Equal(2, await store.CopyPrefixAsync("env/a/", "env/c/"));
        Assert.Equal(["env/c/files/one", "env/c/files/two"], (await store.ListAsync("env/c/").ToListAsync()).Select(b => b.Key).Order());
        await store.DeleteAsync("env/a/files/one");
        Assert.Equal(["env/a/files/two"], (await store.ListAsync("env/a/").ToListAsync()).Select(b => b.Key));
        Assert.Equal(2, await store.DeletePrefixAsync("env/c/"));
        Assert.Empty(await store.ListAsync("env/c/").ToListAsync());
        Assert.Single(await store.ListAsync("env/ab/").ToListAsync());
        await store.DeletePrefixAsync("env/");
    }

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
        Assert.StartsWith("inline;", S3BlobStore.ContentDisposition("factura ñ.pdf", inline: true));
        Assert.StartsWith("attachment;", S3BlobStore.ContentDisposition("factura ñ.pdf"));
    }

    [Fact]
    public void A_preview_needs_a_media_field_WK0322()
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

        // Adjuntos: dos archivos, con su tipo deducido del nombre si no viene, su tamaño y su huella.
        var first = await files.AttachAsync(doc, @"C:\fakepath\invoice.pdf", null, new MemoryStream("%PDF-1.7"u8.ToArray()));
        Assert.Equal("invoice.pdf", first.FileName);
        Assert.Equal("application/pdf", first.ContentType);
        Assert.Equal(8, first.Size);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("%PDF-1.7"u8.ToArray())), first.Sha256);
        var second = await files.AttachAsync(doc, "photo.png", "image/png", new MemoryStream([137, 80, 78, 71]));
        Assert.True(second.IsImage);
        Assert.Equal([first.Id, second.Id], (await files.AttachmentsAsync(doc)).Select(f => f.Id));
        var download = await files.DownloadAsync(first.Id);
        Assert.Null(download!.Redirect); // disco local: el contenido pasa por la aplicación
        using (var reader = new StreamReader(download.Content!))
            Assert.Equal("%PDF-1.7", await reader.ReadToEndAsync());
        Assert.Equal($"files/{first.Id}", files.DownloadUrl(first.Id));   // relativa a la base: va bajo el prefijo del entorno

        // Vista en línea (13/11/2026): un PDF o una imagen se muestran; lo demás se descarga aunque se pida en línea.
        Assert.True((await files.DownloadAsync(first.Id, inline: true))!.Inline);
        Assert.False((await files.DownloadAsync(first.Id, inline: false))!.Inline);
        Assert.Equal($"files/{first.Id}?inline=1", files.PreviewUrl(first.Id));

        // Otra empresa no ve los archivos de esta.
        await using (var other = PlatformServices.Session(provider, production, "Other"))
            Assert.Null(await other.ServiceProvider.GetRequiredService<FileStorage>().FindAsync(first.Id));

        // Borrar un adjunto borra su fila y su objeto.
        await files.DeleteAsync(second.Id);
        Assert.Null(await files.FindAsync(second.Id));
        Assert.Null(await blobs.OpenReadAsync(FileStorage.KeyOf(production.DatabaseName, second.Id)));

        // Desde una acción de página.
        var runner = session.ServiceProvider.GetRequiredService<DotFoundry.Runtime.Actions.PageActionRunner>();
        var card = model.Pages.Single(p => p.Table == docTable);
        await runner.RunAsync(card, card.FindAction("AttachNote")!, DotFoundry.Runtime.Actions.ActionTarget.Rows(docTable, [doc.SystemId]));
        await Assert.ThrowsAsync<PlatformException>(() => runner.RunAsync(card, card.FindAction("AttachAndFail")!, DotFoundry.Runtime.Actions.ActionTarget.Rows(docTable, [doc.SystemId])));
        Assert.Equal(["invoice.pdf", "note.txt"], (await files.AttachmentsAsync(doc)).Select(f => f.FileName));

        // Un archivo de un campo [Media]: se sube como archivo del campo y la fila guarda su identificador.
        var logo = await files.SaveAsync("logo.svg", "image/svg+xml", new MemoryStream("<svg/>"u8.ToArray()), docTable.ClrType, "Logo");
        Assert.False((await files.DownloadAsync(logo.Id, inline: true))!.Inline); // un SVG nunca se muestra en línea
        var replaced = await files.SaveAsync("old-logo.svg", "image/svg+xml", new MemoryStream("<svg/>"u8.ToArray()), docTable.ClrType, "Logo");
        await Assert.ThrowsAsync<PlatformException>(() => files.SaveAsync("x.txt", null, new MemoryStream([1]), docTable.ClrType, "No"));
        var found = await tables.FindAsync(docTable, doc.SystemId);
        docTable.Field("Logo").SetValue(found!.Entity, logo.Id);
        await tables.SaveAsync(docTable, found.Entity, found.Version);

        // Demasiado grande.
        var limited = new FileStorage(session.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>>(), blobs,
            new StorageOptions { MaxFileSize = 4 }, production.DatabaseName);
        await Assert.ThrowsAsync<PlatformException>(() => limited.AttachAsync(doc, "big.bin", null, new MemoryStream(new byte[5])));

        // Sin permiso para modificar la tabla no se adjunta; sin permiso de lectura no se descarga.
        var readOnly = new FileStorage(session.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>>(), blobs,
            new StorageOptions(), production.DatabaseName, new OnlyPermissions(TablePermission.None));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.AttachAsync(doc, "a.txt", null, new MemoryStream([1])));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.DownloadAsync(first.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.DeleteAsync(first.Id));

        // Un objeto sin fila (una subida cuya transacción se revirtió).
        var stray = FileStorage.KeyOf(production.DatabaseName, Guid.CreateVersion7());
        await blobs.PutAsync(stray, new MemoryStream([1]), 1, "application/octet-stream");

        // La limpieza respeta lo reciente...
        var cleanup = provider.GetRequiredService<StorageCleanup>();
        Assert.Equal(new StorageCleanupResult(0, 0, 0), await cleanup.CleanAsync(production));
        // ...y pasado el margen borra el archivo del campo que ya no referencia ninguna fila y el objeto sin fila.
        clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(new StorageCleanupResult(0, 1, 3), await cleanup.CleanAsync(production)); // el logo sustituido, el objeto suelto y «lost.txt»
        Assert.Null(await files.FindAsync(replaced.Id));
        Assert.NotNull(await files.FindAsync(logo.Id));
        Assert.Null(await blobs.OpenReadAsync(stray));

        // Borrar el registro borra sus adjuntos en la misma transacción; su logo queda sin referencia y lo recoge la limpieza.
        await tables.DeleteAsync(docTable, [doc.SystemId]);
        Assert.Null(await files.FindAsync(first.Id));
        clock.Advance(TimeSpan.FromHours(25));
        var last = await cleanup.CleanAsync(production);
        Assert.Equal((0, 1, 3), (last.Attachments, last.MediaFiles, last.Objects)); // el logo y los dos adjuntos
        Assert.Empty(await blobs.ListAsync(FileStorage.EnvironmentPrefix(production.DatabaseName)).ToListAsync());
    }

    private const string SubscriberSource = """
        [Table("inbox")] public class Inbox : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Media, Field("pdf")] public Guid? Pdf { get; set; }
            [Field("fail")] public bool Fail { get; set; }
        }

        // Como un PDF que llega por la API: un suscriptor de después de insertar guarda el archivo.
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
            // Una ejecución de extensión ya cerrada (como la que abre un origen de tabla al describirse) no queda como actual.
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

            // Si el suscriptor falla, no queda ni la fila ni sus archivos: van en la misma transacción.
            var failing = EntityTools.New(inbox);
            inbox.Field("No").SetValue(failing, "I2");
            inbox.Field("Fail").SetValue(failing, true);
            await Assert.ThrowsAsync<PlatformException>(() => tables.SaveAsync(inbox, failing, null));
            Assert.Single((await tables.ListAsync(inbox, new())).Items);
            Assert.Empty(await files.AttachmentsAsync(failing));
        }
        finally
        {
            // El almacén es el mismo para todas las pruebas: sin esto, la limpieza de las otras contaría estos objetos.
            await blobs.DeletePrefixAsync(FileStorage.EnvironmentPrefix(production.DatabaseName));
        }
    }

    /// <summary>Permisos fijos sobre cualquier tabla.</summary>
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
