# Páginas: direcciones, navegación y guardado

[English](../../sdk/pages.md) · **Español**

Una página es una clase que deriva de uno de los tipos base de página y describe su contenido en `Build`; la plataforma
la pinta con Blazor Blueprint, con la barra de acciones, filtros, paginación, guardado y su propia dirección. Las
extensiones nunca escriben Razor ni CSS.

```csharp
[Page(UsageCategory.Lists)]
public class VehicleList : ListPage<Vehicle>
{
    protected override void Build(ListBuilder<Vehicle> list)
    {
        list.Column(v => v.Plate);
        list.Column(v => v.Model);
        list.Column(v => v.DailyRate).Format("N2");
        list.CardPage<VehicleCard>();                  // la columna clave enlaza con su ficha
        list.OrderBy(v => v.Plate);
    }
}

[Page]
public class VehicleCard : CardPage<Vehicle>
{
    protected override void Build(CardBuilder<Vehicle> card) => card.Group("General", g =>
    {
        g.Field(v => v.Plate);
        g.Field(v => v.Model);
        g.Field(v => v.DailyRate);
    });
}
```

## Tipos de página

| Tipo base | Qué es | Dónde se explica |
| --- | --- | --- |
| `ListPage<T>` | Una lista paginada de filas | [Listas](lists.md) |
| `CardPage<T>` | Un registro, con grupos de campos | Esta página, [Controles y disposiciones](../components.md) |
| `ListPartPage<T>`, `FactBoxPage<T>` | Una lista o un conjunto de campos dentro de otra página | [Subpáginas y FactBoxes](parts.md) |
| `SetupPage<T>` | La única fila de una tabla de configuración | [Tablas](tables.md#configuración-y-series-numéricas) |
| `WizardPage<T>`, `WorksheetPage<T>` | Un asistente por pasos; un diario de líneas | [Asistentes y diarios](wizards-journals.md) |
| `DiagramPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>` | Vistas visuales de una tabla | [Diagramas, calendario, kanban y Gantt](diagrams-planning.md) |
| `ApiPage<T>` | Una tabla publicada por OData v4 | [Páginas API](api-pages.md) |
| `RoleCenter` | La página de inicio de un perfil | [Role Centers y widgets](role-centers.md) |

Opciones de `[Page]`:

| Opción | Por defecto | Qué hace |
| --- | --- | --- |
| `[Page(UsageCategory.X)]`, `[Page<TCategoria>]` | Ninguna | El grupo en el que aparece la página al buscar con `Ctrl+K` (`Lists`, `Tasks`, `ReportsAndAnalysis`, `Documents`, `History`, `Administration`, o uno propio de la extensión: [Categorías de uso](icons-personalization.md#categorías-de-uso)). Sin categoría, la página no se busca y se abre desde otras páginas, como una ficha desde su lista |
| `DelayedInsert` | `false` | Las filas nuevas se insertan en la propia rejilla, o más tarde en una ficha ([Inserción en línea](#inserción-en-línea-delayedinsert)) |
| `Access` | `PageAccess.Internal` | `Public` o `Embedded` ([Páginas públicas e incrustadas](public-embedded-pages.md)) |
| `Personalizable` | `true` | Si los usuarios pueden personalizar la página ([Personalizar una página](icons-personalization.md#personalizar-una-página)) |
| `ExcelExport`, `ExcelImport` | `true` en listas | El menú *Excel* de una lista ([Excel desde las listas](excel-copy-company.md#excel-desde-las-listas)) |

El caption de una página es su `[Caption]` o el nombre de la clase separado en palabras. Una página muestra los campos
que declara su `Build` y nada más. Cómo se pinta cada campo (controles, formatos, disposiciones de una ficha) está en
[Controles y disposiciones](../components.md); lo que cambia por fila (visibilidad, edición, variables) en
[Páginas dinámicas](dynamic-pages.md); la lógica propia de la página en [Acciones](actions.md) y
[Diálogos y triggers de página](../dialogs-triggers.md).

## Direcciones, navegación y guardado

Cada página tiene su dirección legible y abrir cualquier detalle **navega** a ella: el botón atrás del
navegador vuelve a la página anterior y un enlace se puede compartir o recargar. Una lista es su caption en minúsculas y
con guiones (`/customers`, `/customers-scroll`, `/sales-invoices`); la ficha de una fila es la lista más la clave del
registro (`/customers/C0001`; una clave compuesta, un tramo por campo; sin clave propia, el `SystemId`); una fila nueva,
`/customers/new`. Una ficha que no es la ficha declarada de ninguna lista usa su propio caption (`/customer-tabs/C0001`).
Cuando varias listas declaran la misma ficha, un registro se queda bajo la lista desde la que se abrió
(`/my-opportunities/OPP-00001`), igual que su miga y *Back*; abierto desde cualquier otro sitio, va bajo la lista que muestra todas las
filas antes que bajo una que se abre filtrada (`IOnOpenPage` o una vista fija de la tabla).
Si dos extensiones declaran páginas con el mismo caption, las dos se distinguen con el nombre de su extensión delante
(`/acme-customers/customers`). Los filtros con los que se abre una lista (un indicador del inicio) van en la query con la
sintaxis de filtros (`/customers?Blocked=Yes&CreditLimit=..5000`), y la ficha nueva abierta desde una subpágina
recibe así su enlace (`/customer-contact-card/new?CustomerNo=C0001`). Las direcciones antiguas (`/page/{tipo}`,
`/page/{tipo}/{systemId}`) redirigen a la legible. Todas van detrás del cliente y el entorno
(`/default/production/customers/C0001`, ver [entornos](../environments.md)); `PageRoutes` las da relativas a esa base, así que
un enlace hecho a mano tampoco lleva barra delante (`customers/C0001`). `Back` en una ficha vuelve por el historial cuando se llegó desde la
app y a su lista cuando se abrió por enlace directo. La lista de la ruta recuerda sus filtros, orden y página mientras
dura la sesión del navegador, así que al volver de la ficha está como se dejó.

Una lista puede abrir la **ficha de otra tabla** al pulsar una fila, como la bandeja de pasos que abre el
documento: `list.OpensCard<ApprovalDocumentCard>(s => s.ApprovalNo)`, con el campo de la fila que guarda la clave de la
ficha (su clave primaria de un campo o su `SystemId`). La fila, su enlace (la columna de ese campo o, si no se muestra, la
primera) y *Detalle* navegan a la dirección de la ficha (la de su propia lista: `/approval-documents/12`); la lista no
ofrece *New*. Junto a `CardPage<T>()`, hacia algo que no es una ficha o con un campo que no tiene el tipo de la clave es
`DF0111`.

La ficha **se guarda sola**, sin botón *Save*: al salir de un campo el
valor pasa por sus [reglas de validación](validations.md) y, si se acepta, **queda en el registro** (las variables de la página se recalculan); si no,
el error queda bajo el campo y lo escrito no se pierde. El registro se **escribe** (`Modify`) cuando hace falta:

- al **salir de la página** (Back, una miga, `Ctrl+K`, atrás del navegador, abrir otra página);
- antes de **ejecutar una acción** de la página;
- al **recargar** desde la barra;
- cuando una **subpágina** lo necesita: añadir, editar o abrir una línea, o ejecutar una acción de la subpágina
  (al pasar de la cabecera a las líneas).

Si no se puede escribir (un gancho lo rechaza, alguien cambió la fila), el motivo se enseña y no se sale ni sigue la
subpágina; salir otra vez sin cambiar nada descarta lo pendiente. Un indicador junto al título dice *Unsaved changes*,
*Saving…*, *Saved* o *Not saved* (con error). Recargar o cerrar la pestaña con cambios sin escribir hace que el navegador
pregunte antes (`NavigationLock`): una recarga completa no pasa por la app y perdería lo pendiente. Una acción que
recarga la página (`Hyperlink` a una dirección de este sitio) escribe antes lo pendiente y espera a que el navegador
desarme ese aviso, así que no pregunta.

Una fila nueva se **inserta en cuanto su clave está completa** (al salir del campo clave, el comportamiento por
defecto) y la dirección pasa a la de la fila sin desmontar la ficha; si la inserción falla (una relación sin valor, un gancho),
el error se muestra y el siguiente campo aceptado vuelve a intentarlo. Con una clave numerada por serie o autoincremental,
la clave ya cuenta como completa y la fila se inserta al aceptar el primer campo. Con `card.NewDialog(…)`, *New* pide los campos en un
[diálogo](#crear-en-un-diálogo-newdialog). Con `[Page(DelayedInsert = true)]` en la
ficha, la fila nueva **no** se inserta al completar la clave sino al salir de ella o cuando una subpágina la necesita (ver
[Inserción diferida en una ficha](#inserción-diferida-en-una-ficha)). Salir de una fila nueva con algo escrito pero con la
clave a medias avisa de qué falta; salir otra vez la descarta.

Las listas son de **solo lectura** por defecto; el icono de lápiz de la derecha de la barra (solo con permiso de modificar
y alguna columna editable) pasa a **edición en línea** («Edit list»), celda a celda: el grid se dibuja como una hoja, con las
celdas delimitadas y las que no se pueden editar sombreadas (sin lápiz por celda), y pulsar una celda la abre en su sitio, selecciona su fila y muestra
el editor de su campo y el foco dentro, el valor pasa por sus reglas de validación, y Enter, el icono de aceptar o pulsar otra celda
lo aceptan; Escape descarta el cambio. El valor aceptado queda en la fila y **la fila se escribe al salir de
ella**: abrir una celda de otra fila, volver a solo lectura, recargar, ejecutar una acción, crear una línea
nueva o salir de la página; se comprueba que nadie cambió la fila desde que se cargó la lista y, si no se puede escribir,
se avisa y no se sale de ella. Cambiar de página u ordenar no pierde una fila sin escribir. El
mismo indicador de la ficha dice si hay filas sin escribir, si se está guardando una o si ya se guardó. En una subpágina, la ficha que
la contiene escribe antes sus propios cambios (y se inserta, si es nueva). Las
columnas declaradas `ReadOnly`, la clave, los campos calculados y los de sistema no se editan; una columna que se pinta
como insignia o barra se edita con el control por defecto de su tipo.

## Inserción en línea (`DelayedInsert`)

Por defecto **New** abre la ficha. Una lista o subpágina de lista puede declarar que sus filas nuevas se crean **en el
propio grid** con `DelayedInsert`:

```csharp
[Page(UsageCategory.Lists, DelayedInsert = true), Caption("Customer Comments")]
public class CustomerCommentList : ListPage<CustomerComment> { … }

[Page(DelayedInsert = true), Caption("Comments")]
public class CustomerCommentsPart : ListPartPage<CustomerComment> { … }   // en la ficha: card.Part<…>().Link(…)
```

Con él, **New** pasa la lista a edición y añade una línea vacía arriba (con los campos del enlace ya puestos si es una
subpágina) y abre su primera celda editable. La línea se rellena celda a celda —también la clave, que en una línea nueva sí
tiene editor, salvo la autoincremental— y **no se guarda celda a celda**: se inserta al **salir de la línea** (pulsar otra
fila, otra línea nueva, recargar, volver a solo lectura o salir de la página). Una línea nueva que no se tocó se descarta;
una que no se puede insertar (falta la clave, la rechaza `OnInsert` o ya existe) avisa y no deja salir, con lo escrito
intacto. Las líneas insertadas se quedan arriba hasta dejar de editar y entonces pasan a su sitio según el orden de la
lista. En las filas ya guardadas la clave no se edita. Hace falta permiso de insertar; sin permiso de modificar, solo se
editan las líneas nuevas.

En una lista, la lista debe dejar rellenar la clave: cada campo de la clave que no sea autoincremental tiene que ser una
columna editable o, en una subpágina, llegar por su `Link`. Si no, es `DF0071`. `DelayedInsert` solo vale en `ListPage`,
`ListPartPage` y `CardPage` (`DF0071` al compilar los metadatos; el analizador marca ya en el editor el atributo en
cualquier otra página).

### Inserción diferida en una ficha

En una `CardPage`, `DelayedInsert` aplaza la inserción: la fila nueva no se inserta al completar su clave sino
**al salir de ella** (salir de la página) o **cuando una subpágina la necesita** (añadir su primera línea, editar o abrir
una). Sirve para documentos cuya cabecera no debe existir hasta que se use, sobre todo con la clave numerada por una serie:
el número se toma al insertar, no al abrir la ficha. Las subpáginas se muestran en cuanto la clave está completa (con una
serie, desde el principio) y, al pulsar *New* en una, la cabecera se inserta, la dirección pasa a la suya y la línea nueva
hereda el número por el enlace. Las acciones de la fila se habilitan en cuanto la clave está completa, y ejecutar una
inserta antes la fila (hasta entonces siguen apagadas). Muestra: la ficha de cuenta del CRM (`Northwind.Crm.AccountCard`).
Para un registro que se crea con unos pocos campos encaja mejor un [diálogo](#crear-en-un-diálogo-newdialog).

```csharp
[Page(DelayedInsert = true), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }   // Account.No con [NumberSeries]; card.Part<AccountContactsPart>()…
```

### Crear en un diálogo (`NewDialog`)

Con `card.NewDialog(…)`, **New** abre un diálogo sobre la página actual en vez de una ficha vacía: el usuario rellena lo que
el registro necesita y **Create** lo inserta y abre su ficha. Hasta entonces no se crea nada, aunque la clave esté completa,
y **Cancel** lo descarta. Sirve para registros cuya creación hace trabajo de verdad o que no deben existir a medio rellenar:
una empresa, un entorno, un usuario.

```csharp
[Page(DelayedInsert = true), Caption("Company")]
public class CompanyCard : CardPage<Company>
{
    protected override void Build(CardBuilder<Company> card)
    {
        card.Group("General", g => { g.Field(c => c.Name); g.Field(c => c.DisplayName); });
        card.NewDialog();                                    // todos los campos que el usuario puede rellenar
        // card.NewDialog(c => c.Name, c => c.DisplayName);  // solo estos
    }
}
```

- Los campos conservan los grupos, el orden, los controles y las reglas de la ficha. La clave que hay que rellenar y los campos
  `NotBlank` se piden siempre, aunque no se nombren, igual que lo que traía el registro al abrirse (`ActionContext.OpenNew`,
  el enlace de una subpágina). La `Description` de un grupo se muestra encima de sus campos.
- `IOnOpenPage` e `IOnNewRecord` se ejecutan como en la ficha nueva. Si la inserción se rechaza, el motivo se muestra en el
  diálogo, con lo escrito intacto.
- Un campo que no está en la ficha es `DF0650`.
- Vale en cualquier sitio que abra un registro nuevo: la lista, una subpágina, un calendario o una acción. La dirección de una
  ficha nueva (`/companies/new`) sigue abriendo la ficha vacía, así que `DelayedInsert` sigue diciendo cuándo inserta esa.

Las fichas del sistema base (empresas, usuarios, roles, conjuntos de permisos, perfiles, series numéricas, cuentas de correo,
movimientos de la cola de trabajos y las fichas del centro de administración) se crean así. La excepción es la ficha de
cliente de API: se inserta al rellenar su nombre, porque el secreto solo se enseña al crear el cliente.

## Controles y layouts de la ficha

Cada campo se pinta con el componente de Blazor Blueprint que toca por su tipo, o con el que pide `.Control(FieldControl.X)`
(estrellas, deslizador, etiquetas, máscara, hora, selector múltiple, color, texto enriquecido, imagen, insignia, código de
barras…), con opciones como `.Range(...)`, `.Mask(...)`, `.Help(...)`, `.Importance(...)` o `.Style(...)`; la ficha coloca
sus grupos como tarjetas, FastTabs plegables o pestañas (`card.Layout(CardLayout.FastTabs)`). El inventario completo, con lo
que se deja fuera y por qué, está en [`docs/es/components.md`](../components.md).

## Ayuda emergente de los campos y texto de la página

```csharp
[Page(AboutText = "A project with its plan, tasks and time. Hours logged on its tasks count against the budget.")]
public class ProjectCard : CardPage<Project>
{
    protected override void Build(CardBuilder<Project> card) => card.Group("General", g =>
    {
        g.Field(p => p.Code);
        g.Field(p => p.Manager).ToolTip("Who answers for this project's dates and budget.");
    });
}
```

- La ayuda emergente de un campo viene de su tabla (`[ToolTip("…")]`, [Campos](fields.md#declarar-un-campo));
  `.ToolTip("…")` en un campo de ficha o una columna de lista da a esta página su propio texto. Una extensión de página la
  cambia con `Modify(nombre, m => m.ToolTip("…"))` o en los campos que añade
  ([Extender otras extensiones](table-page-extensions.md)).
- En una ficha, el caption de un campo con ayuda emergente sale subrayado con puntos y el texto aparece al dejar el
  puntero encima; en una lista es la cabecera de la columna. Una columna sin ayuda emergente enseña ahí su `.Help(…)`,
  porque una lista no tiene sitio para la ayuda bajo cada celda.
- `[Page(AboutText = "…")]` es una explicación corta de la página: la enseña un botón de información junto al título.
- Las dos son claves de traducción, como los captions. En una página API, la ayuda emergente de los campos y el texto de
  la página son las descripciones (`Core.Description`) de sus propiedades y de su tipo de entidad en `$metadata`.
