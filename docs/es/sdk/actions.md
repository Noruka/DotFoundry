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
  pendientes antes de ejecutar una acción, y se vuelve a leer después con sus subpáginas, así que las
  líneas que añada la acción se ven al momento; la lista se recarga.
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
- **Atajo.** `ShortcutKey = "F9"` ejecuta la acción desde el teclado; ver [Atajos de teclado](#atajos-de-teclado).
- **Procesos largos.** `context.OpenProgress(título, total)` enseña una [ventana de progreso](progress-windows.md) con un
  botón *Cancelar* mientras la acción se ejecuta.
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

## Atajos de teclado

`ShortcutKey` da a una acción una combinación de teclas que la ejecuta desde cualquier punto de la página, igual que un
clic en su botón o en su entrada de menú: con la misma confirmación, las mismas comprobaciones (oculta, deshabilitada u
ocupada, la tecla no hace nada) y, en una ficha, después de guardar el campo en el que se está escribiendo.

```csharp
[PageAction("Post", Icon = Icon.Send, Promoted = true, ShortcutKey = "F9")]
public Task Post(SalesOrder order, ActionContext<SalesOrder> context) => …;

[PageAction("Release", Group = "Status", ShortcutKey = "Ctrl+Shift+R")]   // rechazado: la recarga forzada del navegador
public void Release(SalesOrder order) => …;
```

- **Cómo se escribe.** Modificadores (`Ctrl`, `Shift`, `Alt`, en cualquier orden y mayúsculas o minúsculas) y una tecla,
  unidos con `+`. La tecla es una letra, un dígito, `F1`–`F12`, `Enter`, `Delete`, `Insert`, `Home`, `End`, `PageUp` o
  `PageDown`. Una letra, un dígito o una tecla de edición necesitan `Ctrl` o `Alt`, para que escribir en un campo nunca
  quede capturado; una tecla de función puede ir sola. El compilador la guarda como `Ctrl+Shift+Alt+Tecla`
  (`PageActionMetadata.ShortcutKey`).
- **Rechazados.** Los atajos que ya usan el navegador o la plataforma: copiar, pegar, deshacer, seleccionar todo, buscar,
  imprimir, guardar, pestaña o ventana nueva, recargar (`Ctrl+R`, `F5`), herramientas de desarrollo (`F12`,
  `Ctrl+Shift+I`), pantalla completa (`F11`), las pestañas (`Ctrl+1`…`Ctrl+9`), `F1`, la búsqueda (`Ctrl+K`), la
  inspección de página (`Ctrl+Alt+F1`) y algunos más (`ShortcutKeys.Reserved`). También se rechaza `Shift` con un dígito,
  porque la mayoría de teclados escriben un símbolo. Cualquiera de estos es `DF0640`.
- **Una acción por atajo.** Dos acciones de una página con el mismo atajo, contando las que añaden sus extensiones de
  página, es `DF0641`. Páginas distintas pueden repetir atajo.
- **Dónde funciona.** En la propia página: una lista, una ficha, un diagrama, un calendario, un kanban o un Gantt, también
  mientras se escribe en un campo. Una parte dentro de una ficha (sus líneas) no escucha atajos, así que nunca chocan con
  los de la ficha. Una ficha modal abierta desde código se queda con los atajos mientras está abierta, y la página de
  detrás los recupera al cerrarla.
- **Visibles.** En el menú el atajo va al final de la entrada; en un botón promocionado, en su tooltip. Los dos llevan
  `aria-keyshortcuts`, para que las tecnologías de apoyo lo anuncien.
- **macOS.** `Ctrl` también vale para `Cmd`. `Alt` (Opción) con una letra o un dígito escribe otro carácter en un teclado
  de Mac y no llega a la página: para acciones que se usen en Mac, mejor `Ctrl+Shift+…` o una tecla de función.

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
