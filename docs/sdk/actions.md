# Actions

**English** · [Español](../es/sdk/actions.md)

A page declares its actions as methods with `[PageAction]`. The action bar (`ActionBar`) renders them next to the CRUD operations: promoted ones
(`Promoted = true`) as their own button and the rest in a dropdown menu per area (`Area`: `Process` → "Actions",
`Navigation` → "Navigate", `Reports`, `Related`), with a submenu per `Group`. All
buttons in the bar are flat and go in a single row; the sections (`ActionGroup`: Filters, New, selection and Delete,
promoted, menus, Back) are separated by a line, and a section that ends up empty (no permission to insert or
delete, no actions allowed for the user, nothing selected) is not rendered and leaves no separator. On the right
there are only icons: edit list, the *Excel* menu, personalize, reload and FactBoxes.

```csharp
[Page(UsageCategory.Lists), Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list) { /* columns */ }

    [PageAction("Block", Icon = Icon.Ban, Promoted = true, Confirm = "Block {count} customer(s)?", Destructive = true)]
    public void Block(IQueryable<Customer> selected)            // the list selection
    {
        foreach (var customer in selected) customer.Blocked = true;   // saved when it finishes
    }

    [PageAction("Customer statistics", Icon = Icon.ChartBar, Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)      // page action
        => context.Message($"{context.Data.Query<Customer>().Count()} customers.");

    [PageAction("Customers (scroll)", Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();
}
```

A real report (dataset, request page, PDF and Excel) is a `[Report]` and is placed in the area with `[PageReport]`; see
[Reports](../reports.md).

- **Signature.** A public instance method that returns `void`, `Task` or `ValueTask`. Its parameters, in any order:
  `ActionContext<TEntity>`, the entity (`TEntity`), `IQueryable<TEntity>` (the selected rows), `IDataContext`,
  `ICurrentUser` and `CancellationToken`. Anything else is a metadata error `DF0011` and the package is not installed.
- **Scope.** It is inferred from the parameters or set with `Scope`: with the entity, `Record` (enabled with the row of the
  card or with exactly one row selected in the list); with `IQueryable`, `Selection` (one or more rows; if the
  user chose "select all matching", the query covers all rows that match the filters,
  even if they are not loaded); without rows, `Page` (always enabled). On a card with a new unsaved row, the
  row and selection actions are disabled.
- **Transaction.** Each run opens its own `UnitOfWorkScope`: the row and the selection arrive tracked, the changes
  made to them (and whatever is added or deleted with `context.Data`) are saved and committed when the method ends; if it throws,
  everything is rolled back and the message of a `PlatformException` is shown on the page. The card saves its pending
  changes before running an action, and is read again afterwards with its subpages, so lines
  the action added show at once; the list is reloaded.
- **Confirmation and notices.** `Confirm` asks for confirmation before running (`{count}` is the number of rows) and
  `Destructive` renders it in red. `context.Message("...")` shows a notification at the end; `context.Open<TPage>()`
  (or `Open<TPage>(row)`) navigates to another page (its address); back returns.
- **Permissions.** `Permission = "..."` names the permission the action requires. The runtime asks `IPageActionAuthorizer`
  (in `DotFoundry.Runtime.Actions`) before showing and before running each action; while there is no permission system
  `AllowAllActions` is registered, and the permission system replaces it by registering its own authorizer. **Without
  `Permission`**, a *Process* action requires `Modify` on the page's table and *Navigation*,
  *Reports* and *Related* actions require `Read`: a *Process* action that only reads declares it with `Permission = "Read"`.
- **Errors.** A `PlatformException` (or a validation error) reaches the user with its message. Any other exception
  from the extension's code does not bring down the page: the notice says something failed, with an identifier (`DF0381`), and the
  detail goes to the application log with that same identifier. A concurrency conflict is `DF0382` and a database
  error that no rule translates, `DF0383`.
- **All the errors, all or nothing.** `CollectErrors = CollectMode.On` makes the action report every error it finds
  instead of stopping at the first one (worksheet actions do it by default), and `NoCommit = true` refuses `CommitAsync`
  inside the action and its subscribers (`DF0602`). An error can name its record and field and offer buttons to fix it.
  See [Errors and protected work](protected-work-errors.md).
- **Actions from another class.** `[ExtendsPage<CustomerList>]` on a class with `[PageAction]` methods
  adds them to that page, also from another extension (declaring the dependency). The
  class needs a parameterless constructor (`DF0012` if the page does not exist).
- **A file.** An `ActionFile` parameter (name, type and content) makes the action ask for the file before
  running: the UI opens a dialog with its picker and without a file it does not run.
  `[PageAction(Accept = ".nupkg", MaxFileSize = 32 * 1024 * 1024)]` limits the types and the size (10 MB by default).
  More than one `ActionFile`, a size that is not positive, or `Accept`/`MaxFileSize` on an action without a file is `DF0101`.
- **Shortcut.** `ShortcutKey = "F9"` runs the action from the keyboard; see [Keyboard shortcuts](#keyboard-shortcuts).
- **Long processes.** `context.OpenProgress(title, total)` shows a [progress window](progress-windows.md) with a
  *Cancel* button while the action runs.
- **Opening something else when done.** `context.OpenNew<TPage>(values)` opens the new card of a page with fields already
  set (by property name), without inserting anything until the user completes it: "Copy" on an environment opens the
  new environment with the source and type filled in. `context.OpenFiltered<TPage>(new() { ["Field"] = "filter" })` opens a
  list, a diagram, a calendar, a kanban or a Gantt with filters in its address
  (the diagram of a single flow: `/flow-designer?FlowCode=STANDARD`). `context.Hyperlink(url)` navigates to a full address when done
  (the `/jobs` dashboard, another environment `/{customer}/{environment}/`, `?company=Main`); an `http(s)` address of another site opens
  in another tab. `context.Show(title, text)` shows a dialog with a long text that can be copied (a report, a
  secret that is shown only once); for a short notice, `Message`.
- **Downloading a file**. `context.Download("export.csv", "text/csv", bytes)` delivers the file to the
  browser when done, without leaving the page. One per action (several, in a ZIP). It does not
  go through storage: `ActionDownloads` keeps it in memory for five minutes under a random token, for a single
  download by whoever ran the action (`/{customer}/{environment}/downloads/{token}`). A file that must stay with a
  record goes through `IFileStorage`.

## Keyboard shortcuts

`ShortcutKey` gives an action a key combination that runs it from anywhere on the page, as a click on its button or
menu entry would: with the same confirmation, the same checks (hidden, disabled or busy, the key does nothing) and, on a
card, after saving the field being typed in.

```csharp
[PageAction("Post", Icon = Icon.Send, Promoted = true, ShortcutKey = "F9")]
public Task Post(SalesOrder order, ActionContext<SalesOrder> context) => …;

[PageAction("Release", Group = "Status", ShortcutKey = "Ctrl+Shift+R")]   // refused: the browser's hard reload
public void Release(SalesOrder order) => …;
```

- **Writing it.** Modifiers (`Ctrl`, `Shift`, `Alt`, in any order and case) and a key, joined with `+`. The key is a
  letter, a digit, `F1`–`F12`, `Enter`, `Delete`, `Insert`, `Home`, `End`, `PageUp` or `PageDown`. A letter, a digit or
  an editing key needs `Ctrl` or `Alt`, so that typing in a field is never taken over; a function key may go alone. The
  compiler stores it as `Ctrl+Shift+Alt+Key` (`PageActionMetadata.ShortcutKey`).
- **Refused.** The shortcuts the browser or the platform already use: copy, paste, undo, select all, find, print, save,
  new tab or window, reload (`Ctrl+R`, `F5`), developer tools (`F12`, `Ctrl+Shift+I`), full screen (`F11`), the tabs
  (`Ctrl+1`…`Ctrl+9`), `F1`, the search (`Ctrl+K`), the page inspection (`Ctrl+Alt+F1`) and a few more
  (`ShortcutKeys.Reserved`). `Shift` with a digit is refused too, because most keyboards type a symbol instead. Any of
  these is `DF0640`.
- **One action per shortcut.** Two actions of a page with the same shortcut, counting those its page extensions add, is
  `DF0641`. Different pages may reuse a shortcut.
- **Where it works.** On the page itself: a list, a card, a diagram, a calendar, a kanban or a Gantt, also while typing in
  a field. A part inside a card (its lines) does not listen to shortcuts, so they never clash with the card's. A modal
  card opened from code takes the shortcuts while it is open, and the page behind gets them back when it closes.
- **Shown.** In the menu the shortcut goes at the end of the entry; on a promoted button, in its tooltip. Both carry
  `aria-keyshortcuts`, so assistive technology announces it.
- **macOS.** `Ctrl` also matches `Cmd`. `Alt` (Option) with a letter or a digit types another character on a Mac keyboard
  and does not reach the page: prefer `Ctrl+Shift+…` or a function key for actions used on Macs.

## Actions that ask for data

An action that needs the user to type something before running (a rejection reason, whom to reassign to, a
date) receives its **options**: a row of a virtual table with no source.
There is no need for a "request" table with its card or a
`TableSource`: the table is not stored anywhere.

```csharp
[Table("reject_options", Type = TableType.Virtual), Caption("Reject")]
public class RejectOptions : TableEntity
{
    [MaxLength(250), Field("reason"), Caption("Reason")] public string Reason { get; set; } = "";
    [Field("notify_requester")] public bool NotifyRequester { get; set; } = true;          // the default value comes from C#
    [MaxLength(50), Field("delegate_to"), UserCode] public string DelegateTo { get; set; } = "";   // user lookup
}

[PageAction("Reject", Icon = Icon.X)]
public void Reject(IQueryable<ApprovalStep> selected, RejectOptions options, IDataContext data)
{
    if (options.Reason.Length == 0) throw new PlatformException(T("Give a reason."));
    …
}
```

- **The dialog.** The UI opens a dialog with the action's caption and one editor per field (system and
  obsolete fields are not shown), with the same controls as the card: `[TableRelation]` and `[UserCode]` lookups,
  enums, dates, the class's `OnValidate`/`OnValidateAsync` and the `OnAfterValidate` subscribers. The dialog's
  button runs the action; if it throws a `PlatformException`, the error appears in the dialog with what was typed and the user
  corrects it and tries again. Canceling runs nothing. With `Confirm` the confirmation comes before opening it; with an
  `ActionFile`, the file is requested first.
- **Without a dialog.** Whoever runs the action from code (`PageActionRunner.RunAsync(..., options: ...)`) passes the options or,
  without them, the action receives them with their default values. Required values are checked by the action itself.
- **Errors.** An action with a parameter that is a row of a table that is not virtual (except the page's own), of
  a table extension, or with two options is `DF0112`.
