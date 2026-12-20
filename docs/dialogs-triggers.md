# Dialogs and page triggers

**English** · [Español](es/dialogs-triggers.md)

An extension's code can ask the user a question in the middle of an action, and a page can react to its lifecycle:
when it opens, when a row is created, when it closes and when the "..." button of a field is clicked. The page can keep state between
calls and decide what is shown and what is editable with a method of its own (2026-12-03, items 3.2 and 4.4 of the base system review).

## Questions to the user

```csharp
[PageAction("Mark as won", Permission = "Modify")]
public async Task MarkWon(Opportunity opportunity, ActionContext<Opportunity> context, IEventPublisher events)
{
    if (opportunity.Amount == 0 && !await context.ConfirmAsync(T("The opportunity has no amount. Mark it as won anyway?"), false))
        return;
    await OpportunityClosing.WinAsync([opportunity], context, events);
}
```

- `IUserDialogs` (namespace `DotFoundry.Dialogs`) has `GuiAllowed`, `ConfirmAsync(question, default)` (yes or no),
  `StrMenuAsync(options, default, instruction)` (the chosen position, or null if canceled) and `StrMenuAsync<TEnum>(...)` (an enum
  value with its captions).
- It is requested by injection (in an action, a job, a subscriber), it comes in `ActionContext` and in `PageContext` (the triggers), and
  the static class `Dialog` gives the same where there is no injection, for example in a table's `OnValidateAsync`.
- The UI shows a Blazor Blueprint dialog: two buttons *Yes* / *No* with focus on the default answer, or
  an option group with *OK* and *Cancel*. Escape or closing means "No" in a confirmation and cancel in a menu.
- `[PageAction(Confirm = "...")]` stays the same: the question before running, with no code.

Rules (all three throw `PlatformException` with the code):

| Code | When |
| --- | --- |
| `DF0204` | There is no user present: the API, a job, a webhook, a test without answers. The message says what was being asked. Check `GuiAllowed` first if there is a reasonable default answer. |
| `DF0205` | The question is asked after writing to the database inside the transaction (a `SaveChangesAsync`, an `INSERT`...): the transaction would stay open, with its locks, while the user decides. Ask before saving; in-memory changes to tracked rows do not count. After a `CommitAsync` you can ask again. |
| `DF0206` | No answer within `DotFoundry:Dialogs:Timeout` (10 minutes) or the tab was closed: it counts as canceled and the action is rolled back. |

## Page triggers

| Interface | When | What it writes |
| --- | --- | --- |
| `IOnOpenPage` | When the list or card opens, once and before reading rows. An exception prevents opening it: the user sees the message and *Back*. | Committed |
| `IOnNewRecord<T>` | When a row is created: on the new card and on the new line of an editable list. `previous` is the row the user was on in the list, null on a card. An error is shown and the row stays as it was. | Rolled back: only what it leaves in the row counts |
| `IOnQueryClosePage<T>` | When leaving the page within the application (*Back*, a breadcrumb, Ctrl+K, home, the browser's back button), after writing what is pending. `false` keeps the user on the page. It is not called when opening a child page (a card from its list, a line, whatever an action opens) or when closing the tab. | Committed |
| `.AssistEdit(nameof(M))` | The "..." button next to the field, on the card and in the cell being edited. `M(T row, PageContext context)` returns `void` or `Task`. What it leaves in the row stays pending as if the user had typed it (it goes through `OnValidate`); an error goes under the field. | Committed |

`OpenPageContext` adds a list's filters to `PageContext`: `SetFilter<T>(field, filter)` is hidden (the user does not
see it or remove it, like a part's link) and `SetDefaultFilter<T>(field, filter)` is visible in the column and can be removed;
it is not applied if the address already carries filters or the list comes back as it was left. On a card filters are not used.

`PageContext` gives `Data`, `User`, `Now`, `Today`, `CancellationToken` and the questions (`Dialogs`, `ConfirmAsync`,
`StrMenuAsync`).

Triggers apply to lists, list parts and cards. In a FactBox, an API page, a diagram, a calendar, a
kanban or a Gantt, or with a table other than the page's, they are `DF0200`.

## Page state and method conditions

```csharp
[PageState] public bool Compact { get; set; }
public bool IsFull() => !Compact;

[PageAction("Compact view", Visible = nameof(IsFull))] public void CompactView() => Compact = true;

protected override void Build(CardBuilder<Opportunity> card)
    => card.Group("Stage", g => g.Variable(() => OpenActivities).Visible(nameof(IsFull)));
```

- The runtime creates a new page instance for each trigger, action, condition and `IAfterGetRecord`. The
  `[PageState]` properties are copied from one to the next while the page is open: they are saved after each trigger and
  each page action and go back to their initial value when the page is opened again. They are saved per tab.
- For a per-row value there is `[PageVariable]`. A `[PageState]` that is static, without public `get`/`set`, that is also
  `[PageVariable]`, or outside a page class (in a page extension) is `DF0202`.
- `Visible(nameof(M))` on fields, groups and parts and `Editable(nameof(M))` on fields accept a method of the page (or of
  the page extension that places them): `bool M()`, which looks at the state, or `bool M(T row)`. Like lambda
  conditions, `Editable` is evaluated on the saved row and also on the server when saving. A method that does not exist or does not
  fit is `DF0203`.
- The `Enabled`/`Visible` conditions of actions also see the state.

## Compiler errors

| Code | When |
| --- | --- |
| `DF0200` | Page trigger on a page type that does not support it or with another table |
| `DF0201` | `AssistEdit` with a method that does not exist or is not `M(T, PageContext)`, on a page type that does not edit, or on a read-only, variable, calculated or auto-increment field |
| `DF0202` | Badly declared `[PageState]` |
| `DF0203` | `Visible("M")` / `Editable("M")` without a `bool M()` or `bool M(T)` |

## How it works

- `DotFoundry.Runtime/Dialogs`: `DialogPresenter` (scoped) holds the surface the UI hooks up;
  `MainLayout` and `AdminCenterLayout` hook up `BlazorDialogSurface`, which opens `Shared/QuestionDialog.razor` with `DialogService` on the
  circuit's thread and cancels anything pending when it closes. Without a surface (an API request, a job) there is no user.
  `RuntimeUserDialogs` applies the rules; `ExtensionExecution.GetService(IUserDialogs)` provides it, and `Dialog` resolves with the
  current execution.
- `DotFoundry.Data/WriteTrackingInterceptor` sets `PlatformDbContext.WroteInTransaction` when a command inside a
  transaction starts with `INSERT`, `UPDATE`, `DELETE`, `MERGE` or `TRUNCATE`, and resets it to false when the transaction
  begins, commits or rolls back.
- `DotFoundry.Runtime/Pages/PageTriggerRunner` runs the triggers and the AssistEdits, each in its own `UnitOfWorkScope` and
  `ExtensionExecution`. `PageStateStore` (per circuit) stores the state; `PageActionRunner`, `PageRecordsRunner` and the
  trigger runner put it into each instance. For method conditions, which the UI evaluates without services, the
  state travels with each row read as a hidden page variable.
- The builders (`FieldBuilder`, `GroupBuilder`, `PartBuilder`) know which class they are building because the compiler
  marks it while `Build` runs; the layout stores the method (`PageConditionRef`) so the compiler can check it.
- `PageNavigation` marks the navigations that open a child page, so `IOnQueryClosePage` is not called for them, and records the addresses that are only corrected (`Replace`: a newly inserted row moves to its own address), which are not leaving the page either. A list and not a flag: two consecutive writes of a new row cross with their navigation notifications.

## Tests

- xunit: `PageTriggersTests` (with the test kit: `TestSession.Answer(...)` gives the answers and `Asked` the questions;
  `TestPage.AssistEditAsync` and `LeaveAsync`).
- Playwright: `tests/e2e/triggers.mjs` on Northwind CRM (*My Opportunities*, the opportunity card).
