# Tablas

[English](../../sdk/tables.md) · **Español**

Una tabla es una clase de C# que deriva de `TableEntity`. Toda propiedad pública de lectura y escritura es un campo, y la
plataforma crea y amplía la tabla de PostgreSQL al instalar la extensión. No hace falta ningún atributo: el nombre de la
clase en snake_case es el de la tabla y sus propiedades en snake_case son las columnas.

```csharp
public class Vehicle : TableEntity
{
    [Key, MaxLength(20)] public string Plate { get; set; } = "";
    [MaxLength(100)] public string Model { get; set; } = "";
    [MaxLength(20)] public string? CustomerNo { get; set; }
    public decimal DailyRate { get; set; }
    public DateOnly? InServiceSince { get; set; }
}
```

## Declarar una tabla

- **Nombre.** La tabla es `<esquema de la extensión>.<nombre de la clase en snake_case>` (`Vehicle` → `vehicle`). El
  nombre físico es su identidad: renombrar la clase renombra la tabla, que es un cambio destructivo, así que
  `[Table("vehicle")]` conserva el nombre antiguo al renombrar la clase ([Nombres físicos](../data.md#nombres-físicos)).
  Los nombres de clase son únicos en un entorno (`DF0006`): pon a los genéricos el prefijo de la extensión.
- **Caption.** El texto que ven los usuarios es `[Caption("…")]` o, sin él, el nombre de la clase separado en palabras.
  También es la clave de traducción ([Idiomas](../languages.md)).
- **Clave primaria.** `[Key]` en uno o varios campos, en el orden en que se declaran. Sin clave, las filas se identifican
  por su `SystemId`. Un campo clave de tipo `int` lo puede numerar la base de datos
  ([Campos autoincrementales](#campos-autoincrementales-autoincrement)) y una clave de texto, una serie numérica
  ([Configuración y series numéricas](#configuración-y-series-numéricas)).
- **Claves secundarias.** `[Index(nameof(A), nameof(B))]` en la clase crea un índice, `Unique = true` hace única la
  combinación y `[Unique]` en un campo es el atajo de un solo campo ([Claves secundarias](../data.md#claves-secundarias)).
- **Campos de sistema.** `TableEntity` añade `SystemId`, `SystemCreatedAt/By`, `SystemModifiedAt/By` y, en una tabla por
  empresa, `CompanyName` ([Columnas de sistema](../data.md#columnas-de-sistema)).
- **Valores por defecto.** Una fila nueva toma los valores que le da la clase de C# (`= ""`, `= true`); no hay un paso de
  inicialización aparte.
- **Reglas.** Las reglas por campo y reacciones al cambio de la tabla (`IValidations<T>`,
  [Reglas de validación](validations.md)) y sus ganchos de guardado (`OnInsert`, `OnModify`, `OnDelete` y sus versiones
  `…Async`, [Acceso a datos](data-access.md)) contienen las reglas de negocio que deben cumplirse se guarde la fila desde
  donde se guarde.

Opciones de `[Table]`:

| Opción | Por defecto | Qué hace |
| --- | --- | --- |
| `[Table("nombre")]` | Nombre de la clase en snake_case | Nombre físico, para conservar un nombre al renombrar la clase |
| `DataPerCompany` | `true` | Cada empresa ve solo sus filas; `false` comparte la tabla entre las empresas del entorno |
| `Type` | `TableType.Normal` | `TableType.Virtual`: sin tabla en PostgreSQL, las filas vienen de un origen ([Tablas virtuales](virtual-tables.md)) |
| `CopyWithCompany` | `true` | `false` deja la tabla vacía al copiar una empresa ([Copiar empresa](excel-copy-company.md#copiar-empresa)) |
| `AllowRename` | `true` | Si se puede cambiar la clave de una fila guardada ([Renombrar registros](relations.md#renombrar-registros)) |
| `DrillDownPage` | La primera lista de la tabla | Lista que abre un FlowField sobre esta tabla ([Búsqueda, drill-down y lookup](lists.md#búsqueda-drill-down-y-lookup)) |
| `LookupPage` | `DrillDownPage` | Lista del diálogo «Seleccionar de la lista completa» de una relación a esta tabla |

```csharp
[Table("platform_plan", DataPerCompany = false, AllowRename = false)]
public class Plan : TableEntity { … }
```

## Cambiar una tabla

Añadir una tabla, un campo o un índice, y ampliar un campo, se aplican al instalar. Quitar o
estrechar cualquier cosa se rechaza; pasa por `[Obsoleted(ObsoleteState.Pending)]`, un paso de actualización que mueve
los datos y, más tarde, `[Obsoleted(ObsoleteState.Removed)]` ([Sincronización del esquema](../data.md#sincronización-del-esquema)).
Otras extensiones pueden ampliar la misma tabla con campos nuevos ([Extender otras extensiones](table-page-extensions.md)).

## Configuración y series numéricas

Dos piezas para la configuración: una tabla de configuración con una sola fila por empresa, y las series numéricas que
numeran las claves de los documentos.

- **Tabla de configuración**: una clase que hereda de `SetupTable` (con `[Table]` como cualquier otra) tiene una sola fila
  por empresa; su clave es `PrimaryKey`, heredada y siempre vacía (otro `[Key]` es `DF0080`). El código la lee con
  `await data.SetupAsync<CrmSetup>()`, que la crea con los valores por defecto de C# si aún no existe.
- **Página de configuración**: `SetupPage<T>` es una ficha que siempre abre esa fila (creándola la primera vez), sin
  «New» ni «Delete», en su propia dirección (`/crm-setup`); con `[Page(UsageCategory.Administration)]` sale en Ctrl+K.
- **Series numéricas**: las mantiene el administrador en `/no-series` (código, «Default Nos.», «Manual Nos.», «Date
  Order» y tramos con fecha de inicio, número inicial y final, incremento y «Allow Gaps»). Un campo de texto de la clave
  con `[NumberSeries<CrmSetup>(nameof(CrmSetup.AccountNos))]` se numera solo al insertar si viene vacío, con la
  serie cuyo código guarda ese campo de la configuración; si se escribe a mano, la serie tiene que admitirlo (`DF0081`
  si el atributo está mal puesto). El campo de la configuración lleva `[NoSeriesCode]` para elegir la serie de una lista.
- **`INumberSeries`** por inyección: `GetNextNoAsync`, `PeekNextNoAsync`, `TestManualAsync`, `AreRelatedAsync` y
  `EnsureAsync` (crear una serie desde la instalación). Sin huecos: el número se reserva en la transacción de quien lo
  pide y dos usuarios que numeran a la vez se esperan.

```csharp
[Table("crm_setup"), Caption("CRM Setup")]
public class CrmSetup : SetupTable
{
    [MaxLength(20), Field("account_nos"), Caption("Account Nos."), NoSeriesCode]
    public string? AccountNos { get; set; }
}

public class Account : TableEntity
{
    [Key, MaxLength(20), Field("no"), Caption("No.")]
    [NumberSeries<CrmSetup>(nameof(CrmSetup.AccountNos))]
    public string No { get; set; } = string.Empty;
}

[Page(UsageCategory.Administration), Caption("CRM Setup")]
public class CrmSetupPage : SetupPage<CrmSetup> { /* Build como una ficha */ }

public sealed class CrmLifecycle(INumberSeries numbers) : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        await numbers.EnsureAsync("NW-ACC", "Northwind accounts", "NW-5000", manualNos: true);
        (await context.Data.SetupAsync<CrmSetup>()).AccountNos = "NW-ACC";
    }
}
```

## Campos autoincrementales (`[AutoIncrement]`)

Con `[AutoIncrement]`, PostgreSQL numera el campo al insertar (columna `GENERATED BY DEFAULT AS IDENTITY`):

```csharp
[Key, AutoIncrement]
[Field("entry_no"), Caption("Entry No.")]
public int EntryNo { get; set; }
```

Solo en un campo de la **clave primaria** (`[Key]`, sola o compuesta: las líneas de un documento con `DocumentNo` +
`LineNo`), solo de tipo **`int`** y solo uno por tabla; cualquier otro uso es `DF0070`, en el
analizador y al compilar los metadatos. El campo no se edita: la ficha y la lista lo muestran vacío hasta que la fila se
inserta y entonces con su número, y una fila nueva no espera a que tenga valor (la ficha la inserta al aceptar el primer
campo si el resto de la clave está completo). Un número dado a mano en código se respeta (importaciones). El contador es
de la tabla, no por empresa, y puede dejar huecos: una inserción que falla consume su número. Convertir en autoincremental
un campo que ya existe es un cambio sin pérdida: el sincronizador le añade la identidad y adelanta el contador al mayor
número que ya hay; quitarle `[AutoIncrement]` deja los datos como están.
