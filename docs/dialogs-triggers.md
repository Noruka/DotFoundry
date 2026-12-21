# Dialogs and page triggers

**English** · [Español](es/dialogs-triggers.md)

An extension's code can ask the user a question in the middle of an action, have them pick rows from a list or review a
record on its card, and a page can react to its lifecycle:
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
  the static class `Dialog` gives the same where there is no injection, for example in a table's save hook or a validation rule.
- The UI shows a Blazor Blueprint dialog: two buttons *Yes* / *No* with focus on the default answer, or
  an option group with *OK* and *Cancel*. Escape or closing means "No" in a confirmation and cancel in a menu.
- `[PageAction(Confirm = "...")]` stays the same: the question before running, with no code.
- To tell the user something without asking or stopping, `Notify(notice)` shows a bar at the top of the page with buttons,
  and `Recall(id)` removes it; without a user present it is dropped instead of failing. See
  [Notifications](sdk/notifications.md).

Rules (all three throw `PlatformException` with the code):

| Code | When |
| --- | --- |
| `DF0204` | There is no user present: the API, a job, a webhook, a test without answers. The message says what was being asked. Check `GuiAllowed` first if there is a reasonable default answer. |
| `DF0205` | The question is asked after writing to the database inside the transaction (a `SaveChangesAsync`, an `INSERT`...): the transaction would stay open, with its locks, while the user decides. Ask before saving; in-memory changes to tracked rows do not count. After a `CommitAsync` you can ask again. |
| `DF0206` | No answer within `DotFoundry:Dialogs:Timeout` (10 minutes) or the tab was closed: it counts as canceled and the action is rolled back. |

## Picking rows and opening a card from code

```csharp
[PageAction("Copy tasks from…", Icon = Icon.Copy, Area = ActionArea.Process)]
public async Task CopyTasks(Project project, ActionContext<Project> context)
{
    var source = await context.LookupAsync<ProjectList, Project>(new Dictionary<string, string> { [nameof(Project.Code)] = "<>" + project.Code });
    if (source is null) return;
    // ... copy the tasks of source into project
}

[PageAction("Project details", Icon = Icon.FolderOpen, Area = ActionArea.Related)]
public async Task ProjectDetails(ProjectTask task, ActionContext<ProjectTask> context)
{
    var project = context.Data.Query<Project>().First(p => p.Code == task.ProjectCode);
    if (await context.RunModalAsync<ProjectCard, Project>(project))
        context.Message(T("Project {0} saved.", project.Name));
}
```

- `LookupAsync<TPage, TEntity>(filters)` opens the list `TPage` in a dialog, with its search, filters, sort and paging,
  and returns the row the user picks, or null if they cancel. `LookupAsync<TEntity>(filters)` uses the table's lookup
  list: `[Table(LookupPage = …)]`, its `DrillDownPage` or its first list, the same one as "Select from full list".
- `LookupManyAsync<TPage, TEntity>(filters)` and `LookupManyAsync<TEntity>(filters)` let the user mark several rows with
  the checkboxes; *OK* returns them all, and cancelling returns an empty list.
- `filters` maps a field key (the property name) to a filter in filter syntax (`"<>P1"`, `"Open|Pending"`, `"No"`). They
  are fixed: the user neither sees nor removes them.
- The picked rows are read again in the caller's unit of work, so the code can change them and the changes are saved
  with the action.
- `RunModalAsync<TPage, TEntity>(record)` opens a saved record on the card `TPage` in a dialog and waits: the card's
  visible groups and fields, with their validation, and the key read-only. *OK* writes the user's changes and returns
  true; *Cancel* or Escape discards them and returns false. A record read with tracking is reloaded afterwards, so the
  code sees what the user changed.
- The page types are checked by the compiler: `TPage` must be a list of `TEntity` (lookups) or a card of `TEntity`
  (modal card).
- They are available where questions are: `IUserDialogs`, `ActionContext`, `PageContext` and the static `Dialog`.
- With a [temporary table](sdk/temporary-tables.md#showing-the-rows) instead of filters (`LookupAsync<TPage, TEntity>(rows)`,
  `LookupManyAsync<TPage, TEntity>(rows)`), the list shows those rows in memory, read-only, and returns the row objects
  the user picks.
- A long process shows a [progress window](sdk/progress-windows.md) with `OpenProgress(title, total)`, in the same places.
  It asks nothing, so it also works after writing.

The question rules apply as well (`DF0204`, `DF0205`, `DF0206`): pick and review before writing anything. The card in
the dialog saves in its own unit of work, so the caller's transaction must not hold a lock on that record
(`LockTable`, `ForUpdate`). Further checks, all `PlatformException`:

| Code | When |
| --- | --- |
| `DF0581` | The page is not installed in the environment or is not over a stored table (virtual tables and queries cannot be picked from code), or the table has no list. Over a temporary table: the page is not an installed list over its table (which may be virtual). |
| `DF0582` | A filter names a field the page's table does not have. |
| `DF0583` | `RunModalAsync` with a record that is new or has unsaved changes: the card shows what is in the database. |
| `DF0584` | The user is not allowed to open the page. |

## Page triggers

| Interface | When | What it writes |
| --- | --- | --- |
| `IOnOpenPage` | When the list or card opens, once and before reading rows. An exception prevents opening it: the user sees the message and *Back*. | Committed |
| `IOnNewRecord<T>` | When a row is created: on the new card and on the new line of an editable list. `previous` is the row the user was on in the list, null on a card. An error is shown and the row stays as it was. | Rolled back: only what it leaves in the row counts |
| `IOnQueryClosePage<T>` | When leaving the page within the application (*Back*, a breadcrumb, Ctrl+K, home, the browser's back button), after writing what is pending. `false` keeps the user on the page. It is not called when opening a child page (a card from its list, a line, whatever an action opens) or when closing the tab. | Committed |
| `.AssistEdit(nameof(M))` | The "..." button next to the field, on the card and in the cell being edited. `M(T row, PageContext context)` returns `void` or `Task`. What it leaves in the row stays pending as if the user had typed it (it goes through the field's validation rules); an error goes under the field. | Committed |

`OpenPageContext` adds a list's filters to `PageContext`: `SetFilter<T>(field, filter)` is hidden (the user does not
see it or remove it, like a part's link) and `SetDefaultFilter<T>(field, filter)` is visible in the column and can be removed;
it is not applied if the address already carries filters or the list comes back as it was left. On a card filters are not used.

`PageContext` gives `Data`, `User`, `Now`, `Today`, `CancellationToken`, the questions (`Dialogs`, `ConfirmAsync`,
`StrMenuAsync`, `LookupAsync`, `LookupManyAsync`, `RunModalAsync`) and the page notices (`Notify`, `Recall`).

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
- A lookup is the surface's `PickAsync`: `BlazorDialogSurface` opens `Pages/LookupDialog.razor` (the list with
  `Picking`, and `PickMany` for several rows) and returns the `SystemId` of the picked rows; `RuntimeUserDialogs` reads them
  with `IDataContext.Query<T>()` in the caller's `PlatformDbContext`. A modal card is `RunModalAsync`: it opens
  `Pages/ModalCardDialog.razor`, a `CardSession` that keeps the changes pending until *OK* (`FlushAsync`); then
  `RuntimeUserDialogs` reloads the caller's tracked copy (`EntityEntry.ReloadAsync`).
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
  `TestPage.AssistEditAsync` and `LeaveAsync`); `FieldHelpAndLookupTests` (lookups, modal cards and their errors, on a test
  extension and on Northwind Projects); `TemporaryRecordsTests` (lookups over a temporary table and progress windows).
- Playwright: `tests/e2e/lookups.mjs` on Northwind Projects (*Copy tasks from…* on the project card, *Project details* on
  the task card).
- Playwright: `tests/e2e/triggers.mjs` on Northwind CRM (*My Opportunities*, the opportunity card).
