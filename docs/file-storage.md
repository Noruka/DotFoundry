# File storage

**English** · [Español](es/file-storage.md)

Where the bytes of attachments, `[Media]` fields and email attachments go, how an extension adds a store of its own
(a cloud drive, an FTP server, a storage service), how platform staff choose one and how the files move between stores.
Decided on 2026-12-16: stores are generic handlers declared by ordinary extensions, chosen only in the Admin center, and
every change of store moves the files with a migration task.

## Stores

Each file keeps a row in `dotfoundry.stored_file` (name, type, size, SHA-256, what it belongs to) and its bytes in a
store, under the key `env/<environment database>/files/<id>`. The row's `storage` column says which store holds the
bytes, so every file is read from where it is even while a migration is moving the rest:

| Store | Code | Where the bytes go |
| --- | --- | --- |
| Database (default) | `database` | The environment's own database (`dotfoundry.storage_object` and `dotfoundry.storage_chunk`, 1 MB pieces). Copies, backups and the recycle bin carry the files with the database |
| Folder | `local` | A folder on the server (`App_Data/storage`, or a mounted volume) |
| S3 | `s3` | Any S3-compatible service (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi) |
| An extension's store | The handler's full type name | Whatever the handler does: see [Writing a store](#writing-a-store) |

Rows from before this column existed have an empty `storage`: they are in the store the platform used when it was
created (`file_storage_settings.legacy_store`), which a later change does not alter.

## Choosing the store

Only platform staff choose stores, in the [Admin center](admin-center.md); installing an extension never activates its
store.

- **The platform's store** (*File storage* page, `/admin/file-storage`): Database, Folder or S3 with its settings, plus
  the maximum upload size and how long the nightly cleanup spares an object without a row. Every environment that does
  not choose its own uses it. *Test connection* lists the store with the saved settings.
- **An environment's store** (environment card, *Files* group, `/admin/environments/<name>`): empty follows the
  platform's store; the field offers only the stores the environment's extensions add. The *File stores* page
  (`/admin/file-stores`) lists those stores in every environment, with their settings, whether their extension is still
  installed, whether the environment uses them, and *Test connection*.

Saving a different store checks that it is installed, that its required settings are filled in and, where the
environment runs in this process, that it answers; then it records the choice and queues a migration. From that moment
new files go to the new store. While the migration is pending or running the store cannot change again (`DF0513`); the
environment card shows its progress and offers *Cancel file migration* and, after a failed or cancelled one, *Retry file
migration*. Changing the platform's store queues a migration for every active environment that follows it, and is
refused if any of them is still migrating.

The store is resolved per environment and cached for 30 seconds in each process, so every replica writes to the new store
within that time.

## The migration

`FileMigrationRunner` (a background service of the processes that run jobs) works through the open migrations of the
environments loaded in its process; in [container mode](hosting.md) the environment's container does it. A migration is
leased for two minutes and renewed after each batch of 20 files, so two replicas never move the same environment.

For each file whose row says it is elsewhere:

1. Read it from its current store into a temporary file and check its size and SHA-256 against the row (`DF0514` if they
   do not match).
2. Write it to the new store, read it back and check it again.
3. Record the new store on the row, and only then delete the old copy.

A file that fails three times stays where it is and is counted; the migration ends as *Failed* with the last reason, and
*Retry* moves what is left. A stopped process resumes where it was, because each file records its own store. When
nothing is left, the runner waits until the cache of every replica has expired and looks once more, to catch files
uploaded to the old store in the meantime. Cancelling leaves the moved files in the new store and the rest where they
were; both stay readable.

An extension whose store holds files, or is chosen, cannot be uninstalled (`DF0512`): choose another store and let the
migration finish first. Copying an environment copies the objects of its extension store only where that environment is
loaded (`DF0517` otherwise), and the copy keeps the same store and settings.

## Writing a store

An extension adds a store by deriving from `FileStoreHandler<TSettings>` (`DotFoundry.Files`). The metadata compiler finds
it (no attribute needed beyond an optional `[Caption]`), and each environment that installs the extension lists it in the
Admin center:

```csharp
[Caption("Example cloud storage")]
public sealed class ExampleCloudStore(IOutboundHttp http) : FileStoreHandler<ExampleCloudSettings>
{
    public override async Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken)
    {
        using var client = http.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{Settings.Url}/objects/{key}") { Content = new StreamContent(content) };
        request.Headers.Add("X-Access-Key", Settings.AccessKey);
        (await client.SendAsync(request, cancellationToken)).EnsureSuccessStatusCode();
    }

    public override Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) { … }
    public override Task DeleteAsync(string key, CancellationToken cancellationToken) { … }
    public override IAsyncEnumerable<FileStoreItem> ListAsync(string prefix, CancellationToken cancellationToken) { … }
}

public sealed class ExampleCloudSettings
{
    [Required, Caption("Address")] public string Url { get; set; } = "https://files.example.com";
    [Required, Secret, Caption("Access key")] public string AccessKey { get; set; } = "";
}
```

- The settings class has a public parameterless constructor and public read/write properties of type `string`, `bool`,
  `int`, `long` or `decimal`; anything else is `DF0515`. `[Caption]` names a setting, `[Required]` makes it mandatory
  before the store can be chosen, and `[Secret]` stores it encrypted with Data Protection and never shows it again.
  Staff fill the values in for each environment, on the store's card.
- The handler is created for every operation with injection, inside an extension execution like any extension code:
  outbound calls go through `IOutboundHttp`, and a service on the internal network needs an entry in the [private network
  allow-list](security.md#outbound-calls-from-extensions).
- `TestAsync` (by default it lists one object), `CopyAsync` (by default through a temporary file) and `DownloadUriAsync`
  (a temporary link for the browser; by default none, and the content goes through the application) can be overridden.
- The store's code is the handler's full type name: renaming the class or its namespace leaves the files that use it
  unreachable. Keys use `/` and are unique across environments, so one bucket or folder can serve several.
- `ListAsync` must return every object under the prefix, with its size and date: the nightly cleanup uses it to delete
  objects whose row is gone.

## Configuration variables

The `Storage__*` variables are deprecated. On the first start after upgrading, if the `Storage` section is present, the
platform copies it into the *File storage* page (the S3 secret key encrypted) and logs a warning; from then on only the
page counts, and the variables can be removed. Files that a previous Folder store left in `LocalPath` are still moved
into each environment's database at startup when the platform's store is Database.

## Errors (`DF0510`–`DF0519`)

See [errors.md](errors.md#file-stores-df0510df0519).
