# Almacenamiento de ficheros

[English](../file-storage.md) · **Español**

Dónde van los bytes de los adjuntos, de los campos `[Media]` y de los adjuntos de correo, cómo añade una extensión un
almacén propio (una unidad en la nube, un servidor FTP, un servicio de almacenamiento), cómo lo elige el personal de la
plataforma y cómo se mueven los ficheros entre almacenes. Decidido el 2026-12-16: los almacenes son handlers genéricos
que declaran extensiones normales, solo se eligen en el centro de administración y cada cambio de almacén mueve los
ficheros con una tarea de migración.

## Almacenes

Cada fichero guarda una fila en `dotfoundry.stored_file` (nombre, tipo, tamaño, SHA-256, a qué pertenece) y sus bytes en
un almacén, con la clave `env/<base de datos del entorno>/files/<id>`. La columna `storage` de la fila dice qué almacén
tiene los bytes, así que cada fichero se lee de donde está aunque una migración esté moviendo el resto:

| Almacén | Código | Dónde van los bytes |
| --- | --- | --- |
| Base de datos (por defecto) | `database` | La propia base de datos del entorno (`dotfoundry.storage_object` y `dotfoundry.storage_chunk`, trozos de 1 MB). Las copias, las copias de seguridad y la papelera llevan los ficheros con la base de datos |
| Carpeta | `local` | Una carpeta del servidor (`App_Data/storage`, o un volumen montado) |
| S3 | `s3` | Cualquier servicio compatible con S3 (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi) |
| El almacén de una extensión | El nombre completo del tipo del handler | Lo que haga el handler: ver [Escribir un almacén](#escribir-un-almacén) |

Las filas anteriores a esta columna tienen `storage` vacío: están en el almacén que usaba la plataforma cuando se creó
(`file_storage_settings.legacy_store`), que no cambia con un cambio posterior.

## Elegir el almacén

Solo el personal de la plataforma elige almacenes, en el [centro de administración](admin-center.md); instalar una
extensión nunca activa su almacén.

- **El almacén de la plataforma** (página *Almacenamiento de ficheros*, `/admin/file-storage`): Base de datos, Carpeta o
  S3 con sus ajustes, más el tamaño máximo de subida y cuánto tiempo respeta la limpieza nocturna un objeto sin fila. Lo
  usa todo entorno que no elija el suyo. *Probar conexión* lista el almacén con los ajustes guardados.
- **El almacén de un entorno** (ficha del entorno, grupo *Ficheros*, `/admin/environments/<nombre>`): vacío sigue al
  almacén de la plataforma; el campo solo ofrece los almacenes que añaden las extensiones del entorno. La página
  *Almacenes de ficheros* (`/admin/file-stores`) lista esos almacenes en todos los entornos, con sus ajustes, si su
  extensión sigue instalada, si el entorno los usa, y *Probar conexión*.

Al guardar otro almacén se comprueba que está instalado, que sus ajustes obligatorios están rellenos y, si el entorno se
ejecuta en este proceso, que responde; después se guarda la elección y se encola una migración. Desde ese momento los
ficheros nuevos van al nuevo almacén. Mientras la migración está pendiente o en curso el almacén no se puede volver a
cambiar (`DF0513`); la ficha del entorno muestra su avance y ofrece *Cancelar migración de ficheros* y, tras una fallida
o cancelada, *Reintentar migración de ficheros*. Cambiar el almacén de la plataforma encola una migración para cada
entorno activo que lo sigue, y se rechaza si alguno sigue migrando.

El almacén se resuelve por entorno y se guarda en caché 30 segundos en cada proceso, así que todas las réplicas escriben
en el nuevo almacén dentro de ese tiempo.

## La migración

`FileMigrationRunner` (un servicio en segundo plano de los procesos que ejecutan trabajos) recorre las migraciones
abiertas de los entornos cargados en su proceso; en [modo contenedor](hosting.md) lo hace el contenedor del entorno. Una
migración se reserva durante dos minutos y se renueva tras cada lote de 20 ficheros, así que dos réplicas nunca mueven el
mismo entorno.

Para cada fichero cuya fila dice que está en otro sitio:

1. Lo lee de su almacén actual a un fichero temporal y comprueba su tamaño y su SHA-256 con la fila (`DF0514` si no
   coinciden).
2. Lo escribe en el nuevo almacén, lo vuelve a leer y lo comprueba otra vez.
3. Guarda el nuevo almacén en la fila y solo entonces borra la copia antigua.

Un fichero que falla tres veces se queda donde está y se cuenta; la migración termina como *Fallida* con el último
motivo, y *Reintentar* mueve lo que queda. Un proceso que se para continúa donde estaba, porque cada fichero guarda su
propio almacén. Cuando no queda nada, espera a que caduque la caché de todas las réplicas y mira una vez más, para
recoger los ficheros subidos al almacén antiguo mientras tanto. Cancelar deja los ficheros movidos en el nuevo almacén y
el resto donde estaban; todos siguen siendo legibles.

Una extensión cuyo almacén tiene ficheros, o está elegido, no se puede desinstalar (`DF0512`): elige otro almacén y deja
que la migración termine antes. Copiar un entorno copia los objetos de su almacén de extensión solo donde ese entorno
está cargado (`DF0517` en otro caso), y la copia mantiene el mismo almacén y los mismos ajustes.

## Escribir un almacén

Una extensión añade un almacén derivando de `FileStoreHandler<TSettings>` (`DotFoundry.Files`). El compilador de
metadatos lo encuentra (no hace falta ningún atributo salvo un `[Caption]` opcional), y cada entorno que instala la
extensión lo lista en el centro de administración:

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

- La clase de ajustes tiene un constructor público sin parámetros y propiedades públicas de lectura y escritura de tipo
  `string`, `bool`, `int`, `long` o `decimal`; cualquier otra cosa es `DF0515`. `[Caption]` da nombre a un ajuste,
  `[Required]` lo hace obligatorio antes de poder elegir el almacén, y `[Secret]` lo guarda cifrado con Data Protection y
  no lo vuelve a mostrar. El personal rellena los valores de cada entorno en la ficha del almacén.
- El handler se crea en cada operación con inyección, dentro de una ejecución de extensión como cualquier código de
  extensión: las llamadas salientes pasan por `IOutboundHttp`, y un servicio de la red interna necesita una entrada en la
  [lista blanca de red privada](security.md#llamadas-salientes-de-las-extensiones).
- Se pueden sobrescribir `TestAsync` (por defecto lista un objeto), `CopyAsync` (por defecto a través de un fichero
  temporal) y `DownloadUriAsync` (un enlace temporal para el navegador; por defecto ninguno, y el contenido pasa por la
  aplicación).
- El código del almacén es el nombre completo del tipo del handler: renombrar la clase o su espacio de nombres deja
  inaccesibles los ficheros que lo usan. Las claves usan `/` y son únicas entre entornos, así que un mismo bucket o carpeta
  puede servir a varios.
- `ListAsync` tiene que devolver todos los objetos bajo el prefijo, con su tamaño y su fecha: la limpieza nocturna lo usa
  para borrar los objetos cuya fila ya no existe.

## Variables de configuración

Las variables `Storage__*` quedan obsoletas. En el primer arranque tras actualizar, si existe la sección `Storage`, la
plataforma la copia en la página *Almacenamiento de ficheros* (la clave secreta de S3, cifrada) y deja un aviso en el log;
desde entonces solo cuenta la página, y las variables se pueden quitar. Los ficheros que un almacén Carpeta anterior dejó
en `LocalPath` se siguen moviendo a la base de datos de cada entorno al arrancar cuando el almacén de la plataforma es Base
de datos.

## Errores (`DF0510`–`DF0519`)

Ver [errors.md](errors.md#almacenes-de-ficheros-df0510df0519).
