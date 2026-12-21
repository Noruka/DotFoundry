# Primeros pasos: tu primera extensión

[English](../getting-started.md) · **Español**

Este tutorial construye una extensión pequeña desde una carpeta vacía hasta un paquete instalado en una instancia en marcha.
Por el camino toca las piezas que usa casi cualquier extensión: tablas, listas y fichas, relaciones, campos calculados,
validación, acciones, permisos, traducciones y pruebas. Cada paso enlaza con la página de referencia que trata el tema a
fondo.

La extensión es **Contoso Rentals**: una empresa alquila equipos (taladros, sierras, escaleras) por días. Tiene dos tablas,
`Equipment` y `Rental`; un alquiler toma su precio de la tarifa diaria del equipo, y un equipo retirado no se puede
alquilar.

Si prefieres leer antes los conceptos, empieza por la [visión general del SDK](sdk-overview.md).

## Qué necesitas

- El [SDK de .NET 10](https://dotnet.microsoft.com/download).
- [Docker](https://docs.docker.com/get-started/get-docker/) con `docker compose`, para la instancia local del paso 1.
- Un servidor PostgreSQL para las pruebas con base de datos (opcional: sin él, esas pruebas se saltan), por ejemplo
  `docker run -d -p 5432:5432 -e POSTGRES_PASSWORD=postgres postgres:18`.
- Un editor con soporte de C# (Visual Studio, Rider o VS Code con C# Dev Kit).

## 1. Montar una instancia local de desarrollo

Una extensión es un paquete NuGet que se instala en una instancia, así que necesitas una para probarla. Mientras
desarrollas, lo más sencillo es tener tu propia instancia en tu máquina, con la imagen Docker que publica cada versión:
`dotnet dotfoundry publish` (paso 11) instala la extensión en uno de sus entornos **sandbox** cada vez que la cambias. Se
prepara una sola vez y solo necesitas Docker (Docker Desktop, o Docker Engine con el plugin `docker compose`).

### Arrancar la instancia

1. Crea una carpeta vacía (por ejemplo `dotfoundry-dev`) y guarda en ella este archivo como `compose.yaml`:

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

   Ejecuta el host web desde la imagen publicada (`shiruka/dotfoundry` en Docker Hub; la misma imagen está en
   `ghcr.io/noruka/dotfoundry`) junto a un PostgreSQL 18. `latest` es la última versión, la misma que instala el paso 2
   para la herramienta y el SDK; escribe una versión (`shiruka/dotfoundry:0.5.0`) para quedarte en ella.
   `ASPNETCORE_ENVIRONMENT: Development` hace que la instancia funcione con `http` sin cifrar en `localhost`, crea el
   administrador de desarrollo y muestra los errores con detalle. El puerto solo se publica en `127.0.0.1`, así que nadie
   más puede entrar: no uses este archivo para una instancia real (eso lo explica
   [Montar tu propia instancia](self-hosting.md)).
2. Arráncala desde esa carpeta y espera a que el registro diga `Application started` (`Ctrl+C` sale del registro; la
   instancia sigue en marcha):

   ```bash
   docker compose up -d
   docker compose logs -f dotfoundry
   ```

3. Abre `http://localhost:8080` y entra con `admin@dotfoundry.local` / `Admin12345678`. El primer arranque crea la
   organización `default` con un entorno (`production`) y una empresa (`Main`), sin extensiones: la página de inicio es
   la del administrador, con información técnica del entorno. Pulsa `Ctrl+K` en cualquier sitio para buscar páginas.

### Crear un sandbox

`dotnet dotfoundry publish` solo instala en entornos **sandbox**, y el proyecto del paso 2 publica en `default/sandbox`.
Crea ese sandbox una vez:

1. Abre el Centro de administración (`http://localhost:8080/admin`) y ve a **Environments** y después **New**.
2. Elige la organización `default` y el tipo **Sandbox**, y escribe `sandbox` como nombre (la primera empresa es
   `Main`).
3. Sal de la ficha con **Back**: el entorno se crea en segundo plano y su estado pasa a **Active** en unos segundos.
   Está en `http://localhost:8080/default/sandbox/`.

Con otro nombre u organización, pasa `--dev-environment <organización>/<nombre>` a `dotnet dotfoundry new` en el paso 2,
o edita después `dotfoundry.json` (consulta [Publicar en un sandbox desde el editor](developer-publish.md)).

### Parar, actualizar y empezar de cero

Ejecuta estos comandos en la carpeta de `compose.yaml`:

- **Para** con `docker compose stop` y vuelve a arrancar con `docker compose up -d`: los datos se quedan en volúmenes de
  Docker.
- **Actualiza** a la última versión con `docker compose pull` y `docker compose up -d`; actualiza también la herramienta
  (`dotnet tool update --global DotFoundry.Tool`) y la versión de `DotFoundry.Sdk` de tu extensión.
- **Empieza de cero** con una instancia vacía: `docker compose down -v` borra los contenedores y sus datos.

Para trabajar en el propio DotFoundry, arranca el host desde el código fuente
([Desarrollo y pruebas](development.md#ejecutar)): escucha en `https://localhost:7501`, que es donde publica un proyecto
creado sin `--dev-url`. Los mismos pasos sirven también contra una instancia compartida, por ejemplo una montada como en
[Montar tu propia instancia](self-hosting.md): necesitas allí un administrador de la plataforma y un sandbox en el que
publicar.

## 2. Crear el proyecto de la extensión

Instala la herramienta de DotFoundry y ejecuta su asistente. Pregunta los datos de la extensión, enseña un resumen y crea
el proyecto con la plantilla `dotfoundry-extension`:

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new Contoso.Rentals --publisher "Contoso Ltd" --description "Equipment rentals." --no-sample \
  --dev-url http://localhost:8080 --yes
cd Contoso.Rentals
```

`--dev-url` es la dirección de la instancia del paso 1, donde `dotnet dotfoundry publish` instala la extensión. Sin `--yes`, el asistente pregunta cada valor; sin `--no-sample`, el proyecto empieza con dos tablas de ejemplo y sus
páginas. Todas las opciones están en [Crear una extensión](sdk/create-extension.md). El proyecto queda así:

```text
Contoso.Rentals/
  Contoso.Rentals.csproj          referencia DotFoundry.Sdk; PackageId = el id de la extensión
  dotfoundry.json                 dónde lo instala dotnet dotfoundry publish: default/sandbox en http://localhost:8080
  App.cs                          [assembly: Extension("contoso.rentals", Name = "Contoso.Rentals")]
  Contoso.Rentals.Tests/          pruebas xUnit con el kit DotFoundry.Testing
  README.md
```

`App.cs` es la identidad de la extensión: su id es el id del paquete y además da nombre al esquema de PostgreSQL donde
viven sus tablas. No hay ningún otro manifiesto. La extensión solo referencia `DotFoundry.Sdk`: todo lo que puede declarar
o llamar está en ese paquete (ver la [referencia de la API](https://noruka.github.io/DotFoundry/api/index.html)).

Según crezca la extensión, mantén **un objeto por archivo en una carpeta por tipo de objeto**, con el tipo en el nombre del
archivo (`Tables/Equipment.Table.cs`, `Pages/EquipmentCard.Page.cs`). La convención está en
[Estructura del proyecto](sdk/create-extension.md#estructura-del-proyecto); este tutorial la sigue.

## 3. Declarar una tabla

Una tabla es una clase de C# que hereda de `TableEntity`, y cada propiedad pública es un campo; `[Key]` marca la clave
primaria. Los nombres salen del C#: la clase `Equipment` es la tabla de PostgreSQL `equipment` y la propiedad `DailyRate`
la columna `daily_rate` (snake_case), y el texto que ven los usuarios es el nombre separado en palabras ("Daily Rate").
`[Caption]` solo hace falta para otro texto (`"No."`), y `[Table("…")]` o `[Field("…")]` para otro nombre físico. La
plataforma crea y actualiza el esquema al instalar la extensión; no hay migraciones que escribir.

Empieza por el estado del equipo, un enum normal de C#. `[Style]` colorea el valor en listas y fichas:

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

Después la tabla:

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

Algunas cosas en las que fijarse:

- **Los valores por defecto salen de C#**: una fila nueva empieza con `Status = Available` porque lo dice la propiedad.
- **El nombre físico es la identidad** de una tabla o campo. Renombrar una clase o propiedad renombra la tabla o la
  columna, y la plataforma lo rechaza al instalar porque los datos se quedarían atrás; para renombrar una que ya tiene
  datos, conserva el nombre antiguo con `[Table("equipment")]` o `[Field("daily_rate")]` ([Nombres físicos](data.md#nombres-físicos)).
- **Los nombres son únicos**: dos objetos (tablas, páginas, informes…) de las extensiones instaladas no pueden tener el
  mismo nombre de clase, sea cual sea su namespace, así que pon a los tuyos un prefijo propio cuando el nombre sea genérico.
- **Las reglas de campo** como `[MaxLength]`, `[NotBlank]`, `[MinValue]` y `[DecimalPlaces]` se comprueban en la ficha,
  en las listas editables, en la API y cuando el código guarda una fila ([Propiedades de campo](sdk/fields.md#propiedades-de-campo)).
- **Los ganchos** (`OnInsert`, `OnModify`, `OnDelete` y sus versiones `…Async`) se ejecutan al insertar, modificar o
  borrar una fila; las **reglas de validación** (paso 6) comprueban cada campo cuando cambia y otra vez al guardar. `TestField(No)` falla con un mensaje claro si el campo está vacío, y `TestField(Status, EquipmentStatus.Available)` si tiene otro valor.
- Toda tabla es **por empresa** salvo que escribas `[Table(DataPerCompany = false)]`. La plataforma añade ella sola las
  columnas de sistema (`SystemId`, creado y modificado por y cuándo, empresa); ver [Datos y esquema](data.md).

## 4. Añadir una lista y una ficha

Las páginas también son clases. Una lista hereda de `ListPage<T>` y una ficha de `CardPage<T>`; `Build` describe lo que
muestran y la plataforma las pinta con Blazor Blueprint, con la barra de acciones, los filtros, la búsqueda, la paginación
y el guardado.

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
        list.CardPage<EquipmentCard>();       // una fila abre esta ficha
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

`UsageCategory.Lists` hace que la lista salga en la búsqueda de `Ctrl+K`; la ficha no tiene categoría porque se abre desde
la lista. Cada página tiene su propia dirección dentro del entorno (`/{tenant}/{environment}/…`) y los filtros viajan en
la query string, así que cualquier vista se puede guardar en favoritos o compartir. El guardado es automático: una ficha
inserta la fila en cuanto su clave está completa y guarda cada campo al salir de él; no hay botón Guardar. Las listas son
de solo lectura hasta que el usuario pulsa **Editar lista**.

Lo demás que puede hacer una página (subpáginas y FactBoxes, pestañas, filtros, totales, vistas, otros tipos de página como
asistentes, diarios, calendarios o tableros kanban) está en la [visión general del SDK](sdk-overview.md) y en
[Controles y layouts](components.md).

## 5. Relacionar dos tablas y calcular campos

Ahora los alquileres. `Rental` numera sus filas sola con `[AutoIncrement]` y apunta al equipo con `[TableRelation]`, que
crea una clave foránea y muestra un desplegable con búsqueda en la ficha:

```csharp
// Tables/Rental.Table.cs
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public class Rental : TableEntity, IValidations<Rental>   // nuevo: IValidations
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

De vuelta en `Equipment`, dos **FlowFields** cuentan sus alquileres y suman sus importes. Un FlowField no es una columna:
la plataforma lo calcula en la misma consulta SQL que lee las filas, así que las listas pueden ordenar y filtrar por él.
Desde aquí, cada bloque de código es el **archivo completo** tal como debe quedar; las líneas marcadas con `// nuevo` son
las que cambian.

```csharp
// Tables/Equipment.Table.cs (archivo completo)
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Contoso.Rentals;

public class Equipment : TableEntity, IComputedFields<Equipment>   // nuevo
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100), NotBlank]
    public string Description { get; set; } = string.Empty;

    [MinValue(0), DecimalPlaces(0, 2)]
    public decimal DailyRate { get; set; }

    public EquipmentStatus Status { get; set; } = EquipmentStatus.Available;

    [Computed, Caption("Rentals")]                                    // nuevo
    public int RentalCount { get; private set; }

    [Computed]                                                        // nuevo
    public decimal Revenue { get; private set; }

    public static void Computed(ComputedBuilder<Equipment> c)         // nuevo
    {
        c.Field(x => x.RentalCount).Count<Rental>((x, r) => r.EquipmentNo == x.No);
        c.Field(x => x.Revenue).Sum<Rental>(r => r.Amount, (x, r) => r.EquipmentNo == x.No);
    }

    public override void OnInsert() => TestField(No);
}
```

La lista de equipos muestra el número de alquileres como columna, y la ficha los dos campos en su grupo "Pricing":

```csharp
// Pages/EquipmentList.Page.cs (archivo completo)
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
        list.Column(e => e.RentalCount);                // nuevo
        list.CardPage<EquipmentCard>();       // a row opens this card
        list.OrderBy(e => e.No);
    }
}
```

```csharp
// Pages/EquipmentCard.Page.cs (archivo completo)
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
            g.Field(e => e.RentalCount);   // nuevo
            g.Field(e => e.Revenue).Control(FieldControl.Currency);   // nuevo
        });
    }
}
```

Los valores calculados en C# (`[Computed]`), las relaciones condicionales, el drill-down y el lookup están en
[Relaciones entre tablas](sdk/relations.md), [Campos calculados](sdk/flowfields.md) y
[Campos computed](sdk/computed-fields.md).

## 6. Validar y reaccionar a los cambios

Cuando el usuario elige el equipo o cambia el número de días, el alquiler debe calcular su precio, y un equipo retirado se
tiene que rechazar. Una tabla declara sus reglas y sus reacciones a un cambio campo a campo en un método estático
`Validations` ([Reglas de validación](sdk/validations.md)); las formas asíncronas reciben un `IDataContext` para leer otras
tablas:

```csharp
// Tables/Rental.Table.cs (archivo completo)
using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;   // nuevo: T("…")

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

    public static void Validations(ValidationBuilder<Rental> v)   // nuevo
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

- Una regla que falla devuelve el campo a su valor anterior y su mensaje llega al usuario junto al campo; si fallan
  varias, el usuario las ve todas. Las reglas se vuelven a ejecutar al guardar la fila desde cualquier sitio, la API
  incluida.
- `OnChange` se ejecuta cuando el nuevo valor ha pasado sus reglas. Una excepción en él deshace todo lo que hizo la
  operación.
- `T("…")` marca un mensaje para traducir (paso 9). Es un método estático de `DotFoundry.Globalization.Translations`,
  así que el archivo necesita `using static DotFoundry.Globalization.Translations;`; sin él, el compilador (y el editor)
  dice que el nombre `T` no existe. El analizador avisa (`DF0092`) de los mensajes al usuario que no están marcados.
- El acceso a datos es EF Core y LINQ normales a través de `IDataContext`: `Query<T>()`, `GetAsync`, `FindAsync`, `Add`,
  `Remove`. Cada operación va en una transacción que se confirma al terminar sin excepción; las consultas ven los cambios
  aún sin guardar. Ver [Acceso a datos: ganchos y consultas](sdk/data-access.md).
- Para reaccionar a cambios en las tablas de **otra** extensión, suscríbete a sus eventos en lugar de cambiar su código
  ([Eventos entre extensiones](sdk/events.md)).

Los alquileres necesitan también su lista (los más nuevos primero) y su ficha. Siguen el modelo de las del equipo:

```csharp
// Pages/RentalList.Page.cs (archivo completo)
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
// Pages/RentalCard.Page.cs (archivo completo)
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

## 7. Añadir acciones

Una acción es un método público con `[PageAction]` en una página. Aparece en la barra de acciones (con `Promoted = true`) o
en el menú de su área, se ejecuta en su propia transacción y recibe lo que pide: la fila, las filas seleccionadas como
`IQueryable<T>`, un `ActionContext<T>` o cualquier servicio. Los cambios en las filas que recibe se guardan al terminar.

En la lista de equipos, retirar los seleccionados tras una confirmación:

```csharp
// Pages/EquipmentList.Page.cs (archivo completo)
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

    [PageAction("Retire", Icon = Icon.Archive, Promoted = true, Confirm = "Retire {count} item(s)?")]   // nuevo
    public void Retire(IQueryable<Equipment> selected)
    {
        foreach (var equipment in selected)
            equipment.Status = EquipmentStatus.Retired;
    }
}
```

En la lista de alquileres, marcar la selección como devuelta y decir al usuario cuántos cambiaron:

```csharp
// Pages/RentalList.Page.cs (archivo completo)
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;   // nuevo: T("…")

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

    [PageAction("Mark as returned", Icon = Icon.Check, Promoted = true)]   // nuevo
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

Y en la ficha del equipo, un enlace a sus alquileres, que se abren ya filtrados:

```csharp
// Pages/EquipmentCard.Page.cs (archivo completo)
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

    [PageAction("Rentals", Icon = Icon.Calendar, Area = ActionArea.Related)]   // nuevo
    public void OpenRentals(Equipment equipment, ActionContext<Equipment> context)
        => context.OpenFiltered<RentalList>(new() { [nameof(Rental.EquipmentNo)] = equipment.No });
}
```

Los iconos son constantes de `Icon`, una por icono de [Lucide](https://lucide.dev/icons/), y una extensión puede añadir
los suyos (ver [Iconos](sdk/icons-personalization.md#iconos)). Las acciones también pueden pedir datos al usuario,
ocultarse o deshabilitarse por fila, hacer preguntas a mitad del código y descargar archivos: ver
[Acciones en las páginas](sdk/actions.md) y [Diálogos y triggers de página](dialogs-triggers.md).

## 8. Permisos

Los usuarios solo ven las páginas y los datos que permiten sus roles. Una extensión declara **conjuntos de permisos** en
código; una vez instalada, aparecen en la página **Conjuntos de permisos** como conjuntos de sistema y el administrador los
asigna a roles.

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

`AllTables` y `AllPages` cubren los objetos de la propia extensión; `Table<T>` y `Page<T>` añaden los de otras extensiones.
El rol `Administrator` lleva `SUPER`, que lo puede todo, así que puedes probar la extensión antes de asignar nada. Los
conjuntos de solo lectura, los permisos indirectos para el código y cómo se aplican están en [Seguridad](security.md) y en
[Conjuntos de permisos en código](sdk/permissions.md).

## 9. Traducir la interfaz

Los textos de la interfaz se escriben en inglés, y el texto en inglés es la clave de cada traducción. Los captions, los
valores de enum, los nombres de acciones y grupos y los mensajes con `T("…")` los recoge la herramienta
`dotfoundry-translations`, que escribe un JSON por idioma con los textos que faltan vacíos:

```bash
dotnet tool install --global DotFoundry.Translations
dotnet build
dotfoundry-translations . --lang es          # escribe Translations/Contoso.Rentals.es.json
```

```json
{
  "Daily Rate": "Tarifa diaria",
  "Equipment {0} is not available.": "El equipo {0} no está disponible.",
  "Mark as returned": "Marcar como devuelto",
  "…": "…"
}
```

Rellena los valores y vuelve a compilar: el archivo se incrusta en el ensamblado sin declarar nada más. Ejecuta la
herramienta con `--check` en tu build para que falle si falta algún texto. Cada usuario elige su idioma y su región en
**Mi configuración**; ver [Idiomas y formatos regionales](languages.md).

## 10. Probar la extensión

El proyecto `Contoso.Rentals.Tests` usa el kit `DotFoundry.Testing`. `ModelTests` no necesita base de datos: compila el
modelo de la extensión exactamente como lo hace la plataforma y valida el paquete. Ahora que la extensión tiene tipos,
apunta la primera prueba a uno de ellos:

```csharp
// Contoso.Rentals.Tests/ModelTests.cs (archivo completo)
using DotFoundry.Testing;

namespace Contoso.Rentals.Tests;

/// <summary>No database: the extension compiles as the platform compiles it, and its package passes the Extensions validation.</summary>
public class ModelTests
{
    [Fact]
    public void The_extension_compiles_without_metadata_errors()
        => DotFoundryAssert.CompilesWithoutErrors(typeof(Equipment).Assembly);   // nuevo

    [Fact]
    public void The_built_package_is_valid()
        => DotFoundryAssert.PackageIsValid(DotFoundryPackages.Built("contoso.rentals"));
}
```

Las pruebas con base de datos instalan la extensión en una base de datos nueva y usan sus páginas como lo haría una
persona: abren una ficha, rellenan campos (cada uno se valida al salir de él), ejecutan acciones y comprueban lo guardado.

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

Sin `DOTFOUNDRY_TEST_PG`, las pruebas con base de datos se saltan (`DF0300`) y las del modelo se siguen ejecutando. Las
sesiones con un usuario y conjuntos de permisos concretos, el reloj fijo, los jobs y los eventos están en
[Pruebas de extensiones](extension-testing.md).

## 11. Empaquetar e instalar

Comprueba la extensión como lo hará la plataforma y genera el paquete:

```bash
dotnet dotfoundry check                      # compila el proyecto de esta carpeta y lo comprueba
dotnet pack -c Release                       # bin/Release/contoso.rentals.1.0.0.nupkg
```

`dotnet dotfoundry check` compila la extensión, compila su modelo y comprueba que el código solo usa las API que puede
usar una extensión, sin base de datos ni host; termina con código 1 si hay algún error `DF` (ver
[Códigos de error](errors.md)). A partir de la segunda versión, también compara la extensión con la última publicada
([Cambios incompatibles entre versiones](sdk/breaking-changes.md)); la primera vez no hay nada con lo que comparar y lo dice.

En la instancia:

1. Pulsa `Ctrl+K`, abre **Extensiones** y pulsa **Cargar**. Elige el `.nupkg`.
2. El paquete se valida en segundo plano. El informe de la fila enumera lo que se creará en la base de datos (tablas,
   columnas, índices, claves) y cualquier problema. Todavía no se aplica nada.
3. Pulsa **Instalar**. Se crean las tablas y las páginas aparecen en `Ctrl+K` sin reiniciar la instancia.
4. Busca **Equipment** con `Ctrl+K`, crea algunos equipos, abre después **Rentals** y alquila uno.

Mientras desarrollas, `dotnet dotfoundry publish` hace todo esto en un paso contra un sandbox (el `dotfoundry.json` del
proyecto dice cuál: el del paso 1), y F5 en VS Code lo hace y conecta el depurador: ver
[Publicar en un sandbox desde el editor](developer-publish.md).

Solo los administradores de la plataforma pueden subir, instalar o desinstalar extensiones. Una instancia también puede
instalar extensiones desde nuget.org o un feed NuGet privado con las [galerías de extensiones](galleries.md); la plantilla
ya etiqueta el paquete con `dotfoundry-extension` para que la galería lo encuentre. El ciclo completo está en
[Instalar un paquete](sdk/install-upgrade.md#instalar-un-paquete).

## 12. Publicar una versión nueva

Cambia el código, sube `<Version>` en `Contoso.Rentals.csproj`, empaqueta y vuelve a subirlo:

```xml
<!-- Contoso.Rentals.csproj -->
<Version>1.1.0</Version>
```

La versión nueva sustituye a la instalada y conserva sus datos:

- **Las adiciones se aplican solas**: tablas, campos e índices nuevos y campos más anchos. Un **cambio destructivo** (quitar
  un campo, estrecharlo, cambiar su tipo) se rechaza; en su lugar, marca el campo con `[Obsoleted]` y mueve los datos en un
  paso de actualización ([Datos y esquema](data.md)).
- El código que debe ejecutarse una vez al instalar o actualizar la extensión (datos iniciales, migraciones de datos) va en
  una clase `ExtensionLifecycle` ([Instalación y actualización](sdk/install-upgrade.md#código-de-instalación-y-actualización)).
- Una versión inferior a la instalada se rechaza. Otras extensiones pueden depender de la tuya con una versión mínima
  ([Dependencias y versiones](sdk/create-extension.md#dependencias-y-versiones)).

## Por dónde seguir

- [Visión general del SDK](sdk-overview.md): todas las piezas del SDK en una página, con enlaces a los detalles.
- [Extensiones de ejemplo](samples.md): cinco apps completas (CRM, soporte, proyectos, reservas, suscripciones) hechas con
  el SDK, en el repositorio [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples).
- [Extender otras extensiones](sdk/table-page-extensions.md): añadir campos, grupos y acciones a
  las tablas y páginas de otros.
- [Depurar extensiones](debugging.md): símbolos, el feed de símbolos y sesiones de depuración reproducidas en VS Code.
- [Referencia de la API](https://noruka.github.io/DotFoundry/api/index.html): todos los tipos de `DotFoundry.Sdk` y
  `DotFoundry.Testing` (en inglés).
