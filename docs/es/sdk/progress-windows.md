# Ventanas de progreso

[English](../../sdk/progress-windows.md) · **Español**

Un proceso largo le cuenta al usuario cómo va con una **ventana de progreso**: un diálogo sobre la página con un título,
una barra cuando se sabe el número de pasos, una línea de texto y un botón *Cancelar*. El código la abre, la actualiza
según avanza y la cierra con `using`.

```csharp
[PageAction("Post released orders", Icon = Icon.Send)]
public async Task PostReleased(ActionContext<SalesOrder> context)
{
    var orders = await context.Data.Query<SalesOrder>().Where(o => o.Status == OrderStatus.Released).ToListAsync();
    using var progress = context.OpenProgress(T("Posting orders"), orders.Count);
    foreach (var order in orders)
    {
        progress.Increment(order.No);       // paso y texto; lanza DF0644 si el usuario canceló
        await PostAsync(order, context.Data);
    }
    context.Message(T("{0} orders posted.", orders.Count));
}
```

## Abrirla y actualizarla

- `OpenProgress(title, total)` está en `IUserDialogs`, `ActionContext`, `PageContext` y la clase estática `Dialog`
  (espacio de nombres `DotFoundry.Dialogs`). `total` es el número de pasos; con 0 (desconocido) la ventana enseña un
  indicador de carga en lugar de la barra.
- Devuelve un `IProgressDialog`: `Increment(text)` avanza un paso, `Update(current, text)` va a un paso,
  `Update(text)` solo cambia el texto, y `Title`, `Total`, `Current` y `Text` devuelven los valores.
- La ventana enseña *n de total* bajo la barra y el último texto. Se repinta como mucho unas pocas veces por segundo, así
  que actualizarla en cada fila no cuesta nada más.
- La página solo se repinta mientras el código espera algo (una consulta, un guardado, una llamada): un bucle que nunca
  espera enseña su progreso al terminar.
- No pregunta nada, así que se puede abrir y actualizar después de escribir en la base de datos, al contrario que una
  pregunta.
- Solo aparece si el trabajo tarda más de un momento: un proceso que termina antes nunca la hace parpadear.

## Cerrarla

- `Dispose` la cierra: `using var progress = …` la cierra al acabar el método, también si lanza una excepción.
- Si el código se olvida, el runtime la cierra al terminar la acción, el trigger o el trabajo que la abrió.
- El usuario no puede cerrarla a mano (sin botón de cerrar ni Escape): solo *Cancelar*.

## Cancelar

Cuando el usuario pulsa *Cancelar*, el botón pasa a *Cancelando…* y:

- El siguiente `Increment`, `Update` o `ThrowIfCancelled()` lanza una `PlatformException` con `DF0644` (*«El usuario ha
  cancelado Posting orders»*). Como cualquier error, deshace lo que hizo la acción (lo confirmado con `CommitAsync` se
  queda, ver [Bloqueos y confirmar a mitad](data-access.md#bloqueos-y-confirmar-a-mitad)).
- El código que prefiera parar a su manera lee `IsCancelled` antes del siguiente paso, o pasa `CancellationToken` a lo
  que lo acepte (una llamada HTTP, `ToListAsync`).

## Sin usuario

Sin un usuario delante (la API, un trabajo, un webhook, un test sin respuestas) la ventana no se enseña y todas las
llamadas siguen funcionando: `Increment` cuenta, `Update` guarda el texto y nada se cancela nunca. El mismo código sirve
en todas partes, sin comprobar `GuiAllowed`.

## Errores

| Código | Cuándo |
| --- | --- |
| `DF0644` | El usuario pulsó *Cancelar* en la ventana de progreso y el código la actualizó o llamó a `ThrowIfCancelled` |

## Tests

`TemporaryRecordsTests` cubre los pasos, el cierre por el runtime y la vuelta atrás después de *Cancelar*. En el
[kit de pruebas](../extension-testing.md#triggers-de-página-y-preguntas), `session.Progress` lista las ventanas que abrió
el código, con sus últimos valores.
