# Asistentes y diarios

[English](../../sdk/wizards-journals.md) · **Español**

Dos tipos de página para introducir datos de forma guiada. Un **asistente** lleva al usuario por pasos y no escribe
nada hasta el último botón; un **diario** es una lista siempre en edición, donde se introducen las líneas de un lote que
luego procesa una acción de una vez.

## Asistentes (`WizardPage<T>`)

Un asistente guía al usuario por pasos con campos y texto, y nada se escribe hasta el
último botón. El estado es una fila de una **tabla virtual sin origen** (`[Table("…", Type = TableType.Virtual)]` sin
`TableSource`; `DF0220`): vive en el circuito, nace con los valores de C# de la clase (y los de `OpenNew` si se abrió desde
una acción) y cada campo se valida al salir de él como en la ficha (reglas de validación, relaciones, propiedades de campo).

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

    protected override async Task OnOpenAsync(CrmSetupWizardState state, WizardContext context) { /* leer lo actual */ }
    protected override Task OnNextAsync(string step, CrmSetupWizardState state, WizardContext context) { /* comprobar */ }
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

- **Pasos** (`wizard.Step(caption, …)`), en el orden en que se declaran; el caption es el título (traducido como el resto
  de textos de la página) y el nombre que recibe `OnNextAsync`. Cada paso tiene `Text` (párrafos), `Field` (el mismo
  `FieldBuilder` de la ficha: `Help`, `Control`, `Range`…), `Description` e `Icon` para el indicador, `When(estado => …)`
  (si no se cumple, el paso no se muestra y Back/Next lo saltan), `Optional()` (botón «Skip» sin validar) y
  `Validate(estado => mensaje o null)` al pulsar «Next». `wizard.Layout(WizardOrientation.Vertical)` pone el indicador en
  vertical (por defecto, horizontal hasta cinco pasos) y `FinishCaption` cambia el texto de «Finish».
- **Ganchos**: `OnOpenAsync` al abrir, `OnNextAsync(paso, …)` al pulsar «Next» después de `Validate` (una
  `PlatformException` deja al usuario en el paso con el mensaje) y `FinishAsync` al terminar. `OnOpenAsync` y
  `OnNextAsync` corren en una transacción que **siempre se revierte**: leen lo que necesiten y lo que escriban no queda.
  `FinishAsync` es lo único que escribe, en su propia transacción: si lanza, nada queda escrito y el usuario sigue en el
  último paso con el error y lo que escribió. `WizardContext` es un `ActionContext`: `Message`, `Open`, `OpenNew`,
  `Hyperlink`, `Download` y los diálogos funcionan como en una acción; sin `Open` ni dirección, al terminar se vuelve atrás.
- **Abrir**: tiene dirección como una lista (`/set-up-crm`), sale en `Ctrl+K` con su categoría y una acción lo abre con
  `context.Open<CrmSetupWizard>()` o, con valores de partida, `context.OpenNew<CrmSetupWizard>(valores)`. Salir con algo
  escrito pregunta antes. Hace falta poder ejecutar la página (`IPermissions.CanRun`); lo que escribe `FinishAsync` pasa
  por los permisos de quien actúa como cualquier código.
- Un asistente no es público ni incrustado, no tiene `[PageAction]` ni subpáginas, y un campo sale en un solo paso y nunca
  es de sistema ni obsoleto (`DF0221`, `DF0222`).
- **Runtime**: `DotFoundry.Runtime/Pages/WizardRunner` (`OpenAsync`, `Steps`, `NextAsync`, `FinishAsync`), el mismo que usan
  la interfaz (`Pages/WizardView`, un `BbStepper` con los botones propios) y las pruebas.

Muestra: «Set up CRM» en Northwind.Crm (y la acción «Setup wizard» de *CRM Setup*); pruebas
`WizardsAndWorksheetsTests`, recorrido `tests/e2e/wizard.mjs`.

## Diarios (`WorksheetPage<T>`)

Un diario es una lista que siempre está en edición: las líneas de un **lote** se
escriben celda a celda, las nuevas van al final y las acciones reciben todas las líneas del lote. Qué hace «Post» lo
escribe la extensión: el framework da el lote, las líneas y los totales.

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
        foreach (var line in context.Batch.ToList()) { /* un parte por línea */ context.Data.Remove(line); }
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
```

- `WorksheetBuilder<T>` es el `ListBuilder<T>` de una lista (`Column`, `Total`, `FilterField`, `OrderBy`, `View`,
  `FactBox`…) más:
  - `Batch<TLote>(línea => línea.Lote, createDefault)`: el campo del lote es de la clave de la línea y tiene
    `[TableRelation<TLote>]`, y la tabla de lotes tiene una clave de un campo (`DF0223`). Arriba, junto a
    «Filters», un selector con los lotes; el elegido va en la dirección como filtro de su campo
    (`/time-journal?BatchName=DEFAULT`), filtra las líneas y rellena las nuevas. Con `createDefault`, ese lote se crea al
    abrir el diario si la tabla de lotes está vacía (si quien abre puede insertar en ella).
  - `PerUser(línea => línea.Usuario)`: cada usuario ve y crea solo sus líneas (filtro fijo `%me` sobre un campo
    `[UserCode]`, `DF0224` si no lo es).
  - `NewLine(línea => …)`: valores de una línea nueva, después del lote y del usuario.
- **Al abrir** sin lote en la dirección, el diario va al último lote que abrió ese usuario en esa empresa (tabla de
  sistema `dotfoundry.worksheet_state`) o al primero; sin lotes que elegir, lo dice y no abre.
- **Edición**: no hay «Edit list»; las celdas se abren al pulsarlas, «New» añade una línea vacía al final (pasando a la
  última página) y se inserta al salir de ella, como la inserción en línea. La clave la rellenan el lote, el usuario, un
  `[AutoIncrement]` o una columna editable (`DF0224` si queda un campo sin rellenar). Un diario no abre ficha y no es de
  una tabla virtual ni de una consulta (`DF0224`).
- **Acciones**: antes de ejecutar se escriben las líneas en curso. `ActionContext<T>.Batch` es la consulta rastreada de
  todas las líneas del lote abierto (y del usuario, con `PerUser`), haya o no selección, y `BatchKey` el lote; fuera de un
  diario, `Batch` está vacía y `BatchKey` es null. `Selected` sigue siendo la selección.
- **Errores**: las acciones de un diario recogen los errores por defecto: "Post" comprueba todas las líneas y, si alguna
  está mal, no se registra nada y el usuario las ve todas en un panel lateral, cada una con su línea, su campo y los
  botones que ofrece la extensión (`CollectErrors = CollectMode.Off` para en el primero). Ver [Errores y trabajo protegido](protected-work-errors.md#recoger-los-errores-en-lugar-de-parar).
- **Runtime**: `DotFoundry.Runtime/Pages/WorksheetService` (`BatchesAsync`, `Filters`, `Prepare`, `LastBatchAsync`,
  `RememberAsync`) y `ActionTarget.Batch`/`BatchKey` de `PageActionRunner`; la interfaz es `ListView` en modo diario.

Muestra: «Time Journal» y «Time Journal Batches» en Northwind.Projects 1.2 («Post» crea partes de horas); pruebas
`WizardsAndWorksheetsTests`, recorrido `tests/e2e/worksheet.mjs`.
