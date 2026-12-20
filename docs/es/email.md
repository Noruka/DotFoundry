# Correo saliente

[English](../email.md) · **Español**

La plataforma envía correo desde **buzones del entorno** (SMTP o Microsoft Graph, con las credenciales cifradas) a
través de una **bandeja de salida** que envía en segundo plano con reintentos. Cada extensión elige el buzón en su propia
configuración y encola correos desde acciones, suscriptores y jobs (03/12/2026, plan «buzones de correo» del repaso del
sistema base). No hay correo entrante, plantillas con diseñador ni envíos masivos.

## Para quien administra un entorno

Las páginas están en Ctrl+K (categoría *Administration*):

| Página | Para qué |
| --- | --- |
| *Email Accounts* / *Email Account* | Los buzones: código, nombre, conector, remitente, si está habilitado y el máximo de correos por minuto. Grupos *SMTP* o *Microsoft Graph* según el conector. Acciones «Send test email» y «Set as default». |
| *Email Outbox* / *Email Outbox Entry* | La bandeja: estado, destinatarios, asunto, intentos, último error, empresa y registro de origen. Vistas *Pending*, *Failed* y *Sent*. Acciones «Retry», «Cancel» y «Show record»; la ficha enseña el cuerpo y los adjuntos. |
| *Email Setup* | Intentos máximos (6) y días que se guardan los enviados (90). |

El inicio del administrador (*Platform Administrator*) tiene el indicador **Failed emails**, que abre la bandeja.

- **Buzón por defecto.** Uno solo; es el que se usa cuando una extensión no elige. «Set as default» lo cambia.
- **Deshabilitado.** Un buzón deshabilitado no envía: sus correos esperan en la bandeja sin gastar intentos, y encolar uno
  nuevo en él da `DF0242`.
- **Probar.** «Send test email» manda ya, sin pasar por la bandeja, un correo al usuario actual (a la dirección de su
  usuario) y guarda la fecha y el resultado en *Last Test*.
- **Credenciales.** La contraseña SMTP y el secreto de cliente de Graph son campos `[Secret]`: van cifrados en la base,
  la ficha no los enseña y se cambian escribiendo uno nuevo ([campos secretos](data.md#campos-secretos)). Si se pierden
  las claves de Data Protection hay que volver a escribirlas (`DF0246`).

### SMTP

Servidor, puerto, seguridad (`None`, `STARTTLS` o `SSL/TLS on connect`), usuario y contraseña. El certificado del
servidor se valida siempre; no hay opción de saltarlo. Sin usuario no se autentica (un relé interno). Se envía con
MailKit.

### Microsoft Graph

Para un buzón de Microsoft 365 sin SMTP: la plataforma pide un token con las credenciales de una aplicación de Entra ID
(`client_credentials`) y llama a `POST /users/{From Address}/sendMail`. Paso a paso:

1. En el portal de Entra ID, *App registrations* → *New registration* (una sola cuenta, sin dirección de respuesta).
2. *API permissions* → *Add a permission* → *Microsoft Graph* → *Application permissions* → `Mail.Send`, y *Grant admin
   consent*.
3. *Certificates & secrets* → *New client secret*. Copia el valor (solo se ve una vez).
4. En la ficha del buzón: conector *Microsoft Graph*, *From Address* = el buzón que envía, *Tenant ID* (id. de
   directorio), *Client ID* (id. de aplicación) y *Client Secret*.
5. **Limita la aplicación a los buzones que debe usar**: `Mail.Send` de aplicación puede enviar como cualquier buzón del
   inquilino. En Exchange Online, con PowerShell: `New-ApplicationAccessPolicy -AppId <client id> -PolicyScopeGroupId
   <grupo con los buzones permitidos> -AccessRight RestrictAccess` (o los permisos RBAC para aplicaciones de Exchange).

*Save to Sent Items* guarda una copia en *Elementos enviados* del buzón. Un correo con adjuntos de más de 3 MB se envía
como borrador: los adjuntos grandes se suben por **sesión de carga** (trozos de 3,2 MB) y después se envía; ese camino
siempre deja la copia en *Elementos enviados*. Solo con secreto de cliente; el certificado queda para más adelante.

### Bandeja y reintentos

1. Un correo entra **Queued** con su momento de envío ya.
2. El envío en segundo plano mira la bandeja cada minuto (`DotFoundry:Email:Interval`) y enseguida que se confirma un
   correo nuevo. Toma los que tocan con `FOR UPDATE SKIP LOCKED` y los pasa a **Sending** (dos instancias del host no
   envían el mismo), sin pasar del máximo por minuto de cada buzón.
3. Enviado: **Sent**, con la fecha y el id del mensaje que dio el servidor.
4. Fallo temporal (la red, un 4xx de SMTP, un 429 o 5xx de Graph): vuelve a **Queued** y espera 1, 5, 15, 60 y 240 minutos
   según el intento; al llegar a los intentos de *Email Setup* queda **Failed**.
5. Fallo definitivo (credenciales, certificado, dirección rechazada, un servidor SMTP que exige autenticación o TLS que la
   cuenta no usa, una dirección internacionalizada que el servidor no admite, un 400 de Graph): **Failed** al momento.
6. Un **Sending** de más de 10 minutos (el proceso cayó) vuelve a la cola. En el peor caso el correo sale dos veces: es
   preferible a perderlo.

«Retry» devuelve a la cola los fallidos y cancelados con los intentos a cero; «Cancel» saca de la cola los encolados. Cada
noche se borran los enviados y cancelados de más de los días de *Email Setup* con sus adjuntos (los fallidos se quedan);
los archivos los recoge la limpieza diaria del almacenamiento.

### Opciones del host

Sección `DotFoundry:Email` (variables `DotFoundry__Email__…`), todas con valor por defecto:

| Opción | Por defecto | Para qué |
| --- | --- | --- |
| `Interval` | `00:01:00` | Cada cuánto mira la bandeja (además de al confirmarse un correo) |
| `MaxAttachmentBytes` | 25 MB | Lo que suman como mucho los adjuntos de un correo (`DF0244`) |
| `BatchSize` | 50 | Correos por pasada y entorno |
| `StuckAfter` | `00:10:00` | Cuándo un correo en envío vuelve a la cola |
| `Timeout` | `00:01:00` | Espera de la conexión SMTP y de cada llamada a Graph |
| `GraphLogin`, `GraphApi` | Nube pública de Microsoft | Otra nube de Microsoft |

## Correo de la instancia

Además de los buzones de los entornos, la instancia tiene **su propia cuenta de correo** para los correos que la propia
plataforma envía a las personas: el enlace para restablecer la contraseña, el enlace de bienvenida de un usuario nuevo y
los avisos de «contraseña cambiada», «llave de acceso añadida» y «credencial API a punto de caducar». La configura el personal de la plataforma en el centro de administración; nada de ella
vive en un entorno ni en el archivo de configuración.

| Página | Dirección | Para qué |
| --- | --- | --- |
| *Instance Email* | `/admin/instance-email` | La cuenta: activa, conector (SMTP o Microsoft Graph), remitente, los campos del conector, intentos máximos y días que se guardan los correos enviados. «Enviar correo de prueba» envía uno al momento al usuario actual y guarda el resultado en *Última prueba*. La contraseña SMTP y el secreto de cliente de Graph solo se escriben: la ficha solo dice si hay uno guardado. |
| *System Email Templates* / *System Email Template* | `/admin/system-email-templates` | Una fila por plantilla e idioma. La ficha cambia el asunto y el cuerpo, lista los marcadores que puede usar la plantilla y tiene «Enviarme una prueba» (valores de ejemplo) y «Restaurar el original». |
| *Instance Email Outbox* | `/admin/instance-email-outbox` | Los correos de la cuenta de la instancia: vistas *Pendientes*, *Con error* y *Enviados*, «Reintentar» y «Cancelar». El cuerpo no se muestra, porque puede llevar un enlace vivo. |

Las tres son solo para el personal de la plataforma.

- **Plantillas.** Cada plantilla tiene un texto en inglés de serie, traducido como cualquier texto de la interfaz; el
  personal puede sustituirlo por idioma y «Restaurar el original» vuelve al de serie. Cada persona recibe la versión de
  su idioma (el de *Mi configuración*), o la inglesa. El cuerpo es un Markdown pequeño: párrafos, `**negrita**`,
  `*cursiva*`, listas con `- ` y enlaces `[texto](https://…)`; un párrafo que solo es un enlace se dibuja como un botón.
  Los marcadores se escriben `{{Nombre}}`: `{{InstanceName}}`, `{{InstanceUrl}}`, `{{UserName}}` y `{{UserEmail}}` en
  todas las plantillas, más los propios de cada una (`{{Link}}`, `{{ExpiresInMinutes}}`…). Un marcador que la plantilla
  no tiene se rechaza al guardar (`DF0551`). Los valores se escapan, así que el nombre de un usuario no puede añadir
  enlaces ni formato.
- **Marca.** El correo se dibuja con un diseño fijo con el nombre de la instancia y el color del icono de la página
  [Marca](ui.md#marca-desde-el-admin-center) del centro de administración, y un pie que dice que se envió
  automáticamente.
- **Enlaces.** Los enlaces apuntan a `DotFoundry:PublicUrl`. Sin ella no se envía ningún enlace (y «¿Has olvidado tu
  contraseña?» no aparece), porque la dirección de una petición es la que su remitente escriba en la cabecera `Host`;
  solo en desarrollo se usa la dirección por la que se llegó a la instancia por primera vez.
- **Sin la cuenta** (o con ella desactivada) la plataforma no envía correos de sistema: «¿Has olvidado tu contraseña?» no
  aparece en la pantalla de inicio de sesión y los usuarios nuevos sin contraseña no reciben enlace de bienvenida. Una
  pantalla que tiene que enviar uno lo dice (`DF0550`).

Los correos de la instancia usan la misma bandeja, los mismos reintentos y el mismo envío de fondo que los de los
entornos, en la base de datos del plano de control. Las extensiones no pueden usar la cuenta de la instancia.

## Para quien escribe una extensión

Una extensión solo referencia el SDK: recibe `[EmailAccountCode]` e `IEmail` en el espacio `DotFoundry.Email`.

**Elegir el buzón en la configuración.** Un campo de texto con `[EmailAccountCode]` en una `SetupTable` (o en cualquier
tabla) es una relación con los buzones del entorno: en la ficha se elige de la lista, se valida y no deja borrar un buzón
que se usa. En otro tipo de campo es `DF0240`.

```csharp
using DotFoundry.Email;

[Table("approval_setup"), Caption("Approval Setup")]
public class ApprovalSetup : SetupTable
{
    [MaxLength(20), EmailAccountCode]
    [Field("notification_account"), Caption("Notification Email Account")]
    public string? NotificationAccount { get; set; }
}
```

**Encolar.** `IEmail` se recibe por inyección en acciones, suscriptores, jobs y servicios de la extensión:

```csharp
[PageAction("Send to customer", Icon = Icon.Send)]
public async Task Send(Invoice invoice, IDataContext data, IEmail email, IFileStorage files, CancellationToken cancellationToken)
{
    var setup = await data.SetupAsync<SalesSetup>();
    var culture = await email.CultureOfAsync(invoice.SalespersonCode);   // el idioma del destinatario, si es un usuario
    using (Translations.Use(culture))
    {
        await email.EnqueueAsync(new EmailMessage
        {
            To = [invoice.Email],
            Subject = T("Invoice {0}", invoice.No),
            Body = $"<p>{T("Please find attached invoice {0}.", invoice.No)}</p>",
            IsHtml = true,
            Attachments = [EmailAttachment.FromFile(invoice.PdfFile!.Value)],
            Source = invoice,
        }, account: setup.NotificationAccount, cancellationToken);   // null: el buzón por defecto
    }
}
```

- El correo se escribe **en la transacción de quien lo pide**: si la acción falla y se revierte, no sale. Devuelve el
  número del correo en la bandeja.
- Destinatarios en `To`, `Cc` y `Bcc` (cada elemento admite varias direcciones con `;`) y `ReplyTo`. Se comprueban al
  encolar (`DF0243`).
- El HTML se **sanea** al encolar: sin scripts, eventos (`onclick`), formularios ni marcos. Las imágenes en línea van como
  adjunto con `contentId` y `<img src="cid:logo">`.
- Adjuntos: `EmailAttachment.FromFile(id)` (un archivo del entorno: un campo `[Media]`, un adjunto de un registro o lo que
  guardó `IFileStorage`), `FromStream` o `FromBytes`. Se copian al encolar, así que borrar el original después no afecta.
- `Source` enlaza el correo con un registro: la bandeja lo enseña, «Show record» lo abre y llega a los eventos.
- No hay envío inmediato: todo pasa por la bandeja.

**Eventos.** Cuando un correo se envía o queda fallido, la plataforma publica `OnAfterEmailSent(EntryNo, SourceTable,
SourceRecord)` u `OnAfterEmailFailed(…, Error)`, como el sistema y en la empresa desde la que se encoló. Un suscriptor
puede marcar su documento; si lanza, el estado del correo se guarda igualmente.

```csharp
public class InvoiceEmailEvents
{
    [EventSubscriber]
    public void Sent(OnAfterEmailSent e, IDataContext data)
    {
        if (data.Query<Invoice>().FirstOrDefault(i => i.SystemId == e.SourceRecord) is { } invoice)
            invoice.EmailedAt = DateTimeOffset.UtcNow;
    }
}
```

## Permisos

Encolar no pide permisos de tabla a quien actúa: la bandeja es de la plataforma (como las series o los archivos). Para las
páginas, los conjuntos del sistema son:

- `EMAIL-VIEW`: leer la bandeja y sus adjuntos, reintentar y cancelar.
- `EMAIL-ADMIN`: además, los buzones (con sus credenciales) y *Email Setup*.

## Cómo funciona

- **Tablas** (extensión de sistema, esquema `dotfoundry`, todas del entorno: `DataPerCompany = false`):
  `email_account`, `email_outbox` (con la empresa en una columna), `email_attachment` (borrado en cascada con su correo;
  el archivo es un campo `[Media]` del almacenamiento) y `email_setup`.
- **SDK**: `DotFoundry.Sdk/Email/Email.cs`. `IEmail` lo da `ExtensionExecution` (también el contenedor de servicios de la
  extensión) como `Runtime/Email/EmailService` sobre la unidad de trabajo en curso; al confirmarse despierta el envío.
- **Envío**: `Runtime/Email/EmailDispatcher` (servicio de fondo, como los webhooks; en las pruebas se llama a mano con
  `RunOnceAsync` o `RunAsync(entorno)`), conectores `SmtpEmailConnector` (MailKit) y `GraphEmailConnector` (`HttpClient`
  con nombre `dotfoundry-email-graph`). La limpieza es el job recurrente `dotfoundry:email-retention` (Hangfire, 2:00 UTC).
- **Correo de la instancia**: el plano de control tiene las mismas tablas; su cuenta es la fila de `email_account` con
  código `SYSTEM`, y `dotfoundry_control.system_email_template` guarda solo las plantillas que cambió el personal (código
  e idioma). El envío y la limpieza recorren el plano de control además de los entornos. `Runtime/Email/SystemEmailService`
  dibuja (`SystemEmailRenderer`) y encola; cada funcionalidad registra sus plantillas como singletons
  `SystemEmailTemplateDefinition` (las de la cuenta están en `DotFoundry.Security`, `AccountEmails`).
- **Metadatos**: `[EmailAccountCode]` se compila como una relación con `dotfoundry.email_account` (`MetadataCompiler`,
  junto a `[NoSeriesCode]`).

## Errores

`DF0240`–`DF0247`, en [Códigos de error](errors.md#correo-saliente-df0240df0249); el correo de la instancia,
`DF0550`–`DF0551`, en [Correo de la instancia y recuperación de la cuenta](errors.md#correo-de-la-instancia-y-recuperación-de-la-cuenta-df0550df0559).
