# Progress windows

**English** · [Español](../es/sdk/progress-windows.md)

A long process tells the user how it is going with a **progress window**: a dialog over the page with a title, a bar
when the number of steps is known, a line of text and a *Cancel* button. Code opens it, updates it as it goes and closes
it with `using`.

```csharp
[PageAction("Post released orders", Icon = Icon.Send)]
public async Task PostReleased(ActionContext<SalesOrder> context)
{
    var orders = await context.Data.Query<SalesOrder>().Where(o => o.Status == OrderStatus.Released).ToListAsync();
    using var progress = context.OpenProgress(T("Posting orders"), orders.Count);
    foreach (var order in orders)
    {
        progress.Increment(order.No);       // step and text; throws DF0644 if the user cancelled
        await PostAsync(order, context.Data);
    }
    context.Message(T("{0} orders posted.", orders.Count));
}
```

## Opening and updating it

- `OpenProgress(title, total)` is in `IUserDialogs`, `ActionContext`, `PageContext` and the static `Dialog` (namespace
  `DotFoundry.Dialogs`). `total` is the number of steps; with 0 (unknown) the window shows a spinner instead of the bar.
- It returns an `IProgressDialog`: `Increment(text)` moves one step forward, `Update(current, text)` moves to a step,
  `Update(text)` changes only the text, and `Title`, `Total`, `Current` and `Text` read the values back.
- The window shows *n of total* under the bar and the latest text. It repaints a few times per second at most, so
  updating on every row costs nothing extra.
- The page repaints only while the code awaits something (a query, a save, a call): a loop that never awaits shows its
  progress when it ends.
- It asks nothing, so it can be opened and updated after writing to the database, unlike a question.
- It appears only if the work takes longer than a moment: a process that ends sooner never flashes it.

## Closing it

- `Dispose` closes it: `using var progress = …` closes it when the method ends, also when it throws.
- If the code forgets, the runtime closes it when the action, trigger or job that opened it ends.
- The user cannot close it by hand (no close button, no Escape): only *Cancel*.

## Cancelling

When the user presses *Cancel*, the button changes to *Cancelling…* and:

- The next `Increment`, `Update` or `ThrowIfCancelled()` throws a `PlatformException` with `DF0644` (*"Posting orders
  was cancelled by the user"*). Like any error, it rolls back what the action did (what was committed with `CommitAsync`
  stays, see [Locks and committing midway](data-access.md#locks-and-committing-midway)).
- Code that prefers to stop on its own terms reads `IsCancelled` before the next step, or passes `CancellationToken` to
  whatever accepts one (an HTTP call, `ToListAsync`).

## Without a user

With no user present (the API, a job, a webhook, a test without answers) the window is not shown and every call still
works: `Increment` counts, `Update` keeps the text and nothing is ever cancelled. The same code runs everywhere, with no
`GuiAllowed` check.

## Errors

| Code | When |
| --- | --- |
| `DF0644` | The user pressed *Cancel* on the progress window, and the code updated it or called `ThrowIfCancelled` |

## Tests

`TemporaryRecordsTests` covers the steps, the closing by the runtime and the rollback after *Cancel*. In the
[test kit](../extension-testing.md#page-triggers-and-questions), `session.Progress` lists the windows the code opened,
with their last values.
