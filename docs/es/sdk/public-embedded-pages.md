# Páginas públicas e incrustadas

[English](../../sdk/public-embedded-pages.md) · **Español**

Las páginas las abre normalmente un usuario con sesión dentro de la aplicación. Dos opciones las abren al exterior:
una página **pública** no necesita sesión (un formulario de alta, un catálogo) y una página **incrustada** se muestra
dentro de otra aplicación mediante un enlace firmado y de corta duración.

## Páginas públicas

Una ficha o una lista puede abrirse sin sesión, como el portal de una app SaaS:

```csharp
[Page(Access = PageAccess.Public), Caption("Open a ticket")]
public class PublicTicketForm : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card) => card.Group("Your request", g =>
    {
        g.Field(t => t.Subject).FullWidth();
        g.Field(t => t.AccountNo).Help("Your customer number, as it appears on your invoices.");
        g.Field(t => t.Description).Control(FieldControl.Textarea).FullWidth();
    });
}

[Page(Access = PageAccess.Public), Caption("Our services")]
public class PublicServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Name);
        list.Column(s => s.Price).Format("N2");
        list.SourceTableView(v => v.Where(s => s.Online, "Yes"));
    }
}

[PermissionSet("NW-HELPDESK-PUBLIC", "Northwind Helpdesk: public ticket form")]
public sealed class PublicTicketPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Ticket>(TablePermission.Insert).Page<PublicTicketForm>();
}
```

- La dirección es `/{tenant}/{entorno}/public/{caption}` (`/default/production/public/open-a-ticket`), con un layout propio
  sin cabecera de la app. Una página pública no sale en Ctrl+K ni en el inicio salvo que además tenga categoría de uso.
- Una **ficha** es un formulario de alta: los campos de sus grupos con su control (sin calculados, de sistema,
  autoincrementales ni de solo lectura) y «Send», que inserta la fila por `TableService` (validaciones, ganchos, eventos y
  series como siempre) y enseña su clave como referencia. Una **lista** es de solo lectura y paginada.
- `SourceTableView` es un filtro fijo de la lista, con la sintaxis de filtros, que el
  visitante no ve ni puede quitar; también vale en una lista normal.
- El visitante usa el rol del sistema **Anonymous** (ver [seguridad](../security.md#páginas-públicas-límites)): la página
  solo se abre si ese rol puede ejecutarla e insertar (ficha) o leer (lista) su tabla, así que la extensión declara el
  conjunto de permisos y el administrador se lo asigna. Hay límites por dirección IP para aperturas y envíos.
- No pueden ser públicas las páginas de configuración, de diagrama ni de API, ni las que tienen acciones, subpáginas,
  FactBoxes o adjuntos, ni una lista con ficha, edición en línea o `DelayedInsert`: es `DF0088`.

## Páginas incrustadas

Una ficha o un diagrama se abre dentro de otra
aplicación en un iframe, sin sesión, con un enlace firmado y de corta duración. La página se declara incrustable y un cliente de la API
pide el enlace con `IEmbedLinks`, por inyección, en una acción `[ServiceEnabled]`:

```csharp
[Page(Access = PageAccess.Embedded), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }

[PageAction("Embed link", Permission = "Read"), ServiceEnabled]
public void EmbedLink(Account account, ActionContext<Account> context, IEmbedLinks links)
    => context.Hyperlink(links.Create<AccountCard>(account));            // POST …/DotFoundry.embedLink → {"value": "https://…"}

// Un diagrama, con filtros por propiedad (sintaxis de filtros):
links.Create<AccountHierarchy>(new Dictionary<string, string> { ["No"] = "NW-1000|NW-1010" }, TimeSpan.FromMinutes(5));
```

- `PageAccess.Embedded` sigue siendo una página normal dentro de la aplicación; además se puede incrustar. Solo una ficha (un
  registro) o un diagrama, y nunca sobre una tabla de configuración (`DF0326`).
- El enlace es `https://…/{tenant}/{entorno}/embed/{página}?t=…`. El token va cifrado y firmado con Data Protection (las claves
  de `DOTFOUNDRY_KEYS_PATH`) y lleva el entorno, la empresa, la página, el registro o los filtros, el cliente que lo pidió y sus
  roles. Dura 10 minutos si no se dice otra cosa, como mucho una hora. Al abrirlo se canjea y se quita de la dirección,
  y se abre **una vez**: pide un enlace nuevo cada vez que se muestre la página. Borrar el cliente o cambiar su secreto,
  sus roles o sus entornos cierra en un minuto las páginas que abrió.
- Solo lo pide un cliente de la API: la página incrustada ve lo que dejan leer los roles
  de ese cliente y es de **solo lectura** aunque esos roles den más (sin acciones, sin abrir filas, sin mover nodos).
- La ficha incrustada pinta sus grupos y sus subpáginas; no lleva FactBoxes, adjuntos ni el visor, porque la descarga de
  archivos exige sesión.
- Quién puede meterla en un iframe lo decide `DotFoundry:Embedding:AllowedOrigins` ([despliegue](../deployment.md)).

Muestra: la ficha de cuenta y la jerarquía del CRM, con las acciones `embedLink` y `hierarchyLink` de la API de cuentas.
