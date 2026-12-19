# Getting started: your first extension

**English** · [Español](es/getting-started.md)

This tutorial builds a small extension from an empty folder to a package installed in a running instance. Along the way it
touches the pieces almost every extension uses: tables, lists and cards, relations, calculated fields, validation,
actions, permissions, translations and tests. Each step links to the reference page that covers the topic in depth.

The extension is **Contoso Rentals**: a company rents out equipment (drills, saws, ladders) by the day. It has two tables,
`Equipment` and `Rental`; a rental takes its price from the equipment's daily rate, and retired equipment cannot be
rented.

If you prefer to read about the concepts first, start with the [SDK overview](sdk-overview.md).

## What you need

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- A DotFoundry instance where you can sign in as an administrator (step 1 shows two ways to get one).
- A PostgreSQL server for the database tests (optional: without it, those tests are skipped). The instance's own
  PostgreSQL works, or `docker run -d -p 5432:5432 -e POSTGRES_PASSWORD=postgres postgres:18`.
- An editor with C# support (Visual Studio, Rider or VS Code with the C# Dev Kit).

## 1. Run a DotFoundry instance

An extension is a NuGet package that you upload to an instance, so you need one to try it. Pick whichever is easier:

- **From the source code**, for development: clone the repository and start the host with Aspire, which also starts
  PostgreSQL in Docker. Sign in with `admin@dotfoundry.local` / `Admin12345678`.

  ```bash
  git clone https://github.com/Noruka/DotFoundry.git
  cd DotFoundry
  dotnet run --project src/DotFoundry.Host.AppHost
  ```

  [Development and testing](development.md#running) explains how to run it without Aspire against a local PostgreSQL.
- **A self-hosted instance** with Docker Compose, as you would run it in production: follow
  [Self-hosting](self-hosting.md). The administrator is the one you set in `.env`.

A new instance has one environment (`production`) with one company (`Main`) and no extensions: the home page is the
administrator's, with technical information about the environment. Press `Ctrl+K` anywhere to search for pages.

## 2. Create the extension project

Install the DotFoundry tool and run its wizard. It asks for the details of the extension, shows a summary and creates the
project from the `dotfoundry-extension` template:

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new Contoso.Rentals --publisher "Contoso Ltd" --description "Equipment rentals." --no-sample --yes
cd Contoso.Rentals
```

Without `--yes` the wizard asks for every value; without `--no-sample` the project starts with two sample tables and their
pages. All the options are in [Create an extension](extensions.md#create-an-extension). The project looks like this:

```text
Contoso.Rentals/
  Contoso.Rentals.csproj          references DotFoundry.Sdk; PackageId = the extension id
  App.cs                          [assembly: Extension("contoso.rentals", Name = "Contoso.Rentals")]
  Contoso.Rentals.Tests/          xUnit tests with the DotFoundry.Testing kit
  README.md
```

`App.cs` is the extension's identity: its id is the package id, and it also names the PostgreSQL schema where its
tables live. There is no other manifest. The extension references only `DotFoundry.Sdk`: everything it can declare or
call is in that package (see the [API reference](https://noruka.github.io/DotFoundry/api/index.html)).

As the extension grows, keep **one object per file in a folder per object type**, with the type in the file name
(`Tables/Equipment.Table.cs`, `Pages/EquipmentCard.Page.cs`). The convention is described in
[Project structure](extensions.md#project-structure); this tutorial follows it.

## 3. Declare a table

A table is a C# class that inherits from `TableEntity`, and each public property is a field; `[Key]` marks the primary
key. Names come from the C#: the class `Equipment` is the PostgreSQL table `equipment` and the property `DailyRate` the
column `daily_rate` (snake_case), and the text users see is the name split into words ("Daily Rate"). `[Caption]` is
only needed for another text (`"No."`), and `[Table("…")]` or `[Field("…")]` for another physical name. The platform
creates and updates the schema when the extension is installed; there are no migrations to write.

Start with the equipment's status, an ordinary C# enum. `[Style]` colors the value in lists and cards:

```csharp
// Enums/EquipmentStatus.Enum.cs
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public enum EquipmentStatus
{
    [Style(FieldStyle.Favorable)] Available,
    [Style(FieldStyle.Attention)] InRepair,
    [Style(FieldStyle.Subordinate)] Retired,
}
```

Then the table:

```csharp
// Tables/Equipment.Table.cs
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public class Equipment : TableEntity
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100), NotBlank]
    public string Description { get; set; } = string.Empty;

    [MinValue(0), DecimalPlaces(0, 2)]
    public decimal DailyRate { get; set; }

    public EquipmentStatus Status { get; set; } = EquipmentStatus.Available;

    public override void OnInsert() => TestField(No);
}
```

A few things to notice:

- **Default values come from C#**: a new row starts with `Status = Available` because the property says so.
- **The physical name is the identity** of a table or field. Renaming a class or property renames the table or column,
  which the platform refuses on install because the data would stay behind; to rename one that already has data, keep
  the old name with `[Table("equipment")]` or `[Field("daily_rate")]` ([Physical names](data.md#physical-names)).
- **Names are unique**: no two objects (tables, pages, reports…) of the installed extensions may share a class name,
  whatever their namespace, so give yours a prefix of your own when a name is generic.
- **Field rules** such as `[MaxLength]`, `[NotBlank]`, `[MinValue]` and `[DecimalPlaces]` are checked on the card, in
  editable lists, in the API and when code saves a row ([Field properties](extensions.md#field-properties)).
- **Hooks** (`OnInsert`, `OnModify`, `OnDelete`, `OnValidate` and their `…Async` versions) run when a row is inserted,
  changed, deleted or a field is validated. `TestField(No)` fails with a clear message if the field is empty, and `TestField(Status, EquipmentStatus.Available)` if it holds another value.
- Every table is **per company** unless you write `[Table(DataPerCompany = false)]`. The platform adds the system
  columns (`SystemId`, created and modified by and at, company) itself; see [Data and schema](data.md).

## 4. Add a list and a card

Pages are classes too. A list inherits from `ListPage<T>` and a card from `CardPage<T>`; `Build` describes what they show
and the platform renders them with Blazor Blueprint, including the action bar, filters, search, paging and saving.

```csharp
// Pages/EquipmentList.Page.cs
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Contoso.Rentals;

[Page(UsageCategory.Lists), Caption("Equipment")]
public class EquipmentList : ListPage<Equipment>
{
    protected override void Build(ListBuilder<Equipment> list)
    {
        list.Column(e => e.No).Width(120);
        list.Column(e => e.Description);
        list.Column(e => e.DailyRate).Format("N2");
        list.Column(e => e.Status);
        list.CardPage<EquipmentCard>();       // a row opens this card
        list.OrderBy(e => e.No);
    }
}
```

```csharp
// Pages/EquipmentCard.Page.cs
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Contoso.Rentals;

[Page]
public class EquipmentCard : CardPage<Equipment>
{
    protected override void Build(CardBuilder<Equipment> card)
    {
        card.Group("General", g =>
        {
            g.Field(e => e.No);
            g.Field(e => e.Description);
            g.Field(e => e.Status);
        });
        card.Group("Pricing", g => g.Field(e => e.DailyRate).Control(FieldControl.Currency));
    }
}
```

`UsageCategory.Lists` makes the list appear in the `Ctrl+K` search; the card has no category because it is opened from
the list. Every page gets its own address under the environment (`/{tenant}/{environment}/…`), and filters travel in
the query string, so any view can be bookmarked or shared. Saving is automatic: a card inserts the row as soon as its key
is complete and saves each field when you leave it; there is no Save button. Lists are read-only until the user clicks
**Edit list**.

What else a page can do (parts and FactBoxes, tabs, filters, totals, views, other page types such as wizards, journals,
calendars or kanban boards) is in the [extension SDK reference](extensions.md) and in
[Controls and layouts](components.md).

## 5. Relate two tables and calculate fields

Now the rentals. `Rental` numbers its rows itself with `[AutoIncrement]` and points to the equipment with
`[TableRelation]`, which creates a foreign key and shows a searchable dropdown on the card:

```csharp
// Tables/Rental.Table.cs
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public class Rental : TableEntity
{
    [Key, AutoIncrement, Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20), Caption("Equipment No.")]
    [TableRelation(typeof(Equipment), DisplayField = nameof(Equipment.Description))]
    public string EquipmentNo { get; set; } = string.Empty;

    [MaxLength(100)]
    public string CustomerName { get; set; } = string.Empty;

    public DateOnly StartDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [MinValue(1)]
    public int Days { get; set; } = 1;

    public decimal Amount { get; set; }

    public bool Returned { get; set; }
}
```

Back in `Equipment`, two **FlowFields** count its rentals and add up their amounts. A FlowField is not a column: the
platform calculates it in the same SQL query that reads the rows, so lists can sort and filter by it.

```csharp
// Tables/Equipment.Table.cs: the class also implements IComputedFields<Equipment>
[Computed, Caption("Rentals")]
public int RentalCount { get; private set; }

[Computed]
public decimal Revenue { get; private set; }

public static void Computed(ComputedBuilder<Equipment> c)
{
    c.Field(x => x.RentalCount).Count<Rental>((x, r) => r.EquipmentNo == x.No);
    c.Field(x => x.Revenue).Sum<Rental>(r => r.Amount, (x, r) => r.EquipmentNo == x.No);
}
```

Add `list.Column(e => e.RentalCount);` to the list and both fields to the card's "Pricing" group. Calculated values in
C# (`[Computed]`), conditional relations, drill-down and lookup are covered in
[Relations between tables](extensions.md#relations-between-tables), [Calculated fields](extensions.md#calculated-fields)
and [Computed fields](extensions.md#computed-fields).

## 6. Validate and react to changes

When the user picks the equipment or changes the number of days, the rental should be priced, and retired equipment must
be refused. `OnValidateAsync` runs when a field's new value is accepted, and receives an `IDataContext` to read other
tables:

```csharp
// Tables/Rental.Table.cs (inside the class; add `using static DotFoundry.Globalization.Translations;`)
public override async Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
{
    if (fieldName is not (nameof(EquipmentNo) or nameof(Days)) || string.IsNullOrEmpty(EquipmentNo))
        return;

    var equipment = await data.GetAsync<Equipment>(EquipmentNo);
    if (equipment.Status != EquipmentStatus.Available)
        throw new FieldValidationException(nameof(EquipmentNo), T("Equipment {0} is not available.", equipment.No));
    Amount = equipment.DailyRate * Days;
}
```

- An exception rolls back everything the operation did and its message reaches the user next to the field.
- `T("…")` marks a message for translation (step 9). The analyzer warns (`DF0092`) about user messages that are not.
- Data access is plain EF Core and LINQ through `IDataContext`: `Query<T>()`, `GetAsync`, `FindAsync`, `Add`,
  `Remove`. Every operation runs in one transaction that commits when it ends without an exception; queries see the
  changes not saved yet. See [Data access: hooks and queries](extensions.md#data-access-hooks-and-queries).
- To react to changes in **another** extension's tables, subscribe to its events instead of changing its code
  ([Events between extensions](extensions.md#events-between-extensions)).

Add a `RentalList` and a `RentalCard` like the equipment ones (the list ordered by `EntryNo` descending).

## 7. Add actions

An action is a public method with `[PageAction]` on a page. It appears in the action bar (with `Promoted = true`) or in the
menu of its area, runs in its own transaction and receives what it asks for: the row, the selected rows as an
`IQueryable<T>`, an `ActionContext<T>` or any service. Changes to the rows it receives are saved when it ends.

On the equipment list, retire the selected equipment after a confirmation:

```csharp
// Pages/EquipmentList.Page.cs (inside the class)
[PageAction("Retire", Icon = Icon.Archive, Promoted = true, Confirm = "Retire {count} item(s)?")]
public void Retire(IQueryable<Equipment> selected)
{
    foreach (var equipment in selected)
        equipment.Status = EquipmentStatus.Retired;
}
```

On the rental list, mark the selection as returned and tell the user how many changed:

```csharp
// Pages/RentalList.Page.cs (inside the class)
[PageAction("Mark as returned", Icon = Icon.Check, Promoted = true)]
public void MarkReturned(IQueryable<Rental> selected, ActionContext<Rental> context)
{
    var count = 0;
    foreach (var rental in selected.Where(r => !r.Returned))
    {
        rental.Returned = true;
        count++;
    }
    context.Message(T("{0} rental(s) returned.", count));
}
```

And on the equipment card, a link to its rentals, opened already filtered:

```csharp
// Pages/EquipmentCard.Page.cs (inside the class)
[PageAction("Rentals", Icon = Icon.Calendar, Area = ActionArea.Related)]
public void OpenRentals(Equipment equipment, ActionContext<Equipment> context)
    => context.OpenFiltered<RentalList>(new() { [nameof(Rental.EquipmentNo)] = equipment.No });
```

Icons are constants of `Icon`, one per [Lucide](https://lucide.dev/icons/) icon, and an extension can add its own (see
[Icons](extensions.md#icons)). Actions can also ask the user for data, be hidden or disabled per
row, ask questions in the middle of the code and download files: see [Actions on pages](extensions.md#actions-on-pages)
and [Dialogs and page triggers](dialogs-triggers.md).

## 8. Permissions

Users only see the pages and data their roles allow. An extension declares **permission sets** in code; once installed,
they appear on the **Permission sets** page as system sets and the administrator assigns them to roles.

```csharp
// PermissionSets/RentalsPermissions.PermissionSet.cs
using DotFoundry.Security;

namespace Contoso.Rentals;

[PermissionSet("RENTALS", "Contoso Rentals: full access")]
public sealed class RentalsPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}
```

`AllTables` and `AllPages` cover this extension's own objects; `Table<T>` and `Page<T>` add those of other extensions.
The `Administrator` role carries `SUPER`, which can do everything, so you can try the extension before assigning anything. Read-only sets,
indirect permissions for code and how they are enforced are in [Security](security.md) and
[Permission sets in code](extensions.md#permission-sets-in-code).

## 9. Translate the UI

UI texts are written in English, and the English text is the key of every translation. Captions, enum values, action
names, group names and the `T("…")` messages are collected by the `dotfoundry-translations` tool, which writes one JSON
file per language with the missing texts empty:

```bash
dotnet tool install --global DotFoundry.Translations
dotnet build
dotfoundry-translations . --lang es          # writes Translations/Contoso.Rentals.es.json
```

```json
{
  "Daily Rate": "Tarifa diaria",
  "Equipment {0} is not available.": "El equipo {0} no está disponible.",
  "Mark as returned": "Marcar como devuelto",
  "…": "…"
}
```

Fill in the values and build again: the file is embedded in the assembly with nothing else to declare. Run the tool with
`--check` in your build to fail when a text is missing. Users choose their language and region in **My settings**; see
[Languages and regional formats](languages.md).

## 10. Test the extension

The `Contoso.Rentals.Tests` project uses the `DotFoundry.Testing` kit. `ModelTests` needs no database: it compiles the
extension's model exactly as the platform does and validates the package. Now that the extension has types, point the
first test at one of them:

```csharp
DotFoundryAssert.CompilesWithoutErrors(typeof(Equipment).Assembly);
```

Database tests install the extension in a fresh database and use its pages the way a person would: open a card, fill in
fields (each one validated on leaving it), run actions, check what was saved.

```csharp
// Contoso.Rentals.Tests/RentalTests.cs
using DotFoundry.Tables;
using DotFoundry.Testing;

namespace Contoso.Rentals.Tests;

public sealed class RentalsEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension<Equipment>();
}

public class RentalTests(RentalsEnvironment env) : IClassFixture<RentalsEnvironment>
{
    [Fact]
    public async Task A_rental_is_priced_from_the_daily_rate()
    {
        await using var session = env.Session();
        await session.InsertAsync(new Equipment { No = "DRILL-1", Description = "Hammer drill", DailyRate = 12.5m });

        var card = await session.OpenNewAsync<RentalCard>();
        await card.SetAsync((Rental r) => r.EquipmentNo, "DRILL-1");
        await card.SetAsync((Rental r) => r.Days, 4);
        Assert.Equal(50m, card.Get((Rental r) => r.Amount));
    }

    [Fact]
    public async Task Retired_equipment_cannot_be_rented()
    {
        await using var session = env.Session();
        await session.InsertAsync(new Equipment { No = "SAW-1", Description = "Saw", Status = EquipmentStatus.Retired });

        var card = await session.OpenNewAsync<RentalCard>();
        await Assert.ThrowsAsync<FieldValidationException>(() => card.SetAsync((Rental r) => r.EquipmentNo, "SAW-1"));
    }
}
```

```bash
export DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres"
dotnet test --project Contoso.Rentals.Tests
```

Without `DOTFOUNDRY_TEST_PG` the database tests are skipped (`DF0300`) and the model tests still run. Sessions with a
specific user and permission sets, a fixed clock, jobs and events are in [Extension testing](extension-testing.md).

## 11. Package and install

Check the extension the way the platform will, then build the package:

```bash
dotnet dotfoundry check                      # builds the project in this folder and checks it
dotnet pack -c Release                       # bin/Release/contoso.rentals.1.0.0.nupkg
```

`dotnet dotfoundry check` builds the extension, compiles its model and checks that the code only uses the APIs an
extension may use, without a database or a host; it exits with code 1 if there is any `DF` error (see
[Error codes](errors.md)).

In the instance:

1. Press `Ctrl+K`, open **Extensions** and click **Upload**. Choose the `.nupkg`.
2. The package is validated in the background. The report on the row lists what will be created in the database
   (tables, columns, indexes, keys) and any problem. Nothing is applied yet.
3. Click **Install**. The tables are created and the pages appear in `Ctrl+K` without restarting the instance.
4. Search for **Equipment** with `Ctrl+K`, create a few items, then open **Rentals** and rent one.

While developing, `dotnet dotfoundry publish` does all of this in one step against a sandbox (the project's
`dotfoundry.json` says which one), and F5 in VS Code does it and attaches the debugger: see
[Publishing to a sandbox from the editor](developer-publish.md).

Only platform administrators can upload, install or uninstall extensions. An instance can also install extensions from
nuget.org or a private NuGet feed through the [extension galleries](galleries.md); the template already tags the package
with `dotfoundry-extension` so the gallery can find it. The whole cycle is described in
[Installing a package](extensions.md#installing-a-package).

## 12. Ship a new version

Change the code, raise `<Version>` in `Contoso.Rentals.csproj` (for example to `1.1.0`), pack and upload again. The new
version replaces the installed one and keeps its data:

- **Additions are applied automatically**: new tables, fields, indexes and wider fields. A **destructive change**
  (dropping a field, narrowing one, changing its type) is rejected; mark the field `[Obsoleted]` and move the data in an
  upgrade step instead ([Data and schema](data.md)).
- Code that must run once when the extension is installed or upgraded (seed data, data migrations) goes in an
  `ExtensionLifecycle` class ([Installation and upgrade](extensions.md#installation-and-upgrade-installupgrade)).
- A version lower than the installed one is refused. Other extensions can depend on yours with a minimum version
  ([Dependencies and versions](extensions.md#dependencies-and-versions)).

## Where to go next

- [SDK overview](sdk-overview.md): every building block of the SDK on one page, with links to the details.
- [Sample extensions](samples.md): five complete apps (CRM, helpdesk, projects, bookings, subscriptions) built with the
  SDK, in the [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) repository.
- [Extending other extensions](extensions.md#phase-3-extensibility-between-extensions): add fields, groups and actions
  to someone else's tables and pages.
- [Debugging extensions](debugging.md): symbols, the symbol feed and debug sessions replayed in VS Code.
- [API reference](https://noruka.github.io/DotFoundry/api/index.html): every type in `DotFoundry.Sdk` and
  `DotFoundry.Testing`.
