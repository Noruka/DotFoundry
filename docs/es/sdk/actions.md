# Acciones

[English](../../sdk/actions.md) · **Español**

Una página declara sus acciones como métodos con `[PageAction]`. La barra de acciones (`ActionBar`) las pinta junto a las operaciones del CRUD: las promocionadas
(`Promoted = true`) como botón propio y las demás en un menú desplegable por área (`Area`: `Process` → «Actions»,
`Navigation` → «Navigate», `Reports`, `Related`), con un submenú por `Group`. Todos los
botones de la barra son planos y van en una sola fila; las secciones (`ActionGroup`: Filters, New, selección y Delete,
promocionadas, menús, Back) se separan con una línea, y una sección que se queda vacía (sin permiso de insertar o
borrar, sin acciones permitidas para el usuario, sin nada seleccionado) no se pinta ni deja su separador. A la derecha
van solo iconos: editar la lista, el menú *Excel*, personalizar, recargar y FactBoxes.

```csharp
[Page(UsageCategory.Lists), Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list) { /* columnas */ }

    [PageAction("Block", Icon = Icon.Ban, Promoted = true, Confirm = "Block {count} customer(s)?", Destructive = true)]
    public void Block(IQueryable<Customer> selected)            // la selección de la lista
    {
        foreach (var customer in selected) customer.Blocked = true;   // se guarda al terminar
    }

    [PageAction("Customer statistics", Icon = Icon.ChartBar, Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)      // acción de página
        => context.Message($"{context.Data.Query<Customer>().Count()} customers.");

    [PageAction("Customers (scroll)", Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();
}
```

Un informe de verdad (dataset, petición, PDF y Excel) es un `[Report]` y se pone en el área con `[PageReport]`; ver
[Informes](../reports.md).

- **Firma.** Método público de instancia que devuelve `void`, `Task` o `ValueTask`. Sus parámetros, en cualquier orden:
  `ActionContext<TEntity>`, la entidad (`TEntity`), `IQueryable<TEntity>` (las filas seleccionadas), `IDataContext`,
  `ICurrentUser` y `CancellationToken`. Otra cosa es un error de metadatos `DF0011` y el paquete no se instala.
- **Ámbito.** Se deduce de los parámetros o se fija con `Scope`: con la entidad, `Record` (habilitada con la fila de la
  ficha o con exactamente una fila seleccionada en la lista); con `IQueryable`, `Selection` (una o más filas; si el
  usuario eligió «seleccionar todas las que coinciden», la consulta abarca todas las filas que cumplen los filtros,
  aunque no estén cargadas); sin filas, `Page` (siempre habilitada). En una ficha con una fila nueva sin guardar, las
  acciones de fila y de selección están deshabilitadas.
- **Transacción.** Cada ejecución abre su propio `UnitOfWorkScope`: la fila y la selección llegan rastreadas, los cambios
  que se les hagan (y lo que se añada o borre con `context.Data`) se guardan y confirman al terminar el método; si lanza,
  se revierte todo y el mensaje de una `PlatformException` se muestra en la página. La ficha guarda sus cambios
  pendientes antes de ejecutar una acción, y se vuelve a leer después; la lista se recarga.
- **Confirmación y avisos.** `Confirm` pide confirmación antes de ejecutar (`{count}` es el número de filas) y
  `Destructive` la pinta en rojo. `context.Message("…")` muestra una notificación al terminar; `context.Open<TPage>()`
  (o `Open<TPage>(fila)`) navega a otra página (su dirección); atrás vuelve.
- **Permisos.** `Permission = "…"` nombra el permiso que la acción exige. El runtime pregunta a `IPageActionAuthorizer`
  (en `DotFoundry.Runtime.Actions`) antes de mostrar y antes de ejecutar cada acción; mientras no haya sistema de permisos
  está registrado `AllowAllActions`, y el sistema de permisos lo sustituye registrando su propio autorizador. **Sin
  `Permission`**, una acción de *Process* exige `Modify` sobre la tabla de la página y las de *Navigation*,
  *Reports* y *Related*, `Read`: una acción de *Process* que solo lee lo declara con `Permission = "Read"`.
- **Errores.** Una `PlatformException` (o un error de validación) llega al usuario con su mensaje. Cualquier otra excepción
  del código de la extensión no tumba la página: el aviso dice que algo falló, con un identificador (`DF0381`), y el
  detalle va al registro de la aplicación con ese mismo identificador. Un conflicto de concurrencia es `DF0382` y un error
  de la base que no traduce ninguna regla, `DF0383`.
- **Todos los errores, todo o nada.** `CollectErrors = CollectMode.On` hace que la acción informe de todos los errores
  que encuentra en lugar de parar en el primero (las acciones de un diario lo hacen por defecto), y `NoCommit = true`
  rechaza `CommitAsync` dentro de la acción y de sus suscriptores (`DF0602`). Un error puede decir su registro y su campo
  y ofrecer botones para arreglarlo. Ver [Errores y trabajo protegido](protected-work-errors.md).
- **Acciones desde otra clase.** `[ExtendsPage<CustomerList>]` sobre una clase con métodos `[PageAction]` las
  añade a esa página, también desde otra extensión (declarando la dependencia). La
  clase necesita un constructor sin parámetros (`DF0012` si la página no existe).
- **Un archivo.** Un parámetro `ActionFile` (nombre, tipo y contenido) hace que la acción pida el archivo antes de
  ejecutarse: la UI abre un diálogo con su selector y sin archivo no se ejecuta.
  `[PageAction(Accept = ".nupkg", MaxFileSize = 32 * 1024 * 1024)]` limita los tipos y el tamaño (10 MB por defecto).
  Más de un `ActionFile`, un tamaño que no es positivo o `Accept`/`MaxFileSize` en una acción sin archivo es `DF0101`.
- **Abrir otra cosa al terminar.** `context.OpenNew<TPage>(valores)` abre la ficha nueva de una página con campos ya
  puestos (por nombre de propiedad), sin insertar nada hasta que el usuario la completa: «Copy» de un entorno abre el
  entorno nuevo con el origen y el tipo rellenos. `context.OpenFiltered<TPage>(new() { ["Campo"] = "filtro" })` abre una
  lista, un diagrama, un calendario, un kanban o un Gantt con filtros en su dirección
  (el diagrama de un solo flujo: `/flow-designer?FlowCode=STANDARD`). `context.Hyperlink(url)` navega a una dirección entera al terminar
  (el panel `/jobs`, otro entorno `/{cliente}/{entorno}/`, `?company=Main`); una dirección `http(s)` de otro sitio se abre
  en otra pestaña. `context.Show(título, texto)` enseña un diálogo con un texto largo que se puede copiar (un informe, un
  secreto que solo se ve una vez); para un aviso corto, `Message`.
- **Descargar un archivo**. `context.Download("export.csv", "text/csv", bytes)` entrega el archivo al
  navegador al terminar, sin salir de la página. Uno por acción (varios, en un ZIP). No
  pasa por el almacenamiento: `ActionDownloads` lo tiene en memoria cinco minutos bajo un vale aleatorio, para una sola
  descarga de quien ejecutó la acción (`/{cliente}/{entorno}/downloads/{vale}`). Un archivo que deba quedarse con un
  registro va por `IFileStorage`.

## Acciones que piden datos

Una acción que necesita que el usuario escriba algo antes de ejecutarse (un motivo de rechazo, a quién reasignar, una
fecha) recibe sus **opciones**: una fila de una tabla virtual sin origen.
No hace falta una tabla «de petición» con su ficha ni un
`TableSource`: la tabla no se guarda en ningún sitio.

```csharp
[Table("reject_options", Type = TableType.Virtual), Caption("Reject")]
public class RejectOptions : TableEntity
{
    [MaxLength(250), Field("reason"), Caption("Reason")] public string Reason { get; set; } = "";
    [Field("notify_requester")] public bool NotifyRequester { get; set; } = true;          // el valor por defecto lo da C#
    [MaxLength(50), Field("delegate_to"), UserCode] public string DelegateTo { get; set; } = "";   // lookup de usuarios
}

[PageAction("Reject", Icon = Icon.X)]
public void Reject(IQueryable<ApprovalStep> selected, RejectOptions options, IDataContext data)
{
    if (options.Reason.Length == 0) throw new PlatformException(T("Give a reason."));
    …
}
```

- **El diálogo.** La UI abre un diálogo con el caption de la acción y un editor por campo (los de sistema y los
  obsoletos no salen), con los mismos controles que la ficha: lookups de `[TableRelation]` y de `[UserCode]`,
  enumerados, fechas, `OnValidate`/`OnValidateAsync` de la clase y los suscriptores `OnAfterValidate`. El botón del
  diálogo ejecuta la acción; si lanza una `PlatformException`, el error sale en el diálogo con lo escrito y el usuario
  corrige y vuelve a intentarlo. Cancelar no ejecuta nada. Con `Confirm` se confirma antes de abrirlo; con un
  `ActionFile`, el archivo se pide antes.
- **Sin diálogo.** Quien ejecuta la acción por código (`PageActionRunner.RunAsync(…, options: …)`) pasa las opciones o,
  sin ellas, la acción las recibe con sus valores por defecto. Lo obligatorio lo comprueba la propia acción.
- **Errores.** Una acción con un parámetro que es una fila de una tabla que no es virtual (salvo la de la página), de
  una extensión de tabla o con dos opciones es `DF0112`.
