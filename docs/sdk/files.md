# Attachments and media fields

**English** · [Español](../es/sdk/files.md)

An environment's files go to its storage (by default its own database; a folder, an
S3-compatible service or a store an extension adds if platform staff choose so: [File storage](../file-storage.md)), never into the row, and travel
with it when it is copied to a sandbox. To add a store of your own (a cloud drive, an FTP server), derive from
`FileStoreHandler<TSettings>`: see [Writing a store](../file-storage.md#writing-a-store).

- **Record attachments**: `card.Attachments()` or `list.Attachments()` adds the
  *Attachments* FactBox with the record's files (in the list, those of the selected row): upload several, download and
  delete. Reading them requires being able to read the table; attaching and deleting, modifying it. Deleting the record deletes its attachments in the
  same transaction.
- **File field**: a `Guid?` with `[Media]` stores the id of a file in storage.
  The card edits it with `FieldControl.File` (the default) or `Image`, which upload the file and set its id; the list and the
  FactBoxes show the thumbnail or the download link. A file no row references anymore is deleted by the
  daily cleanup (after 24 h). `[Media]` on another type, or together with `[Key]`, `[Computed]`, `[FlowFilterField]` or
  `[TableRelation]`, is `DF0085`.

```csharp
[Table("agent")]
public class Agent : TableEntity
{
    [Key, MaxLength(20), Field("code")] public string Code { get; set; } = "";
    [Media, Field("photo"), Caption("Photo")] public Guid? Photo { get; set; }
}

// On the card: g.Field(a => a.Photo).Control(FieldControl.Image);   and   card.Attachments();
```

## PDF and image preview

A PDF or an image can be viewed without downloading it, with a single viewer
(`Shared/FilePreview`): the PDF in the browser's own viewer, inside an `iframe` (the approved exception to "only
Blueprint"), and the image with `BbImage`; for everything else it offers a download. It goes in three places:

```csharp
card.Group("Document", g => g.Field(d => d.DocumentFile).Control(FieldControl.Preview)); // on the card: the viewer and, below it, remove or upload another
list.Preview(d => d.DocumentFile);                                                        // "Preview" FactBox that follows the row
list.Preview();                                                                           // without a field: the row's first attachment
```

- `FieldControl.Preview` and `Preview(field)` are only valid on a `[Media]` field (`DF0322`). In a list cell the
  `Preview` control is the download link, like `File`. With `ReadOnly()` the card only shows the viewer, with its name and the
  buttons to open in another tab and to download.
- In the *Attachments* FactBox, clicking a file name opens the viewer in a wide side panel, with *Previous* and *Next*
  to go through the attachments.
- The viewer requests `/files/{id}?inline=1`, with the same permissions as the download. Only PDFs and raster images
  (PNG, JPEG, GIF, WebP, BMP, AVIF; `FilePreviews.CanPreview`) are served with `Content-Disposition: inline`; SVG, HTML and the
  rest are always downloaded, so that the content of an uploaded file never runs on our domain. See
  [security](../security.md#file-preview).

From code (an action, a subscriber, a job), `IFileStorage` through injection (`DotFoundry.Files`): `AttachAsync(record,
name, type, content)`, `AttachmentsAsync(record)`, `SaveAsync(name, type, content, typeof(Table), "Field")` for
a `[Media]` field, `OpenReadAsync(id)`, `DeleteAsync(id)` and `DownloadUrl(id)` (`/files/{id}`). Within that run, the
file's row is part of its transaction: if the action fails, the file is not registered (and the cleanup deletes its
content). An `OnAfterInsert` or `OnAfterModify` subscriber runs in the transaction of whoever saves (the card, the list or
an API request): it can save a file and point to it in the row, and if it fails neither the row nor the file remains.

```csharp
[PageAction("Attach summary", Icon = Icon.Paperclip, Permission = "Modify")]
public async Task AttachSummary(Ticket ticket, IFileStorage files)
{
    var text = $"Ticket {ticket.No}: {ticket.Subject}";
    await files.AttachAsync(ticket, $"{ticket.No}-summary.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)));
}
```
