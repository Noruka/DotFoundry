# Páginas dinámicas: Visible, Editable y variables

[English](../../sdk/dynamic-pages.md) · **Español**

Campos visibles o editables según la fila y variables de página calculadas al leer cada registro.
Todo se evalúa en el servidor sobre la fila cargada; no hay JavaScript.

```csharp
public class OpportunityCard : CardPage<Opportunity>, IAfterGetRecord<Opportunity>
{
    [PageVariable, Caption("Open Activities")]
    public int OpenActivities { get; set; }

    public Task OnAfterGetRecordAsync(Opportunity o, RecordContext context)
    {
        OpenActivities = context.Data.Query<Activity>().Count(a => a.OpportunityNo == o.No && !a.Done);
        return Task.CompletedTask;
    }

    public bool IsOpen(Opportunity o) => !o.Closed;

    protected override void Build(CardBuilder<Opportunity> card)
    {
        card.Editable(o => !o.Closed, "This opportunity is closed and can no longer be changed.");
        card.Group("Stage", g =>
        {
            g.Field(o => o.ClosedOn).ReadOnly().Visible((Opportunity o) => o.Closed);
            g.Variable(() => OpenActivities);
        });
    }

    [PageAction("Mark as won", Enabled = nameof(IsOpen))]
    public Task MarkWon(Opportunity o, ActionContext<Opportunity> context) { … }
}
```

- **Visible**: `FieldBuilder.Visible((T r) => …)` en un campo o columna (en una lista la celda queda vacía),
  `GroupBuilder.Visible(r => …)` en un grupo y `PartBuilder.Visible(r => …)` en una subpágina o FactBox (según el registro
  anfitrión). En la ficha se reevalúa cada vez que se guarda un campo.
- **Editable**: `FieldBuilder.Editable((T r) => …)` en un campo o columna, `card.Editable(r => …, mensaje)` para toda la
  ficha (aviso arriba y todos los campos de solo lectura) y `list.Editable(r => …)` para las filas en «Edit list». Las
  reglas miran la fila **guardada**, y `TableService.SaveAsync(página, fila, versión)` las vuelve a comprobar en el
  servidor: el cambio de un campo bloqueado es `FieldValidationException`; el de una fila bloqueada, `PlatformException`
  con el mensaje de la página. Son reglas de la página: para impedir un cambio venga de donde venga, la tabla sigue
  teniendo `OnModify` y sus [reglas de validación](validations.md). Una ficha que el usuario no puede guardar (sin permiso Modify sobre la tabla, o un
  origen sin `ModifyAsync`) muestra todos los campos de solo lectura, y lo mismo un campo que el origen rellena e ignora al
  guardar: márcalo con `.ReadOnly()` para que no parezca editable.
- **Acciones**: `[PageAction(Enabled = nameof(M), Visible = nameof(M))]` con `public bool M()` o `public bool M(T record)` en la
  misma clase. Con `bool M()` es un booleano de la página, sin fila, y vale en cualquier acción:
  por ejemplo, un campo de estado de la clase o una consulta. Con `bool M(T record)` se evalúa sobre la fila, que en una
  lista es la única seleccionada; sin fila no restringe, y solo vale en acciones de una fila. Deshabilitada, el botón se apaga;
  oculta, no se pinta. Muestra en `tests/Fixtures/Acme.Customers` (ficha de cliente): «Hidden by a boolean» (`Visible`) y
  «Disabled by a boolean» (`Enabled`), ambas con `bool Off()`; lo cubre `tests/e2e/actions.mjs`.
  `PageActionRunner` las comprueba también al ejecutar (con la fila leída, si la hay). Un `M` mal
  declarado (otro tipo de retorno, otros parámetros, o `M(T)` en una acción de página) es `DF0083`.
- **Variables de página**: propiedades públicas con `[PageVariable]` en la clase de la página, pintadas con
  `list.Variable(() => X)`, `g.Variable(() => X)` o `factBox.Variable(() => X)`. La página implementa
  `IAfterGetRecord<T>` (una llamada por fila; antes de cada fila las variables vuelven a su valor inicial) y, si necesita
  leer otras tablas para todo el tramo, `IAfterGetRecords<T>` (una llamada con todas las filas antes, para no hacer una
  consulta por fila). `RecordContext` da `Data` (de solo lectura: lo que se cambie se revierte), `User`, `Now`, `Today`
  y la cancelación. Se calcula el tramo cargado (una página de la lista, la fila de la ficha o del FactBox), nunca la
  tabla entera; en la ficha, también después de cada guardado. Una variable no está en la base de datos: no se ordena,
  no se filtra ni sale en el panel de filtros (para eso están los campos calculados). Mal declaradas: `DF0084`.
- Lo que no hay: variables declaradas desde una extensión de página.
- **Estado de página y condiciones por método**: `[PageState]` en una propiedad de la página la conserva entre
  instancias mientras la página está abierta, y `.Visible(nameof(M))` / `.Editable(nameof(M))` usan un `bool M()` o
  `bool M(T)` de la página. Ver [Diálogos y triggers de página](../dialogs-triggers.md#estado-de-la-página-y-condiciones-por-método).

## Triggers de página y preguntas al usuario

Una página puede implementar `IOnOpenPage` (filtros al abrir, o negarse), `IOnNewRecord<T>` (valores de una fila nueva),
`IOnQueryClosePage<T>` (quedarse al salir) y poner un botón «…» junto a un campo con `.AssistEdit(nameof(M))`. El código
pregunta a mitad con `context.ConfirmAsync(...)` / `StrMenuAsync(...)` (o la clase estática `Dialog`), antes de escribir
en la base de datos. Muestra en Northwind CRM (*My Opportunities* y la ficha de oportunidad); guía completa en
[Diálogos y triggers de página](../dialogs-triggers.md).
