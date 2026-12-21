# Wizards and journals

**English** · [Español](../es/sdk/wizards-journals.md)

Two page types for guided data entry. A **wizard** walks the user through steps and writes nothing until the last
button; a **journal** is a list that is always in edit mode, where the lines of a batch are entered and then processed
together by an action.

## Wizards (`WizardPage<T>`)

A wizard guides the user through steps with fields and text, and nothing is written
until the last button. The state is a row of a **virtual table without a source** (`[Table("…", Type = TableType.Virtual)]`
without `TableSource`; `DF0220`): it lives in the circuit, starts with the class's C# values (and those of `OpenNew` if
it was opened from an action) and each field is validated when leaving it, as on the card (validation rules, relations,
field properties).

```csharp
[Table("crm_setup_wizard", Type = TableType.Virtual), Caption("Set up CRM")]
public class CrmSetupWizardState : TableEntity
{
    [MaxLength(20), Field("account_nos"), Caption("Account Nos."), NoSeriesCode] public string? AccountNos { get; set; }
    [Field("send_email"), Caption("Send email from the CRM")] public bool SendEmail { get; set; }
    [MaxLength(20), Field("email_account"), Caption("Email Account"), EmailAccountCode] public string? EmailAccount { get; set; }
}

[Page(UsageCategory.Tasks), Caption("Set up CRM")]
public class CrmSetupWizard : WizardPage<CrmSetupWizardState>
{
    protected override void Build(WizardBuilder<CrmSetupWizardState> wizard)
    {
        wizard.Step("Welcome", s => s.Icon(Icon.Sparkles).Text("This guide sets up the CRM."));
        wizard.Step("Numbering", s =>
        {
            s.Field(x => x.AccountNos).Help("Series that numbers new accounts.");
            s.Validate(x => string.IsNullOrEmpty(x.AccountNos) ? "Choose the series for accounts." : null);
        });
        wizard.Step("Email", s => { s.Optional().When(x => x.SendEmail); s.Field(x => x.EmailAccount); });
        wizard.FinishCaption("Save setup");
    }

    protected override async Task OnOpenAsync(CrmSetupWizardState state, WizardContext context) { /* read the current setup */ }
    protected override Task OnNextAsync(string step, CrmSetupWizardState state, WizardContext context) { /* check */ }
    protected override async Task FinishAsync(CrmSetupWizardState state, WizardContext context)
    {
        var setup = await context.Data.SetupAsync<CrmSetup>();
        setup.AccountNos = state.AccountNos;
        await context.Data.SaveChangesAsync(context.CancellationToken);
        context.Message(T("The CRM is set up."));
        context.Open<CrmSetupPage>();
    }
}
```

- **Steps** (`wizard.Step(caption, ...)`), in the order they are declared; the caption is the title (translated like
  the rest of the page's texts) and the name `OnNextAsync` receives. Each step has `Text` (paragraphs), `Field` (the same
  `FieldBuilder` as the card: `Help`, `Control`, `Range`...), `Description` and `Icon` for the indicator,
  `When(state => ...)` (if it is not met, the step is not shown and Back/Next skip it), `Optional()` ("Skip" button
  without validating) and `Validate(state => message or null)` when pressing "Next".
  `wizard.Layout(WizardOrientation.Vertical)` makes the indicator vertical (by default, horizontal up to five steps) and
  `FinishCaption` changes the "Finish" text.
- **Hooks**: `OnOpenAsync` on open, `OnNextAsync(step, ...)` when pressing "Next" after `Validate` (a
  `PlatformException` keeps the user on the step with the message) and `FinishAsync` when finishing. `OnOpenAsync` and
  `OnNextAsync` run in a transaction that **is always rolled back**: they read what they need and whatever they write
  does not remain. `FinishAsync` is the only one that writes, in its own transaction: if it throws, nothing is written
  and the user stays on the last step with the error and what they entered. `WizardContext` is an `ActionContext`:
  `Message`, `Open`, `OpenNew`, `Hyperlink`, `Download` and dialogs work as in an action; without `Open` or an address,
  finishing goes back.
- **Opening**: it has an address like a list (`/set-up-crm`), appears in `Ctrl+K` with its category and an action opens
  it with `context.Open<CrmSetupWizard>()` or, with starting values, `context.OpenNew<CrmSetupWizard>(values)`. Leaving
  with something entered asks first. The page must be runnable (`IPermissions.CanRun`); what `FinishAsync` writes goes
  through the acting user's permissions like any code.
- A wizard is not public or embedded, has no `[PageAction]` or parts, and a field appears in a single step and is never
  a system or obsolete field (`DF0221`, `DF0222`).
- **Runtime**: `DotFoundry.Runtime/Pages/WizardRunner` (`OpenAsync`, `Steps`, `NextAsync`, `FinishAsync`), the same one
  the UI (`Pages/WizardView`, a `BbStepper` with its own buttons) and the tests use.

Sample: "Set up CRM" in Northwind.Crm (and the "Setup wizard" action on *CRM Setup*); tests
`WizardsAndWorksheetsTests`, walkthrough `tests/e2e/wizard.mjs`.

## Journals (`WorksheetPage<T>`)

A journal is a list that is always in edit mode: the lines of a **batch** are
entered cell by cell, new ones go at the end and actions receive all the lines of the batch. What "Post" does is
written by the extension: the framework provides the batch, the lines and the totals.

```csharp
[Table("time_journal_line")]
public class TimeJournalLine : TableEntity
{
    [Key, MaxLength(20), Field("batch_name"), TableRelation<TimeJournalBatch>] public string BatchName { get; set; } = "";
    [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
    [Field("date")] public DateOnly Date { get; set; }
    [Field("hours")] public decimal Hours { get; set; }
}

[Page(UsageCategory.Tasks), Caption("Time Journal")]
public class TimeJournal : WorksheetPage<TimeJournalLine>
{
    protected override void Build(WorksheetBuilder<TimeJournalLine> sheet)
    {
        sheet.Batch<TimeJournalBatch>(l => l.BatchName, createDefault: "DEFAULT");
        sheet.Column(l => l.Date);
        sheet.Column(l => l.Hours).Total();
        sheet.NewLine(l => l.Date = DateOnly.FromDateTime(DateTime.Today));
    }

    [PageAction("Post", Promoted = true, Confirm = "Post the lines of this batch as time entries?")]
    public async Task Post(ActionContext<TimeJournalLine> context)
    {
        foreach (var line in context.Batch.ToList()) { /* one time entry per line */ context.Data.Remove(line); }
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
```

- `WorksheetBuilder<T>` is a list's `ListBuilder<T>` (`Column`, `Total`, `FilterField`, `OrderBy`, `View`,
  `FactBox`...) plus:
  - `Batch<TBatch>(line => line.Batch, createDefault)`: the batch field is part of the line's key and has
    `[TableRelation<TBatch>]`, and the batch table has a single-field key (`DF0223`). At the top, next to
    "Filters", a selector with the batches; the chosen one goes in the address as a filter on its field
    (`/time-journal?BatchName=DEFAULT`), filters the lines and fills in new ones. With `createDefault`, that batch is
    created when the journal opens if the batch table is empty (if whoever opens it can insert into it).
  - `PerUser(line => line.User)`: each user sees and creates only their own lines (fixed filter `%me` on a
    `[UserCode]` field, `DF0224` if it is not one).
  - `NewLine(line => ...)`: values of a new line, after the batch and the user.
- **On open** without a batch in the address, the journal goes to the last batch that user opened in that company
  (system table `dotfoundry.worksheet_state`) or to the first one; with no batches to choose from, it says so and does
  not open.
- **Editing**: there is no "Edit list"; cells open when clicked, "New" adds an empty line at the end (moving to the
  last page) and it is inserted when leaving it, like inline insertion. The key is filled by the batch, the user, an
  `[AutoIncrement]` or an editable column (`DF0224` if a field is left unfilled). A journal does not open a card and is
  not over a virtual table or a query (`DF0224`).
- **Actions**: the lines being edited are written before running. `ActionContext<T>.Batch` is the tracked query of
  all the lines of the open batch (and of the user, with `PerUser`), whether or not there is a selection, and `BatchKey`
  the batch; outside a journal, `Batch` is empty and `BatchKey` is null. `Selected` is still the selection.
- **Errors**: journal actions collect errors by default: "Post" checks every line and, if any is wrong, nothing is posted
  and the user sees all of them in a side panel, each with its line and field and the buttons the extension offers
  (`CollectErrors = CollectMode.Off` stops at the first one). See [Errors and protected work](protected-work-errors.md#collecting-errors-instead-of-stopping).
- **Runtime**: `DotFoundry.Runtime/Pages/WorksheetService` (`BatchesAsync`, `Filters`, `Prepare`, `LastBatchAsync`,
  `RememberAsync`) and `ActionTarget.Batch`/`BatchKey` of `PageActionRunner`; the UI is `ListView` in journal mode.

Sample: "Time Journal" and "Time Journal Batches" in Northwind.Projects 1.2 ("Post" creates time entries); tests
`WizardsAndWorksheetsTests`, walkthrough `tests/e2e/worksheet.mjs`.
