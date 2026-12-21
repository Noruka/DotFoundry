# Diálogos y triggers de página

[English](../dialogs-triggers.md) · **Español**

El código de una extensión puede preguntar al usuario a mitad de una acción, hacerle elegir filas de una lista o revisar
un registro en su ficha, y una página puede reaccionar a su ciclo de vida:
al abrirse, al crear una fila, al cerrarse y al pulsar el botón «…» de un campo. La página puede guardar estado entre
llamadas y decidir qué se ve y qué se edita con un método suyo (03/12/2026, puntos 3.2 y 4.4 del repaso del sistema base).

## Preguntas al usuario

```csharp
[PageAction("Mark as won", Permission = "Modify")]
public async Task MarkWon(Opportunity opportunity, ActionContext<Opportunity> context, IEventPublisher events)
{
    if (opportunity.Amount == 0 && !await context.ConfirmAsync(T("The opportunity has no amount. Mark it as won anyway?"), false))
        return;
    await OpportunityClosing.WinAsync([opportunity], context, events);
}
```

- `IUserDialogs` (espacio `DotFoundry.Dialogs`) tiene `GuiAllowed`, `ConfirmAsync(pregunta, porDefecto)` (sí o no),
  `StrMenuAsync(opciones, porDefecto, instrucción)` (la posición elegida, o null si cancela) y `StrMenuAsync<TEnum>(…)` (un valor
  del enumerado con sus captions).
- Se pide por inyección (en una acción, un job, un suscriptor), viene en `ActionContext` y en `PageContext` (los triggers), y
  la clase estática `Dialog` da lo mismo donde no hay inyección, por ejemplo en un gancho de guardado o una regla de validación de una tabla.
- La interfaz enseña un diálogo de Blazor Blueprint: dos botones *Yes* / *No* con el foco en la respuesta por defecto, o
  un grupo de opciones con *OK* y *Cancel*. Escape o cerrar es «No» en una confirmación y cancelar en un menú.
- `[PageAction(Confirm = "…")]` sigue igual: la pregunta antes de ejecutar, sin código.
- Para avisar al usuario sin preguntar ni detenerlo, `Notify(aviso)` muestra una barra arriba de la página con botones y
  `Recall(id)` la quita; sin un usuario delante se descarta en lugar de fallar. Ver
  [Notificaciones](sdk/notifications.md).

Reglas (las tres lanzan `PlatformException` con el código):

| Código | Cuándo |
| --- | --- |
| `DF0204` | No hay usuario delante: la API, un job, un webhook, una prueba sin respuestas. El mensaje dice qué se preguntaba. Mira `GuiAllowed` antes si hay una respuesta razonable por defecto. |
| `DF0205` | Se pregunta después de escribir en la base de datos dentro de la transacción (un `SaveChangesAsync`, un `INSERT`…): la transacción quedaría abierta, con sus bloqueos, mientras el usuario decide. Pregunta antes de guardar; los cambios en memoria de filas rastreadas no cuentan. Tras un `CommitAsync` se puede volver a preguntar. |
| `DF0206` | Sin respuesta en `DotFoundry:Dialogs:Timeout` (10 minutos) o con la pestaña cerrada: cuenta como cancelada y la acción se revierte. |

## Elegir filas y abrir una ficha desde código

```csharp
[PageAction("Copy tasks from…", Icon = Icon.Copy, Area = ActionArea.Process)]
public async Task CopyTasks(Project project, ActionContext<Project> context)
{
    var source = await context.LookupAsync<ProjectList, Project>(new Dictionary<string, string> { [nameof(Project.Code)] = "<>" + project.Code });
    if (source is null) return;
    // ... copiar las tareas de source en project
}

[PageAction("Project details", Icon = Icon.FolderOpen, Area = ActionArea.Related)]
public async Task ProjectDetails(ProjectTask task, ActionContext<ProjectTask> context)
{
    var project = context.Data.Query<Project>().First(p => p.Code == task.ProjectCode);
    if (await context.RunModalAsync<ProjectCard, Project>(project))
        context.Message(T("Project {0} saved.", project.Name));
}
```

- `LookupAsync<TPage, TEntity>(filtros)` abre la lista `TPage` en un diálogo, con su búsqueda, filtros, orden y
  paginación, y devuelve la fila que elige el usuario, o null si cancela. `LookupAsync<TEntity>(filtros)` usa la lista de
  búsqueda de la tabla: `[Table(LookupPage = …)]`, su `DrillDownPage` o su primera lista, la misma que «Elegir de la lista
  completa».
- `LookupManyAsync<TPage, TEntity>(filtros)` y `LookupManyAsync<TEntity>(filtros)` dejan marcar varias filas con las
  casillas; *OK* las devuelve todas y cancelar devuelve una lista vacía.
- `filtros` asocia la clave de un campo (el nombre de la propiedad) con un filtro en sintaxis de filtros (`"<>P1"`,
  `"Open|Pending"`, `"No"`). Son fijos: el usuario no los ve ni los quita.
- Las filas elegidas se vuelven a leer en la unidad de trabajo de quien llama, así que el código puede cambiarlas y los
  cambios se guardan con la acción.
- `RunModalAsync<TPage, TEntity>(registro)` abre un registro guardado en la ficha `TPage` dentro de un diálogo y espera:
  los grupos y campos visibles de la ficha, con su validación, y la clave de solo lectura. *OK* escribe los cambios del
  usuario y devuelve true; *Cancel* o Escape los descarta y devuelve false. Un registro leído con seguimiento se recarga
  después, para que el código vea lo que cambió el usuario.
- El compilador comprueba los tipos de página: `TPage` tiene que ser una lista de `TEntity` (búsquedas) o una ficha de
  `TEntity` (ficha modal).
- Están donde están las preguntas: `IUserDialogs`, `ActionContext`, `PageContext` y la clase estática `Dialog`.
- Con una [tabla temporal](sdk/temporary-tables.md#enseñar-las-filas) en lugar de filtros (`LookupAsync<TPage, TEntity>(rows)`,
  `LookupManyAsync<TPage, TEntity>(rows)`), la lista enseña esas filas en memoria, de solo lectura, y devuelve los objetos
  de las filas que elige el usuario.
- Un proceso largo enseña una [ventana de progreso](sdk/progress-windows.md) con `OpenProgress(título, total)`, en los
  mismos sitios. No pregunta nada, así que también funciona después de escribir.

También se aplican las reglas de las preguntas (`DF0204`, `DF0205`, `DF0206`): elige y revisa antes de escribir nada. La
ficha del diálogo guarda en su propia unidad de trabajo, así que la transacción de quien llama no debe tener bloqueado ese
registro (`LockTable`, `ForUpdate`). Más comprobaciones, todas `PlatformException`:

| Código | Cuándo |
| --- | --- |
| `DF0581` | La página no está instalada en el entorno o no es de una tabla almacenada (las tablas virtuales y las consultas no se pueden elegir desde código), o la tabla no tiene lista. Sobre una tabla temporal: la página no es una lista instalada de su tabla (que puede ser virtual). |
| `DF0582` | Un filtro nombra un campo que la tabla de la página no tiene. |
| `DF0583` | `RunModalAsync` con un registro nuevo o con cambios sin guardar: la ficha enseña lo que hay en la base de datos. |
| `DF0584` | El usuario no tiene permiso para abrir la página. |

## Triggers de página

| Interfaz | Cuándo | Lo que escribe |
| --- | --- | --- |
| `IOnOpenPage` | Al abrir la lista o la ficha, una vez y antes de leer filas. Una excepción impide abrirla: el usuario ve el mensaje y *Back*. | Se confirma |
| `IOnNewRecord<T>` | Al crear una fila: en la ficha nueva y en la línea nueva de una lista editable. `previous` es la fila en la que estaba el usuario en la lista, null en una ficha. Un error se enseña y la fila queda como estaba. | Se revierte: solo cuenta lo que deja en la fila |
| `IOnQueryClosePage<T>` | Al salir de la página dentro de la aplicación (*Back*, una miga, Ctrl+K, el inicio, atrás del navegador), después de escribir lo pendiente. `false` deja al usuario en la página. No se llama al abrir una página hija (una ficha desde su lista, una línea, lo que abre una acción) ni al cerrar la pestaña. | Se confirma |
| `.AssistEdit(nameof(M))` | El botón «…» junto al campo, en la ficha y en la celda en edición. `M(T fila, PageContext context)` devuelve `void` o `Task`. Lo que deje en la fila queda pendiente como si lo hubiera escrito el usuario (pasa por las reglas de validación del campo); un error va bajo el campo. | Se confirma |

`OpenPageContext` añade a `PageContext` los filtros de una lista: `SetFilter<T>(campo, filtro)` es oculto (el usuario no
lo ve ni lo quita, como el enlace de una subpágina) y `SetDefaultFilter<T>(campo, filtro)` se ve en la columna y se quita;
no se aplica si la dirección ya trae filtros o la lista vuelve como se dejó. En una ficha los filtros no se usan.

`PageContext` da `Data`, `User`, `Now`, `Today`, `CancellationToken`, las preguntas (`Dialogs`, `ConfirmAsync`,
`StrMenuAsync`, `LookupAsync`, `LookupManyAsync`, `RunModalAsync`) y los avisos de página (`Notify`, `Recall`).

Los triggers valen en listas, subpáginas de lista y fichas. En un FactBox, una página API, un diagrama, un calendario, un
kanban o un Gantt, o con otra tabla que la de la página, son `DF0200`.

## Estado de la página y condiciones por método

```csharp
[PageState] public bool Compact { get; set; }
public bool IsFull() => !Compact;

[PageAction("Compact view", Visible = nameof(IsFull))] public void CompactView() => Compact = true;

protected override void Build(CardBuilder<Opportunity> card)
    => card.Group("Stage", g => g.Variable(() => OpenActivities).Visible(nameof(IsFull)));
```

- El runtime crea una instancia nueva de la página para cada trigger, acción, condición e `IAfterGetRecord`. Las
  propiedades `[PageState]` se copian de una a otra mientras la página está abierta: se guardan después de cada trigger y
  cada acción de la página y vuelven a su valor inicial al abrirla otra vez. Se guardan por pestaña.
- Para un valor por fila está `[PageVariable]`. Un `[PageState]` estático, sin `get`/`set` públicos, que además es
  `[PageVariable]` o fuera de una clase de página (en una extensión de página) es `DF0202`.
- `Visible(nameof(M))` en campos, grupos y subpáginas y `Editable(nameof(M))` en campos aceptan un método de la página (o de
  la extensión de página que los coloca): `bool M()`, que mira el estado, o `bool M(T fila)`. Como las condiciones con
  lambda, `Editable` se evalúa sobre la fila guardada y también en el servidor al guardar. Un método que no existe o no
  encaja es `DF0203`.
- Las condiciones `Enabled`/`Visible` de las acciones también ven el estado.

## Errores del compilador

| Código | Cuándo |
| --- | --- |
| `DF0200` | Trigger de página en un tipo de página que no lo admite o con otra tabla |
| `DF0201` | `AssistEdit` con un método que no existe o no es `M(T, PageContext)`, en un tipo de página que no edita, o en un campo de solo lectura, variable, calculado o autoincremental |
| `DF0202` | `[PageState]` mal declarado |
| `DF0203` | `Visible("M")` / `Editable("M")` sin un `bool M()` ni `bool M(T)` |

## Cómo funciona

- `DotFoundry.Runtime/Dialogs`: `DialogPresenter` (por ámbito) tiene la superficie que engancha la interfaz;
  `MainLayout` y `AdminCenterLayout` enganchan `BlazorDialogSurface`, que abre `Shared/QuestionDialog.razor` con `DialogService` en el hilo del
  circuito y cancela lo pendiente al cerrarse. Sin superficie (una petición de la API, un job) no hay usuario.
  `RuntimeUserDialogs` aplica las reglas; `ExtensionExecution.GetService(IUserDialogs)` lo da, y `Dialog` resuelve con la
  ejecución en curso.
- Una búsqueda es `PickAsync` de la superficie: `BlazorDialogSurface` abre `Pages/LookupDialog.razor` (la lista con
  `Picking`, y `PickMany` para varias filas) y devuelve el `SystemId` de las filas elegidas; `RuntimeUserDialogs` las lee con
  `IDataContext.Query<T>()` en el `PlatformDbContext` de quien llama. Una ficha modal es `RunModalAsync`: abre
  `Pages/ModalCardDialog.razor`, un `CardSession` que deja los cambios pendientes hasta *OK* (`FlushAsync`); después
  `RuntimeUserDialogs` recarga la copia rastreada de quien llama (`EntityEntry.ReloadAsync`).
- `DotFoundry.Data/WriteTrackingInterceptor` marca `PlatformDbContext.WroteInTransaction` cuando un comando dentro de una
  transacción empieza por `INSERT`, `UPDATE`, `DELETE`, `MERGE` o `TRUNCATE`, y lo vuelve a false al empezar, confirmar o
  revertir la transacción.
- `DotFoundry.Runtime/Pages/PageTriggerRunner` ejecuta los triggers y los AssistEdit, cada uno en su `UnitOfWorkScope` y su
  `ExtensionExecution`. `PageStateStore` (por circuito) guarda el estado; `PageActionRunner`, `PageRecordsRunner` y el
  ejecutor de triggers lo ponen en cada instancia. Para las condiciones por método, que la interfaz evalúa sin servicios, el
  estado viaja con cada fila leída como una variable de página oculta.
- Los constructores (`FieldBuilder`, `GroupBuilder`, `PartBuilder`) saben qué clase está construyendo porque el compilador
  la marca mientras corre `Build`; el layout guarda el método (`PageConditionRef`) para que el compilador lo compruebe.
- `PageNavigation` marca las navegaciones que abren una página hija, para no llamar a `IOnQueryClosePage` en ellas, y apunta las direcciones que solo se corrigen (`Replace`: una fila nueva recién insertada pasa a su dirección), que tampoco son salir de la página. Una lista y no un indicador: dos escrituras seguidas de una fila nueva se cruzan con sus avisos de navegación.

## Pruebas

- xunit: `PageTriggersTests` (con el kit de pruebas: `TestSession.Answer(...)` da las respuestas y `Asked` las preguntas;
  `TestPage.AssistEditAsync` y `LeaveAsync`); `FieldHelpAndLookupTests` (búsquedas, fichas modales y sus errores, sobre una
  extensión de prueba y sobre Northwind Projects); `TemporaryRecordsTests` (búsquedas sobre una tabla temporal y ventanas
  de progreso).
- Playwright: `tests/e2e/lookups.mjs` sobre Northwind Projects (*Copy tasks from…* en la ficha de proyecto, *Project
  details* en la ficha de tarea).
- Playwright: `tests/e2e/triggers.mjs` sobre Northwind CRM (*My Opportunities*, la ficha de oportunidad).
