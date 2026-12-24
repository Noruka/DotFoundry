# Adjuntos y campos multimedia

[English](../../sdk/files.md) · **Español**

Los archivos de un entorno van a su almacenamiento (por defecto su propia base de datos; una carpeta, un servicio
compatible con S3 o un almacén que añada una extensión si el personal de la plataforma lo elige: [Almacenamiento de ficheros](../file-storage.md)), nunca a la fila, y viajan
con él al copiarlo a un sandbox. Para añadir un almacén propio (una unidad en la nube, un servidor FTP), deriva de
`FileStoreHandler<TSettings>`: ver [Escribir un almacén](../file-storage.md#escribir-un-almacén).

- **Adjuntos de un registro**: `card.Attachments()` o `list.Attachments()` añade el
  FactBox *Attachments* con los archivos del registro (en la lista, de la fila seleccionada): subir varios, descargar y
  borrar. Leerlos exige poder leer la tabla; adjuntar y borrar, modificarla. Borrar el registro borra sus adjuntos en la
  misma transacción.
- **Campo de archivo**: un `Guid?` con `[Media]` guarda el id de un archivo del almacenamiento.
  La ficha lo edita con `FieldControl.File` (por defecto) o `Image`, que suben el archivo y ponen su id; la lista y los
  FactBoxes enseñan la miniatura o el enlace de descarga. Un archivo que ya no referencia ninguna fila lo borra la
  limpieza diaria (pasadas 24 h). `[Media]` en otro tipo, o junto con `[Key]`, `[Computed]`, `[FlowFilterField]` o
  `[TableRelation]`, es `DF0085`.

```csharp
[Table("agent")]
public class Agent : TableEntity
{
    [Key, MaxLength(20), Field("code")] public string Code { get; set; } = "";
    [Media, Field("photo"), Caption("Photo")] public Guid? Photo { get; set; }
}

// En la ficha: g.Field(a => a.Photo).Control(FieldControl.Image);   y   card.Attachments();
```

## Vista previa de PDF e imágenes

Un PDF o una imagen se ven sin descargarlos, con un solo visor
(`Shared/FilePreview`): el PDF en el visor del propio navegador, dentro de un `iframe` (la excepción aprobada a «solo
Blueprint»), y la imagen con `BbImage`; el resto ofrece descargarlo. Va en tres sitios:

```csharp
card.Group("Document", g => g.Field(d => d.DocumentFile).Control(FieldControl.Preview)); // en la ficha: el visor y, debajo, quitar o subir otro
list.Preview(d => d.DocumentFile);                                                        // FactBox «Preview» que sigue a la fila
list.Preview();                                                                           // sin campo: el primer adjunto de la fila
```

- `FieldControl.Preview` y `Preview(campo)` solo valen en un campo `[Media]` (`DF0322`). En una celda de lista el control
  `Preview` es el enlace de descarga, como `File`. Con `ReadOnly()` la ficha solo enseña el visor, con su nombre y los
  botones de abrir en otra pestaña y descargar.
- En el FactBox *Attachments*, pulsar el nombre de un archivo abre el visor en un panel lateral ancho, con *Previous* y *Next*
  para recorrer los adjuntos.
- El visor pide `/files/{id}?inline=1`, con los mismos permisos que la descarga. Solo PDF e imágenes de mapa de bits
  (PNG, JPEG, GIF, WebP, BMP, AVIF; `FilePreviews.CanPreview`) se sirven con `Content-Disposition: inline`; SVG, HTML y el
  resto se descargan siempre, para no ejecutar en nuestro dominio el contenido de un archivo subido. Ver
  [seguridad](../security.md#vista-previa-de-archivos).

Desde código (una acción, un suscriptor, un job), `IFileStorage` por inyección (`DotFoundry.Files`): `AttachAsync(registro,
nombre, tipo, contenido)`, `AttachmentsAsync(registro)`, `SaveAsync(nombre, tipo, contenido, typeof(Tabla), "Campo")` para
un campo `[Media]`, `OpenReadAsync(id)`, `DeleteAsync(id)` y `DownloadUrl(id)` (`/files/{id}`). Dentro de esa ejecución, la
fila del archivo forma parte de su transacción: si la acción falla, el archivo no queda registrado (y la limpieza borra su
contenido). Un suscriptor de `OnAfterInsert` o `OnAfterModify` va en la transacción de quien guarda (la ficha, la lista o
una petición de la API): puede guardar un archivo y apuntarlo en la fila, y si falla no queda ni la fila ni el archivo.

```csharp
[PageAction("Attach summary", Icon = Icon.Paperclip, Permission = "Modify")]
public async Task AttachSummary(Ticket ticket, IFileStorage files)
{
    var text = $"Ticket {ticket.No}: {ticket.Subject}";
    await files.AttachAsync(ticket, $"{ticket.No}-summary.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)));
}
```
