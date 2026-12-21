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
- [Docker](https://docs.docker.com/get-started/get-docker/) with `docker compose`, for the local instance of step 1.
- A PostgreSQL server for the database tests (optional: without it, those tests are skipped), for example
  `docker run -d -p 5432:5432 -e POSTGRES_PASSWORD=postgres postgres:18`.
- An editor with C# support (Visual Studio, Rider or VS Code with the C# Dev Kit).

## 1. Run a local development instance

An extension is a NuGet package that is installed in an instance, so you need one to try it. While you develop, the
simplest is an instance of your own on your machine, from the Docker image that every release publishes:
`dotnet dotfoundry publish` (step 11) installs the extension in one of its **sandbox** environments every time you change
it. You set it up once, and you only need Docker (Docker Desktop, or Docker Engine with the `docker compose` plugin).

### Start the instance

1. Create an empty folder (for example `dotfoundry-dev`) and save this file in it as `compose.yaml`:

   ```yaml
   # A DotFoundry instance for developing extensions on this computer. Not for production.
   services:
     dotfoundry:
       image: shiruka/dotfoundry:latest
       ports:
         - "127.0.0.1:8080:8080"
       environment:
         ASPNETCORE_ENVIRONMENT: Development
         ConnectionStrings__dotfoundry: Host=postgres;Database=dotfoundry;Username=dotfoundry;Password=dotfoundry
         DOTFOUNDRY_KEYS_PATH: /app/keys
       volumes:
         - keys:/app/keys
       depends_on:
         postgres:
           condition: service_healthy

     postgres:
       image: postgres:18
       environment:
         POSTGRES_DB: dotfoundry
         POSTGRES_USER: dotfoundry
         POSTGRES_PASSWORD: dotfoundry
       volumes:
         - data:/var/lib/postgresql
       healthcheck:
         test: ["CMD-SHELL", "pg_isready -U dotfoundry -d dotfoundry"]
         interval: 5s
         retries: 12

   volumes:
     data:
     keys:
   ```

   It runs the web host from the published image (`shiruka/dotfoundry` on Docker Hub; the same image is
   `ghcr.io/noruka/dotfoundry`) next to a PostgreSQL 18. `latest` is the newest release, the same version that step 2
   installs for the tool and the SDK; write a version instead (`shiruka/dotfoundry:0.4.1`) to stay on it.
   `ASPNETCORE_ENVIRONMENT: Development` lets the instance work over plain `http` on `localhost`, creates the development
   administrator and shows detailed errors. The port is only published on `127.0.0.1`, so nobody else can reach it: do
   not use this file for a real instance ([Self-hosting](self-hosting.md) explains that one).
2. Start it from that folder and wait until the log says `Application started` (`Ctrl+C` leaves the log; the instance
   keeps running):

   ```bash
   docker compose up -d
   docker compose logs -f dotfoundry
   ```

3. Open `http://localhost:8080` and sign in with `admin@dotfoundry.local` / `Admin12345678`. The first start creates the
   `default` organization with one environment (`production`) and one company (`Main`), and no extensions: the home page
   is the administrator's, with technical information about the environment. Press `Ctrl+K` anywhere to search for
   pages.

### Create a sandbox

`dotnet dotfoundry publish` only installs into **sandbox** environments, and the project of step 2 publishes to
`default/sandbox`. Create that sandbox once:

1. Open the Admin center (`http://localhost:8080/admin`) and go to **Environments**, then **New**.
2. Choose the organization `default` and the type **Sandbox**, and type `sandbox` as the name (the first company is
   `Main`).
3. Leave the card with **Back**: the environment is created in the background and its status changes to **Active**
   after a few seconds. It is at `http://localhost:8080/default/sandbox/`.

With another name or organization, pass `--dev-environment <organization>/<name>` to `dotnet dotfoundry new` in step 2,
or edit `dotfoundry.json` later (see [Publishing to a sandbox from the editor](developer-publish.md)).

### Stop, update and start over

Run these commands in the folder of `compose.yaml`:

- **Stop** with `docker compose stop` and start again with `docker compose up -d`: the data stays in Docker volumes.
- **Update** to the newest release with `docker compose pull` and `docker compose up -d`; update the tool too
  (`dotnet tool update --global DotFoundry.Tool`) and the `DotFoundry.Sdk` version of your extension.
- **Start over** with an empty instance: `docker compose down -v` deletes the containers and their data.

To work on DotFoundry itself, run the host from the source code instead ([Development and testing](development.md#running)):
it listens on `https://localhost:7501`, which is where a project created without `--dev-url` publishes. The same steps
also work against a shared instance, for example one set up as in [Self-hosting](self-hosting.md): you need a platform
administrator there and a sandbox to publish to.

## 2. Create the extension project

Install the DotFoundry tool and run its wizard. It asks for the details of the extension, shows a summary and creates the
project from the `dotfoundry-extension` template:

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new Contoso.Rentals --publisher "Contoso Ltd" --description "Equipment rentals." --no-sample \
  --dev-url http://localhost:8080 --yes
cd Contoso.Rentals
```

`--dev-url` is the address of the instance of step 1, where `dotnet dotfoundry publish` installs the extension. Without
`--yes` the wizard asks for every value; without `--no-sample` the project starts with two sample tables and their
pages. All the options are in [Create an extension](sdk/create-extension.md). The project looks like this:

```text
Contoso.Rentals/
  Contoso.Rentals.csproj          references DotFoundry.Sdk; PackageId = the extension id
  dotfoundry.json                 where dotnet dotfoundry publish installs it: default/sandbox on http://localhost:8080
  App.cs                          [assembly: Extension("contoso.rentals", Name = "Contoso.Rentals")]
  Contoso.Rentals.Tests/          xUnit tests with the DotFoundry.Testing kit
  README.md
```

`App.cs` is the extension's identity: its id is the package id, and it also names the PostgreSQL schema where its
tables live. There is no other manifest. The extension references only `DotFoundry.Sdk`: everything it can declare or
call is in that package (see the [API reference](https://noruka.github.io/DotFoundry/api/index.html)).

As the extension grows, keep **one object per file in a folder per object type**, with the type in the file name
(`Tables/Equipment.Table.cs`, `Pages/EquipmentCard.Page.cs`). The convention is described in
[Project structure](sdk/create-extension.md#project-structure); this tutorial follows it.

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
  editable lists, in the API and when code saves a row ([Field properties](sdk/fields.md#field-properties)).
- **Hooks** (`OnInsert`, `OnModify`, `OnDelete` and their `…Async` versions) run when a row is inserted, changed or
  deleted; **validation rules** (step 6) check each field when it changes and again on save. `TestField(No)` fails with a clear message if the field is empty, and `TestField(Status, EquipmentStatus.Available)` if it holds another value.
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
calendars or kanban boards) is in the [SDK overview](sdk-overview.md) and in
[Controls and layouts](components.md).

## 5. Relate two tables and calculate fields

Now the rentals. `Rental` numbers its rows itself with `[AutoIncrement]` and points to the equipment with
`[TableRelation]`, which creates a foreign key and shows a searchable dropdown on the card:

```csharp
// Tables/Rental.Table.cs
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public class Rental : TableEntity, IValidations<Rental>   // new: IValidations
{
    [Key, AutoIncrement, Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20), Caption("Equipment No.")]
    [TableRelation<Equipment>(DisplayField = nameof(Equipment.Description))]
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
platform calculates it in the same SQL query that reads the rows, so lists can sort and filter by it. Every code block
from here on is the **whole file** as it should end up; the lines marked `// new` are the ones that changed.

```csharp
// Tables/Equipment.Table.cs (whole file)
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public class Equipment : TableEntity, IComputedFields<Equipment>   // new
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100), NotBlank]
    public string Description { get; set; } = string.Empty;

    [MinValue(0), DecimalPlaces(0, 2)]
    public decimal DailyRate { get; set; }

    public EquipmentStatus Status { get; set; } = EquipmentStatus.Available;

    [Computed, Caption("Rentals")]                                    // new
    public int RentalCount { get; private set; }

    [Computed]                                                        // new
    public decimal Revenue { get; private set; }

    public static void Computed(ComputedBuilder<Equipment> c)         // new
    {
        c.Field(x => x.RentalCount).Count<Rental>((x, r) => r.EquipmentNo == x.No);
        c.Field(x => x.Revenue).Sum<Rental>(r => r.Amount, (x, r) => r.EquipmentNo == x.No);
    }

    public override void OnInsert() => TestField(No);
}
```

The equipment list gets the rental count as a column, and the card gets both fields in its "Pricing" group:

```csharp
// Pages/EquipmentList.Page.cs (whole file)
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
        list.Column(e => e.RentalCount);                // new
        list.CardPage<EquipmentCard>();       // a row opens this card
        list.OrderBy(e => e.No);
    }
}
```

```csharp
// Pages/EquipmentCard.Page.cs (whole file)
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
        card.Group("Pricing", g =>
        {
            g.Field(e => e.DailyRate).Control(FieldControl.Currency);
            g.Field(e => e.RentalCount);   // new
            g.Field(e => e.Revenue).Control(FieldControl.Currency);   // new
        });
    }
}
```

Calculated values in C# (`[Computed]`), conditional relations, drill-down and lookup are covered in
[Relations between tables](sdk/relations.md), [Calculated fields](sdk/flowfields.md) and
[Computed fields](sdk/computed-fields.md).

## 6. Validate and react to changes

When the user picks the equipment or changes the number of days, the rental should be priced, and retired equipment must
be refused. A table declares its rules and its reactions to a change field by field in a static `Validations` method
([Validation rules](sdk/validations.md)); the asynchronous forms receive an `IDataContext` to read other tables:

```csharp
// Tables/Rental.Table.cs (whole file)
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;   // new: T("…")

namespace Contoso.Rentals;

public class Rental : TableEntity
{
    [Key, AutoIncrement, Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20), Caption("Equipment No.")]
    [TableRelation<Equipment>(DisplayField = nameof(Equipment.Description))]
    public string EquipmentNo { get; set; } = string.Empty;

    [MaxLength(100)]
    public string CustomerName { get; set; } = string.Empty;

    public DateOnly StartDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [MinValue(1)]
    public int Days { get; set; } = 1;

    public decimal Amount { get; set; }

    public bool Returned { get; set; }

    public static void Validations(ValidationBuilder<Rental> v)   // new
    {
        v.RuleFor(x => x.EquipmentNo)
            .MustAsync(async (x, no, data, ct) => (await data.FindAsync<Equipment>(no))?.Status is null or EquipmentStatus.Available)
            .WithMessage(x => T("Equipment {0} is not available.", x.EquipmentNo));
        v.OnChange(x => x.EquipmentNo, CalculateAmount);
        v.OnChange(x => x.Days, CalculateAmount);
    }

    private static async Task CalculateAmount(Rental rental, IDataContext data, CancellationToken cancellationToken)
    {
        if (await data.FindAsync<Equipment>(rental.EquipmentNo) is { } equipment)
            rental.Amount = equipment.DailyRate * rental.Days;
    }
}
```

- A rule that fails puts the field back to its previous value and its message reaches the user next to the field; when
  several fail, the user sees them all. The rules run again when the row is saved from anywhere, the API included.
- `OnChange` runs after the new value has passed its rules. An exception in it rolls back everything the operation did.
- `T("…")` marks a message for translation (step 9). It is a static method of `DotFoundry.Globalization.Translations`,
  so the file needs `using static DotFoundry.Globalization.Translations;`; without it the compiler (and the editor) says
  that the name `T` does not exist. The analyzer warns (`DF0092`) about user messages that are not marked.
- Data access is plain EF Core and LINQ through `IDataContext`: `Query<T>()`, `GetAsync`, `FindAsync`, `Add`,
  `Remove`. Every operation runs in one transaction that commits when it ends without an exception; queries see the
  changes not saved yet. See [Data access: hooks and queries](sdk/data-access.md).
- To react to changes in **another** extension's tables, subscribe to its events instead of changing its code
  ([Events between extensions](sdk/events.md)).

Rentals also need their own list (newest first) and card. They follow the equipment ones:

```csharp
// Pages/RentalList.Page.cs (whole file)
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Contoso.Rentals;

[Page(UsageCategory.Lists)]
public class RentalList : ListPage<Rental>
{
    protected override void Build(ListBuilder<Rental> list)
    {
        list.Column(r => r.EntryNo);
        list.Column(r => r.EquipmentNo);
        list.Column(r => r.CustomerName);
        list.Column(r => r.StartDate);
        list.Column(r => r.Days);
        list.Column(r => r.Amount).Format("N2");
        list.Column(r => r.Returned);
        list.CardPage<RentalCard>();
        list.OrderBy(r => r.EntryNo, descending: true);   // newest first
    }
}
```

```csharp
// Pages/RentalCard.Page.cs (whole file)
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Contoso.Rentals;

[Page]
public class RentalCard : CardPage<Rental>
{
    protected override void Build(CardBuilder<Rental> card)
    {
        card.Group("General", g =>
        {
            g.Field(r => r.EntryNo);
            g.Field(r => r.EquipmentNo);
            g.Field(r => r.CustomerName);
            g.Field(r => r.StartDate);
        });
        card.Group("Pricing", g =>
        {
            g.Field(r => r.Days);
            g.Field(r => r.Amount).Control(FieldControl.Currency);
            g.Field(r => r.Returned);
        });
    }
}
```

## 7. Add actions

An action is a public method with `[PageAction]` on a page. It appears in the action bar (with `Promoted = true`) or in the
menu of its area, runs in its own transaction and receives what it asks for: the row, the selected rows as an
`IQueryable<T>`, an `ActionContext<T>` or any service. Changes to the rows it receives are saved when it ends.

On the equipment list, retire the selected equipment after a confirmation:

```csharp
// Pages/EquipmentList.Page.cs (whole file)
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
        list.Column(e => e.RentalCount);
        list.CardPage<EquipmentCard>();       // a row opens this card
        list.OrderBy(e => e.No);
    }

    [PageAction("Retire", Icon = Icon.Archive, Promoted = true, Confirm = "Retire {count} item(s)?")]   // new
    public void Retire(IQueryable<Equipment> selected)
    {
        foreach (var equipment in selected)
            equipment.Status = EquipmentStatus.Retired;
    }
}
```

On the rental list, mark the selection as returned and tell the user how many changed:

```csharp
// Pages/RentalList.Page.cs (whole file)
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;   // new: T("…")

namespace Contoso.Rentals;

[Page(UsageCategory.Lists)]
public class RentalList : ListPage<Rental>
{
    protected override void Build(ListBuilder<Rental> list)
    {
        list.Column(r => r.EntryNo);
        list.Column(r => r.EquipmentNo);
        list.Column(r => r.CustomerName);
        list.Column(r => r.StartDate);
        list.Column(r => r.Days);
        list.Column(r => r.Amount).Format("N2");
        list.Column(r => r.Returned);
        list.CardPage<RentalCard>();
        list.OrderBy(r => r.EntryNo, descending: true);   // newest first
    }

    [PageAction("Mark as returned", Icon = Icon.Check, Promoted = true)]   // new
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
}
```

And on the equipment card, a link to its rentals, opened already filtered:

```csharp
// Pages/EquipmentCard.Page.cs (whole file)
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
        card.Group("Pricing", g =>
        {
            g.Field(e => e.DailyRate).Control(FieldControl.Currency);
            g.Field(e => e.RentalCount);
            g.Field(e => e.Revenue).Control(FieldControl.Currency);
        });
    }

    [PageAction("Rentals", Icon = Icon.Calendar, Area = ActionArea.Related)]   // new
    public void OpenRentals(Equipment equipment, ActionContext<Equipment> context)
        => context.OpenFiltered<RentalList>(new() { [nameof(Rental.EquipmentNo)] = equipment.No });
}
```

Icons are constants of `Icon`, one per [Lucide](https://lucide.dev/icons/) icon, and an extension can add its own (see
[Icons](sdk/icons-personalization.md#icons)). Actions can also ask the user for data, be hidden or disabled per
row, ask questions in the middle of the code and download files: see [Actions on pages](sdk/actions.md)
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
[Permission sets in code](sdk/permissions.md).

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
// Contoso.Rentals.Tests/ModelTests.cs (whole file)
using DotFoundry.Testing;

namespace Contoso.Rentals.Tests;

/// <summary>No database: the extension compiles as the platform compiles it, and its package passes the Extensions validation.</summary>
public class ModelTests
{
    [Fact]
    public void The_extension_compiles_without_metadata_errors()
        => DotFoundryAssert.CompilesWithoutErrors(typeof(Equipment).Assembly);   // new

    [Fact]
    public void The_built_package_is_valid()
        => DotFoundryAssert.PackageIsValid(DotFoundryPackages.Built("contoso.rentals"));
}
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
[Error codes](errors.md)). From the second version on, it also compares the extension with the last one published
([Breaking changes between versions](sdk/breaking-changes.md)); the first time there is nothing to compare and it says so.

In the instance:

1. Press `Ctrl+K`, open **Extensions** and click **Upload**. Choose the `.nupkg`.
2. The package is validated in the background. The report on the row lists what will be created in the database
   (tables, columns, indexes, keys) and any problem. Nothing is applied yet.
3. Click **Install**. The tables are created and the pages appear in `Ctrl+K` without restarting the instance.
4. Search for **Equipment** with `Ctrl+K`, create a few items, then open **Rentals** and rent one.

While developing, `dotnet dotfoundry publish` does all of this in one step against a sandbox (the project's
`dotfoundry.json` says which one: the one from step 1), and F5 in VS Code does it and attaches the debugger: see
[Publishing to a sandbox from the editor](developer-publish.md).

Only platform administrators can upload, install or uninstall extensions. An instance can also install extensions from
nuget.org or a private NuGet feed through the [extension galleries](galleries.md); the template already tags the package
with `dotfoundry-extension` so the gallery can find it. The whole cycle is described in
[Installing a package](sdk/install-upgrade.md#installing-a-package).

## 12. Ship a new version

Change the code, raise `<Version>` in `Contoso.Rentals.csproj`, pack and upload again:

```xml
<!-- Contoso.Rentals.csproj -->
<Version>1.1.0</Version>
```

The new version replaces the installed one and keeps its data:

- **Additions are applied automatically**: new tables, fields, indexes and wider fields. A **destructive change**
  (dropping a field, narrowing one, changing its type) is rejected; mark the field `[Obsoleted]` and move the data in an
  upgrade step instead ([Data and schema](data.md)).
- Code that must run once when the extension is installed or upgraded (seed data, data migrations) goes in an
  `ExtensionLifecycle` class ([Installation and upgrade](sdk/install-upgrade.md#install-and-upgrade-code)).
- A version lower than the installed one is refused. Other extensions can depend on yours with a minimum version
  ([Dependencies and versions](sdk/create-extension.md#dependencies-and-versions)).

## Where to go next

- [SDK overview](sdk-overview.md): every building block of the SDK on one page, with links to the details.
- [Sample extensions](samples.md): five complete apps (CRM, helpdesk, projects, bookings, subscriptions) built with the
  SDK, in the [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) repository.
- [Extending other extensions](sdk/table-page-extensions.md): add fields, groups and actions
  to someone else's tables and pages.
- [Debugging extensions](debugging.md): symbols, the symbol feed and debug sessions replayed in VS Code.
- [API reference](https://noruka.github.io/DotFoundry/api/index.html): every type in `DotFoundry.Sdk` and
  `DotFoundry.Testing`.
