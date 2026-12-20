# Tablas virtuales y de metadatos

[English](../../sdk/virtual-tables.md) · **Español**

No todas las tablas viven en la base de datos del entorno. Una **tabla virtual** obtiene sus filas de un origen escrito
en C#, y las **tablas de metadatos** describen el propio modelo del entorno (tablas, campos, páginas, acciones,
enumerados…). Las dos se usan con páginas normales y, las de metadatos, también desde código.

## Tablas virtuales y orígenes

Una tabla cuyos datos no están en la base de datos del entorno (los usuarios de Identity, los entornos del plano de
control, los trabajos de Hangfire) se declara **virtual** (así son
*Users*, *Companies* o *Permission sets*), y sus filas las da un **origen**. Así las pantallas de sistema son páginas normales: lista, ficha,
acciones, filtros, vistas, dirección propia y Ctrl+K.

```csharp
[Table("platform_environment", Type = TableType.Virtual), Caption("Environment")]
public class PlatformEnvironment : TableEntity
{
    [Key, MaxLength(40), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
    // …
}

public sealed class PlatformEnvironmentSource(ControlPlaneService control, IAdminCenterAccess access)
    : TableSource<PlatformEnvironment>
{
    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);   // además de los permisos
    public override Task<IReadOnlyList<PlatformEnvironment>> ReadAsync(TableSourceQuery query, CancellationToken ct) => …;
    public override Task<PlatformEnvironment> InsertAsync(PlatformEnvironment row, CancellationToken ct) => …;   // hay «New»
    public override Task DeleteAsync(PlatformEnvironment row, CancellationToken ct) => …;                       // hay «Delete»
}

// La plataforma: services.AddTableSource<PlatformEnvironment, PlatformEnvironmentSource>();
// Una extensión: en su IExtensionStartup, services.AddScoped<TableSource<T>, Origen>().
```

- **Lectura.** `ReadAsync` devuelve las filas que puede ver quien actúa; `TableSourceQuery.Equalities` trae los
  filtros de igualdad (el enlace de una subpágina, la clave de una ficha) por si el origen quiere leer menos. La
  plataforma filtra, ordena y pagina en memoria con la misma sintaxis que en PostgreSQL, así que devolver de más no es
  un error. El `SystemId` de una fila es determinista (un hash del nombre de la tabla y de la clave); una tabla sin
  `[Key]` usa el `SystemId` que dé el origen (el id del usuario, del cliente de la API).
- **Escritura.** Lo que el origen sobrescribe es lo que se puede hacer: sin `InsertAsync` no hay «New», sin
  `ModifyAsync` la ficha es de solo lectura, sin `DeleteAsync` no hay «Delete». `Operations` quita además una operación
  que el origen hace pero la UI no debe ofrecer. La fila que devuelven `InsertAsync` y `ModifyAsync` vuelve a la ficha
  (un id, el secreto de un cliente de la API que solo se ve al crearlo), salvo los campos que el usuario cambió mientras
  se guardaba. Los ganchos sin datos (`OnInsert`, `OnModify`, `OnDelete`) y los permisos de tabla se aplican como en una
  tabla normal; los errores para el usuario son `PlatformException` o `FieldValidationException`.
- **Acceso.** `CanAccess` es la condición propia del origen (solo administradores de la plataforma). Sin acceso, las
  páginas de la tabla no salen en Ctrl+K, ni en los enlaces del inicio, ni se abren (`TableService.CanOpen`).
- **Una tabla normal con origen.** Una tabla de PostgreSQL puede tener origen solo para sus escrituras: se lee de la base
  de datos y lo que el origen sobrescribe sustituye al guardado de EF Core (crear una empresa ejecuta las instalaciones
  por empresa; un paquete de extensión no se inserta a mano, se sube con la acción «Upload»).
- **Límites.** Una tabla virtual no tiene columnas: no admite campos calculados ni FlowFilter, `[Media]`,
  autoincrementales, series numéricas, extensiones de tabla ni adjuntos, y no la usan páginas API, diagramas,
  calendarios, kanban, Gantt ni widgets (`DF0100`). Sí admite relaciones (`[TableRelation]`) hacia otra tabla virtual o
  normal, para los desplegables de búsqueda.
- **Procesos en segundo plano.** `list.RefreshWhile(fila => condición)` y `card.RefreshWhile(…)` vuelven a leer la lista
  o la ficha cada dos segundos mientras alguna fila cumpla la condición (un paquete validándose, un entorno creándose);
  la ficha espera si hay cambios sin guardar.

Las pantallas de la plataforma que se hacen así están en `src/DotFoundry.Runtime/Platform` (extensiones, empresas,
entornos, organizaciones y trabajos en segundo plano) y `src/DotFoundry.Security/Platform` (usuarios, roles,
conjuntos de permisos, objetos, clientes de la API, miembros, usuarios de la plataforma y «My settings»). Las del
[centro de administración](../admin-center.md) llevan `[AdminCenterPage]` y solo se abren en `/admin`.

## Metadatos e inspección de página

El modelo del entorno se expone como **tablas de metadatos**: tablas virtuales que se
calculan en memoria a partir de los metadatos cargados, declaradas en el SDK (`DotFoundry.Metadata`) para que el código de
una extensión pueda leerlas, y compiladas en la extensión de sistema de la plataforma (esquema `dotfoundry`). Nunca
muestran datos de las filas. Cada una tiene una página de la plataforma en `Ctrl+K` → *Administration*
(`DotFoundry.Runtime/Platform/MetadataPages`, `MetadataInformationService`):

| Tabla (clase) | Página y dirección | Qué enseña |
| --- | --- | --- |
| `table_information` (`TableInformation`) | *Table Information*, `table-information` | Cada tabla (`esquema.tabla`): caption, extensión, tipo (normal, virtual, extensión de tabla, configuración, consulta), si es por empresa, número de campos, filas estimadas y tamaño (de `pg_class`) y si está obsoleta. Su ficha lista los campos; la acción **Count records** cuenta las filas de verdad, por empresa, y pide permiso de leer esa tabla. |
| `field` (`FieldInformation`) | *Fields*, `fields` | Cada campo: tabla, propiedad, columna, caption, tipo con nombres neutros (`Text`, `Integer`, `Decimal`, `Enum (Status)`…), longitud, clase (normal, calculado, filtro de cálculo), clave, obligatorio, sistema, relación, obsoleto y la extensión que lo añade. |
| `page_information` (`PageInformation`) | *Page Information*, `page-information` | Cada página: caption, tipo, tabla, extensión, categoría de uso, número de acciones y las extensiones de página que la amplían (`PageMetadata.ExtendedBy`). **Fields** y **Actions** abren los campos y las acciones de la página. |
| `page_action_information` (`PageActionInformation`) | *Page Actions*, `page-actions` | Cada acción de página, también las que añaden las extensiones de página: página, nombre, caption, área, ámbito, destacada, grupo, el permiso que comprueba, si pide confirmación, si la añade una extensión de página y la extensión que la declara. |
| `enum_information` (`EnumInformation`) | *Enum Information*, `enum-information` | Cada enumerado que usa una tabla o que se declara como enumerado extensible: nombre completo y corto, tipo (enum, flags, extensible), extensión, número de valores y, en uno extensible, las interfaces que implementan sus valores. Su ficha lista los valores. |
| `enum_value_information` (`EnumValueInformation`) | *Enum Values*, `enum-values` | Cada valor en este entorno: enumerado, ordinal, nombre, caption, estilo, obsoleto y la extensión que lo declara (en uno extensible, la que lo añade). |
| `report_information` (`ReportInformation`) | *Report Information*, `report-information` | Cada informe: nombre, caption, clase (el nombre en los permisos), extensión, categoría de uso, número de elementos de datos, las tablas de su conjunto de datos, si tiene página de solicitud y si siempre se ejecuta en segundo plano. |
| `query_information` (`QueryInformation`) | *Query Information*, `query-information` | Cada consulta declarativa: tabla de la fila (`esquema.tabla`), caption, extensión, elementos de datos, columnas, si agrupa, su `Top` y las tablas que lee. **Fields** abre sus columnas y campos de filtro. |
| `permission_set_information` (`PermissionSetInformation`) | *Permission Set Information*, `permission-set-information` | Cada conjunto de permisos declarado en código (`[PermissionSet]`): código, nombre, extensión y cuántas tablas, páginas, informes y tablas indirectas tiene. Su ficha lista los permisos. Los conjuntos que crean los administradores son datos y siguen en *Permission Sets*. |
| `permission_information` (`PermissionInformation`) | *Permission Information*, `permission-information` | Cada permiso de esos conjuntos: conjunto, tipo de objeto (tabla, página, informe), objeto (`ObjectName`, el nombre técnico) y su título (`ObjectCaption`), si es indirecto y, en una tabla, leer, insertar, modificar y borrar. |
| `extension_information` (`ExtensionInformation`) | *Extension Information*, `extension-information` | Cada extensión cargada en el entorno, también la propia de la plataforma: id, nombre, versión, esquema, dependencias y cuántas tablas, páginas, informes y consultas tiene. **Tables** y **Pages** las abren. |

### Tablas de metadatos

El código de una extensión lee las tablas de metadatos con `IDataContext.Query<T>()`, como cualquier otra tabla; las filas
se calculan en memoria a partir del modelo del entorno, así que los operadores de `DotFoundry.Linq` se ejecutan de forma
síncrona y no llega nada a PostgreSQL:

```csharp
using DotFoundry.Linq;
using DotFoundry.Metadata;

// Los valores que otra extensión añadió a nuestro enumerado extensible.
var added = await data.Query<EnumValueInformation>()
    .Where(v => v.EnumName == typeof(CustomerStatus).FullName && v.ExtensionName != "Acme Customers")
    .ToListAsync();

// Si una extensión está cargada, y en qué versión.
var fleet = await data.Query<ExtensionInformation>().FirstOrDefaultAsync(e => e.ExtensionId == "fabrikam.vehicles");
```

- Leerlas pide permiso de lectura sobre la tabla, como siempre: lo tiene el conjunto **PAGE INSPECTION**. El código que
  las lee en nombre de cualquier usuario lo declara como permiso indirecto de su conjunto de permisos
  (`.Indirect<ExtensionInformation>(TablePermission.Read)`).
- `TableInformation.Records` y `SizeKb` solo se rellenan en la página, que los lee de PostgreSQL; desde código vienen vacíos.
- Cualquier otra tabla virtual solo se lee a través de su origen, en su página: `IDataContext.Query<T>()` sobre ella lanza `DF0490`.

**Inspección de página**: `Ctrl+Alt+F1` o **Inspect page** en el menú de usuario abre un panel acoplado junto a la página, en el mismo
plano (`Shell/PageInspector`, no tapa la página y sigue a la fila seleccionada cuando cambia) con la página que se está viendo (nombre, tipo, tabla, extensión y versión, quién la extiende y las
extensiones de tabla de su tabla), los filtros aplicados y los campos del registro en curso con su valor (en una lista, la
fila seleccionada si es una sola; los de las extensiones de tabla, con la extensión que los añade; los de sistema al
final). Un enlace abre *Fields* filtrada por esa tabla.

Permisos: son tablas normales para la seguridad. El conjunto del sistema **PAGE INSPECTION** («Page inspection and
metadata», `PageInspectionPermissions`) da leer las tablas de metadatos y abrir sus páginas; `SUPER` lo incluye. Sin permiso de
leer *Page Information* no se ofrece la inspección (ni el atajo ni la entrada del menú).
