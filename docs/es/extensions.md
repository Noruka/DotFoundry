# Extensiones instalables

[English](../extensions.md) · **Español**

Una extensión es un proyecto de C# que solo referencia `DotFoundry.Sdk` y declara tablas y páginas con atributos. `[Page(UsageCategory.Lists)]` da a una página su categoría de uso: con ella aparece en el buscador (`Ctrl+K`) dentro de ese grupo (`Lists`, `Tasks`, `ReportsAndAnalysis`, `Documents`, `History`, `Administration`, o un grupo que declara la propia extensión: [Categorías de uso propias](#categorías-de-uso-propias)); un `[Page]` sin categoría no se busca y se abre desde otras páginas, como una ficha desde su lista.
Se distribuye como un `.nupkg` corriente (`dotnet pack`), cuyo **id de paquete es el id de la extensión**
(`[assembly: Extension("acme.sales")]` ↔ `<PackageId>acme.sales</PackageId>`).

## Direcciones, navegación y guardado

Cada página tiene su dirección legible (10/10/2026) y abrir cualquier detalle **navega** a ella: el botón atrás del
navegador vuelve a la página anterior y un enlace se puede compartir o recargar. Una lista es su caption en minúsculas y
con guiones (`/customers`, `/customers-scroll`, `/sales-invoices`); la ficha de una fila es la lista más la clave del
registro (`/customers/C0001`; una clave compuesta, un tramo por campo; sin clave propia, el `SystemId`); una fila nueva,
`/customers/new`. Una ficha que no es la ficha declarada de ninguna lista usa su propio caption (`/customer-tabs/C0001`).
Si dos extensiones declaran páginas con el mismo caption, las dos se distinguen con el nombre de su extensión delante
(`/acme-customers/customers`). Los filtros con los que se abre una lista (un indicador del inicio) van en la query con la
sintaxis de filtros (`/customers?Blocked=Yes&CreditLimit=..5000`), y la ficha nueva abierta desde una subpágina
recibe así su enlace (`/customer-contact-card/new?CustomerNo=C0001`). Las direcciones antiguas (`/page/{tipo}`,
`/page/{tipo}/{systemId}`) redirigen a la legible. Todas van detrás del cliente y el entorno
(`/default/production/customers/C0001`, ver [entornos](environments.md)); `PageRoutes` las da relativas a esa base, así que
un enlace hecho a mano tampoco lleva barra delante (`customers/C0001`). `Back` en una ficha vuelve por el historial cuando se llegó desde la
app y a su lista cuando se abrió por enlace directo. La lista de la ruta recuerda sus filtros, orden y página mientras
dura la sesión del navegador, así que al volver de la ficha está como se dejó.

Una lista puede abrir la **ficha de otra tabla** al pulsar una fila (19/10/2026), como la bandeja de pasos que abre el
documento: `list.OpensCard<ApprovalDocumentCard>(s => s.ApprovalNo)`, con el campo de la fila que guarda la clave de la
ficha (su clave primaria de un campo o su `SystemId`). La fila, su enlace (la columna de ese campo o, si no se muestra, la
primera) y *Detalle* navegan a la dirección de la ficha (la de su propia lista: `/approval-documents/12`); la lista no
ofrece *New*. Junto a `CardPage<T>()`, hacia algo que no es una ficha o con un campo que no tiene el tipo de la clave es
`DF0111`.

La ficha **se guarda sola** (10/10/2026 y 17/10/2026), sin botón *Save*: al salir de un campo el
valor pasa por `OnValidate` y, si se acepta, **queda en el registro** (las variables de la página se recalculan); si no,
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
la clave ya cuenta como completa y la fila se inserta al aceptar el primer campo. Con `[Page(DelayedInsert = true)]` en la
ficha, la fila nueva **no** se inserta al completar la clave sino al salir de ella o cuando una subpágina la necesita (ver
[Inserción diferida en una ficha](#inserción-diferida-en-una-ficha)). Salir de una fila nueva con algo escrito pero con la
clave a medias avisa de qué falta; salir otra vez la descarta.

Las listas son de **solo lectura** por defecto; el icono de lápiz de la derecha de la barra (solo con permiso de modificar
y alguna columna editable) pasa a **edición en línea** («Edit list»), celda a celda: pulsar una celda la abre con
el editor de su campo y el foco dentro, el valor pasa por `OnValidate`, y Enter, el icono de aceptar o pulsar otra celda
lo aceptan; Escape descarta el cambio. El valor aceptado queda en la fila y **la fila se escribe al salir de
ella** (17/10/2026): abrir una celda de otra fila, volver a solo lectura, recargar, ejecutar una acción, crear una línea
nueva o salir de la página; se comprueba que nadie cambió la fila desde que se cargó la lista y, si no se puede escribir,
se avisa y no se sale de ella. Cambiar de página u ordenar no pierde una fila sin escribir. En una subpágina, la ficha que
la contiene escribe antes sus propios cambios (y se inserta, si es nueva). Las
columnas declaradas `ReadOnly`, la clave, los campos calculados y los de sistema no se editan; una columna que se pinta
como insignia o barra se edita con el control por defecto de su tipo.

### Inserción en línea (`DelayedInsert`)

Por defecto **New** abre la ficha. Una lista o subpágina de lista puede declarar que sus filas nuevas se crean **en el
propio grid** con `DelayedInsert` (11/10/2026):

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

#### Inserción diferida en una ficha

En una `CardPage` (17/10/2026), `DelayedInsert` aplaza la inserción: la fila nueva no se inserta al completar su clave sino
**al salir de ella** (salir de la página) o **cuando una subpágina la necesita** (añadir su primera línea, editar o abrir
una). Sirve para documentos cuya cabecera no debe existir hasta que se use, sobre todo con la clave numerada por una serie:
el número se toma al insertar, no al abrir la ficha. Las subpáginas se muestran en cuanto la clave está completa (con una
serie, desde el principio) y, al pulsar *New* en una, la cabecera se inserta, la dirección pasa a la suya y la línea nueva
hereda el número por el enlace. Las acciones de la fila se habilitan en cuanto la clave está completa, y ejecutar una
inserta antes la fila (hasta entonces siguen apagadas). Muestra: la ficha de cuenta del CRM (`Northwind.Crm.AccountCard`).
Las fichas del sistema base (empresas, usuarios, roles, conjuntos de permisos, perfiles, series numéricas, cuentas de
correo, movimientos de la cola de trabajos y las fichas del centro de administración) también lo usan, así que no se crea
nada mientras se rellena la ficha; la excepción es la ficha de cliente de API, porque el secreto solo se enseña al crear
el cliente.

```csharp
[Page(DelayedInsert = true), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }   // Account.No con [NumberSeries]; card.Part<AccountContactsPart>()…
```

### Campos autoincrementales (`[AutoIncrement]`)

Con `[AutoIncrement]`, PostgreSQL numera el campo al insertar (columna `GENERATED BY DEFAULT AS IDENTITY`):

```csharp
[Key, AutoIncrement]
[Field("entry_no"), Caption("Entry No.")]
public int EntryNo { get; set; }
```

Solo en un campo de la **clave primaria** (`[Key]`, sola o compuesta: las líneas de un documento con `DocumentNo` +
`LineNo`), solo de tipo **`int`** y solo uno por tabla (11/10/2026); cualquier otro uso es `DF0070`, en el
analizador y al compilar los metadatos. El campo no se edita: la ficha y la lista lo muestran vacío hasta que la fila se
inserta y entonces con su número, y una fila nueva no espera a que tenga valor (la ficha la inserta al aceptar el primer
campo si el resto de la clave está completo). Un número dado a mano en código se respeta (importaciones). El contador es
de la tabla, no por empresa, y puede dejar huecos: una inserción que falla consume su número. Convertir en autoincremental
un campo que ya existe es un cambio sin pérdida: el sincronizador le añade la identidad y adelanta el contador al mayor
número que ya hay; quitarle `[AutoIncrement]` deja los datos como están.

## Controles y layouts de la ficha

Cada campo se pinta con el componente de Blazor Blueprint que toca por su tipo, o con el que pide `.Control(FieldControl.X)`
(estrellas, deslizador, etiquetas, máscara, hora, selector múltiple, color, texto enriquecido, imagen, insignia, código de
barras…), con opciones como `.Range(...)`, `.Mask(...)`, `.Help(...)`, `.Importance(...)` o `.Style(...)`; la ficha coloca
sus grupos como tarjetas, FastTabs plegables o pestañas (`card.Layout(CardLayout.FastTabs)`). El inventario completo, con lo
que se deja fuera y por qué, está en [`docs/es/components.md`](components.md).

## Subpáginas, FactBoxes y panel de filtros

Una página puede colocar otras dentro (10/10/2026):

- **`ListPartPage<T>`** (ListPart): una lista que se muestra dentro de otra página. En una ficha va en el contenido, debajo
  de los grupos, con `card.Part<CustomerContactsPart>()`; en el panel lateral derecho, con `FactBox<T>()`. Se enlaza con el
  registro anfitrión: `.Link<CustomerContact>(c => c.CustomerNo, c => c.No)` (campo de la subpágina,
  campo del anfitrión; se puede repetir). El enlace filtra la subpágina sin que el usuario lo vea ni lo pueda quitar, y un
  registro nuevo creado desde ella (**New** navega a su ficha con el enlace en la dirección) nace con esos campos rellenos.
  Las filas se abren en su ficha (`CardPage<T>()`), y al volver atrás la subpágina se vuelve a cargar.
  Como un grupo de la ficha, se pliega y despliega pulsando su título o la flecha (`Shared/FoldableCard`): plegada no carga
  sus filas, y el estado se recuerda por página mientras dura el circuito (`Services/CardFolds`).
- **`FactBoxPage<T>`** (CardPart): campos de solo lectura (`factBox.Field(c => c.CreditLimit).Format("N2")`) para el panel
  lateral derecho, `list.FactBox<CustomerDetailsFactBox>()` o `card.FactBox<…>()`. Sobre la misma tabla que la página
  anfitriona muestra el registro en curso; sobre otra tabla, el primer registro que cumple el `Link`. En una lista, los
  FactBoxes siguen a la fila seleccionada (la última marcada o pulsada); sin fila, piden que se seleccione una.
- El **panel de FactBoxes** se pliega y despliega con el icono de panel de la derecha de la barra de acciones (nace
  abierto); el **panel de filtros** de una lista, con el botón *Filters* (nace plegado). Los dos se deslizan al abrirse
  y cerrarse (`Shared/SidePane`, transición de anchura de Tailwind; el contenido se desmonta al terminar de cerrarse).
  El estado se recuerda por página durante la sesión.
- El **panel de filtros** empieza solo con los campos que ya tienen filtro (los de la dirección o de una vista) y con el
  selector **Añadir filtro** se suman los que hagan falta; **Quitar** saca el campo del panel y borra
  su filtro. Los campos son las columnas de la lista y los declarados con `list.FilterField(c => c.Email)`. Cada uno tiene
  el control que le toca: un **enumerado** tiene un desplegable de varias opciones; un campo con `[TableRelation]` tiene un
  selector múltiple que busca en la tabla relacionada en el servidor (lotes de 50, como el lookup de la ficha); el resto, una
  caja de texto con la sintaxis de filtros (ver [Filtros](#filtros)).
  Las elecciones de los desplegables se escriben como lista de valores (`Open|Pending`, la sintaxis de filtros). Una expresión que
  no es una lista (`<>Done`, comodines, fechas) se queda en la caja de texto. Ninguna caja lleva texto de ejemplo.
  Escribe en el mismo estado de filtros que las cabeceras del grid, así que lo puesto en un sitio se ve en el otro; un texto
  que no se entiende se explica bajo el campo y no filtra. Cambiar el panel no reescribe la dirección: las **vistas** y los
  enlaces sí llevan sus filtros en ella. Arriba están las **vistas** de la lista y, si la tabla tiene campos
  `[FlowFilterField]`, una sección **Filter totals by** con ellos (también solo los puestos o añadidos).
- Las subpáginas no llevan categoría de uso (no salen en `Ctrl+K`). Una subpágina que no es un `ListPartPage` o un
  `FactBoxPage` instalado es `DF0020`; un `Link` entre campos que no existen o de distinto tipo, `DF0021`. Los dos tipos
  van en cualquier zona: un `FactBoxPage` en el contenido se pinta como tarjeta plegable con sus campos, y un
  `ListPartPage` en un panel lateral, como lista embebida.

### Páginas compuestas: zonas y elementos con nombre

Desde el 25/11/2026 la disposición de una lista o una ficha es un **árbol de elementos con nombre** repartido en tres
zonas. `ListBuilder` y `CardBuilder` derivan de `PageBuilder<T>`, que añade lo genérico; lo de siempre (`Group`, `Part`,
`FactBox`, `Column`…) sigue igual y es un atajo sobre ese árbol.

| Zona | Método | Qué admite |
| --- | --- | --- |
| Contenido | `Content(c => …)` | grupos, subpáginas, filas, pestañas y, en una lista, la tabla (`Repeater`) |
| Panel izquierdo | `Start(s => …)` | subpáginas (`Part<T>()`) |
| Panel derecho | `End(e => …)` | subpáginas; `FactBox<T>()` es el atajo |

```csharp
// Una lista con su tabla arriba, una fila debajo con las actividades de la oportunidad seleccionada y un resumen, y las
// estadísticas de la cuenta en el panel izquierdo.
list.Content(c => c.Row("Selected", r =>
{
    r.Part<OpportunityActivitiesPart>().Caption("Activities").Span(8).Link<Activity>(a => a.OpportunityNo, o => o.No);
    r.Group("Summary", g => { g.Field(o => o.Stage); g.Field(o => o.ExpectedClose); }).Columns(1).Span(4);
}));
list.Start(s => s.Part<AccountStatisticsFactBox>().Caption("Account").Link<Account>(a => a.No, o => o.AccountNo));

// Una ficha con pestañas en el contenido.
card.Content(c => c.Tabs("Details", t =>
{
    t.Tab("Billing", b => b.Group("Invoicing", g => g.Field(x => x.PaymentTerms)));
    t.Tab("Shipping", s => s.Part<ShipToAddressesPart>().Link<ShipToAddress>(a => a.CustomerNo, x => x.No));
}));
```

- **Elementos**: `Group(caption, …)`, `Part<T>()`, `Repeater()` (la tabla de una lista; si no se coloca, va la primera del
  contenido), `Row(nombre, …)` (rejilla de 12 columnas: cada hijo ocupa `Span(n)`, de 1 a 12, a partir de pantallas
  grandes; sin `Span`, la fila entera) y `Tabs(nombre, t => t.Tab(caption, …))`. En una lista, los grupos enseñan de solo
  lectura la fila seleccionada; en una ficha se editan como siempre, con su layout (`Cards`, `FastTabs`, `Tabs`).
- **Nombres**: todo elemento tiene uno, único en la página, y es el ancla de las extensiones y la clave de la
  personalización. Salen solos: el caption de un grupo, el nombre de la clase de una subpágina (`AccountContactsPart`),
  `Repeater` para la tabla y la propiedad para un campo. `.Name("…")` pone otro y manda sobre el derivado; hace falta, por
  ejemplo, para colocar dos veces la misma subpágina.
- **Seguir a otra subpágina** (`FromPart`): `card.FactBox<ContactDetailsFactBox>().FromPart<AccountContactsPart>()` (o
  `.FromPart("nombre")`) hace que la subpágina siga a la fila elegida en ese `ListPart` de la misma página en vez de al
  registro anfitrión; el `Link` se escribe entonces contra la tabla de esa subpágina, y sin `Link` un `FactBoxPage` de la
  misma tabla enseña la fila elegida. Mientras no hay fila elegida, pide que se elija una.
- Los grupos y las subpáginas se siguen reordenando y ocultando en *Personalizar*: cada uno ocupa los huecos de su clase en
  su contenedor, en el orden personalizado.
- Reglas del compilador: nombre repetido, `DF0022`; grupo, fila o pestaña en un panel lateral, tabla fuera del contenido de
  primer nivel de una lista o repetida, o cualquier cosa que no sea la tabla en el contenido de un `ListPart`, `DF0024`;
  `Span` fuera de 1 a 12 o en un elemento que no está en una fila, `DF0025`; `FromPart` a una subpágina que no existe, que no es un `ListPart`, a sí misma o con un
  `Link` contra campos que no son de su tabla, `DF0026`.

## Filtros

Toda la plataforma entiende la misma sintaxis de filtros (`DotFoundry.Metadata/FilterExpression`): el panel de filtros,
la dirección de una lista (`/tasks?State=<>Done&DueDate=..t`), `MatchesFilter` en un FlowField, los widgets, los diagramas y las
vistas.

| Escribe | Significa |
| --- | --- |
| `C100`, `<>C100` | igual, distinto |
| `>1000`, `>=1000`, `<1000`, `<=1000` | comparaciones (números, fechas, horas y texto) |
| `1000..5000`, `1000..`, `..5000` | entre, desde, hasta |
| `Open\|Pending` | O (la prioridad más baja) |
| `>=10&<=20`, `<>Resolved&<>Closed` | Y |
| `(A\|B)&<>C` | paréntesis |
| `''`, `<>''` | vacío, no vacío |
| `A*`, `*review*`, `C?00` | comodines (solo texto, sin distinguir mayúsculas) |
| `@abc` | sin distinguir mayúsculas (el texto ya no las distingue; se acepta por compatibilidad) |
| `'a\|b'` | texto literal entre comillas simples (`''` dentro es una comilla) |
| `Yes`, `No` | booleanos (también `true`/`false`, `sí`, `1`/`0`) |
| `t`, `today`, `w`, `workdate` | hoy (fecha de trabajo = hoy) |
| `-7D`, `t+1M`, `CM`, `-CM`, `CW`, `CQ`, `CY`, `CM+1D` | fórmulas de fecha: unidades `D`, `W`, `M`, `Q`, `Y`; `C` es el final del periodo y `-C` su principio (semana de lunes a domingo) |
| `%me` | el código del usuario que consulta (texto; pensado para campos `[UserCode]`) |

Un enumerado se escribe por el nombre del miembro o por su caption; un [enumerado extensible](#enumerados-extensibles), también por su ordinal, con los valores que le añaden las extensiones instaladas. Las fechas relativas se calculan al ejecutar la
consulta, así que la vista «Due this week» (`DueDate` = `-CW..CW`) siempre mira la semana en curso. Un texto que no
se entiende se rechaza con el motivo (`'x' is not a number.`, `A '(' is not closed.`, `Use Yes or No.`…): en el panel,
bajo el campo; en el código, con `DF0082` al compilar.

En la consulta, una expresión sencilla (`<>C100`, `1..5`) se convierte en el operador del grid y se ve en la cabecera de la
columna; una compuesta viaja entera como texto (`ListOperator.Matches`, `ListFilter.Of(campo, "A*|B*")`) y se traduce a
SQL en `TableQuery` (`ILIKE` para los comodines, `NOT` con `IS NULL` para `<>`).

### Vistas de una lista

Una lista puede declarar filtros con nombre que salen arriba del panel de filtros. Elegir una navega
a la dirección de la lista con sus filtros (se comparte y vuelve atrás como cualquier filtro); *All* los quita.

```csharp
list.View("Open", v => v.Where(t => t.State, "<>Done"));
list.View("Overdue", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "..t-1D"));
list.View("Due this week", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "-CW..CW"));
```

Una extensión de página añade vistas con `AddView(caption, …)`. Una vista sin caption, con caption repetido o sobre un
campo que no es de la tabla es `DF0082`.

En una lista con desplazamiento infinito (`list.Paging(PagingMode.InfiniteScroll)`) se filtra desde el panel, no desde la
cabecera de la columna: Blueprint 4.1.0, virtualizado con `ItemsProvider`, pinta «No results» sin pedir datos en cuanto su
estado lleva un filtro, así que `ListView` guarda ahí los filtros en un estado aparte y los añade a la consulta.

### Totales de una lista

Igual que los totales bajo las líneas de un documento, una lista o subpágina de lista puede mostrar una barra de totales
bajo el grid (13/11/2026). Cada columna con `Total()` lleva su total; `ShowCount()` añade el recuento de filas (útil en una
subpágina, que no tiene la cabecera con el recuento).

```csharp
protected override void Build(ListBuilder<SalesLine> list)
{
    list.Column(l => l.Quantity).Total();                   // suma
    list.Column(l => l.Amount).Total().Format("N2");
    list.Column(l => l.UnitPrice).Total(TotalKind.Average); // también Min y Max
    list.ShowCount();
}
```

- Se calculan en SQL (`TableService.TotalsAsync` → `TableAggregates.TotalAsync`) sobre **todas** las filas que cumplen
  los filtros de la lista (panel, columnas, vista, `SourceTableView`, enlace de la subpágina y búsqueda), no solo las
  cargadas. Sin filas, la suma es 0 y el resto queda vacío.
- Un FlowField también se totaliza (la subconsulta de cada fila dentro del agregado); si quien mira no puede calcularlo
  (`CanCalculate`), su total sale vacío como la columna.
- Con filas marcadas, debajo de cada total va el de la selección («Selected: …»). Con «todas las que coinciden» es el
  mismo que el del filtro y no se repite.
- Se vuelven a calcular al cambiar los filtros, al recargar y al escribir una fila editada o insertada en línea.
- El formato es el de la columna (`Format`); si no tiene, `N0` para enteros (salvo la media) y `N2` para el resto.

`Total()` en una columna que no es numérica, en una variable de página, en un campo de grupo o del panel de filtros, o en
una página que no es una lista, y `ShowCount()` fuera de una lista, son `DF0320`.

### Personalizar una página

Con *Personalize* (13/11/2026), el usuario cambia la disposición de una página sin tocar el código.
El botón *Personalize* (icono de deslizadores, a la derecha de la barra de acciones) abre un panel lateral con lo que la
página declara:

- En una lista, las columnas: arrastrar para ordenar y un interruptor para mostrar u ocultar. En la propia lista también
  se arrastra la cabecera para moverla y su borde para ensancharla; se guarda al soltar.
- En una ficha, los grupos y los campos de cada grupo, y las subpáginas (`Part<T>()`).
- En las dos, los FactBoxes, también los del sistema (adjuntos y visor).

Una columna toma el ancho que le da la página (`list.Column(c => c.Name).Width(240)`, en píxeles) o, sin él, uno calculado
a partir de su título y del tipo de valor. Si las columnas no caben, la lista tiene scroll horizontal; si sobra espacio, se
estiran hasta llenarlo. Un valor más largo que su columna termina en puntos suspensivos.

Solo se muestra lo que la página declara (13/11/2026): no se añaden campos de la tabla que el código no puso. Lo
que el código marca `Hidden()` empieza oculto y el usuario lo puede mostrar; la clave, los campos `[Required]` y lo marcado
`Locked()` no se ocultan nunca:

```csharp
list.Column(c => c.Notes).Hidden();     // oculta por defecto; «Personalize» la muestra
list.Column(c => c.Balance).Locked();   // siempre visible
```

Hay dos niveles: el del **perfil** (la base de todos sus usuarios) y el del **usuario** encima. En cada lista
(columnas, grupos, campos de un grupo, subpáginas, FactBoxes) manda la del usuario si la tiene; si no, la del perfil. Quien
puede modificar `dotfoundry.page_personalization` (un administrador) elige en el panel «Personalize for» un perfil y guarda
para él. «Restore default» borra lo de ese nivel.

Lo guardado usa claves estables (`FieldMetadata.Key` de cada campo, el caption del código de cada grupo, el nombre de la
página de cada subpágina o FactBox, `attachments` y `preview` para los del sistema): una clave que el código quitó se ignora
y un elemento que el código añade después aparece detrás del que le precede en el código, así que actualizar una extensión
nunca rompe una personalización. `[Page(Personalizable = false)]` la desactiva en una página. `Hidden()` junto a `Locked()`, o
`Hidden()` en la clave o en un campo `[Required]`, es `DF0321`.

### Favoritos y recientes

La estrella junto al título de una página que sale en el buscador (con categoría de uso) la marca como favorita; abrirla
la apunta como reciente. Al abrir `Ctrl+K`, con la búsqueda aún vacía, solo salen Inicio y los grupos «Favorites» y
«Recent» (las 10 últimas) del usuario, con las páginas que sigue pudiendo abrir, más una pista para escribir; la lista
completa de páginas agrupadas por categoría aparece cuando el usuario escribe.

### Categorías de uso propias

Además de las categorías incorporadas, una extensión puede declarar sus propios grupos del buscador. Una categoría es
una clase sellada que deriva de `UsageCategoryDefinition`; su caption es su `[Caption]` (traducido en
`Translations/*.es.json` como cualquier otro caption) o, sin él, el nombre de la clase separado en palabras. Las páginas
y los informes pasan su tipo en lugar de un `UsageCategory`:

```csharp
[Caption("Fleet")]
public sealed class FleetCategory : UsageCategoryDefinition;

[Page<FleetCategory>, Caption("Vehicles")]
public class VehicleList : ListPage<Vehicle> { … }

[Report<FleetCategory>("vehicle-usage"), Caption("Vehicle usage")]
public class VehicleUsageReport : ReportDefinition { … }
```

- `Ctrl+K` muestra primero los grupos incorporados, en su orden de siempre, y después los grupos de las extensiones que
  tienen al menos una página o informe que el usuario puede abrir, por caption. Escribir el caption de la categoría
  encuentra todas sus páginas.
- La identidad de una categoría es el nombre completo de su tipo: una extensión que depende de otra puede poner sus
  páginas e informes en los grupos de la otra usando su tipo. Dos clases distintas son dos grupos distintos, aunque
  tengan el mismo caption.
- Una clase por archivo, en `UsageCategories/` (`UsageCategories/FleetCategory.UsageCategory.cs`).
- Un tipo que no deriva de `UsageCategoryDefinition`, es abstracto o no está en una extensión instalada es `DF0460`.
- *Page Information* muestra el caption de la categoría, incorporada o propia.

### Campos de usuario (`[UserCode]`) y `%me`

Para relacionar un registro con un usuario: `[UserCode]` en un campo de texto guarda el código de un usuario de la
plataforma (`ICurrentUser.UserCode`, ver [seguridad](security.md#código-de-usuario)). La ficha lo edita con un lookup que
busca usuarios por código, nombre o correo; al validar se guarda el código en mayúsculas y uno que no existe se rechaza
(`'X' is not a user.`). También vale en un campo calculado (`FlowMethod.Lookup` del campo de usuario de otra tabla), que
se pinta y filtra igual.

En un filtro, `%me` es el código de quien consulta: en listas, vistas, widgets, acciones (`ActionContext.User.UserCode`) y
filtros de borrado. Sin usuario (un cliente M2M, un job), `%me` no coincide con nada. Muestra en Northwind.Helpdesk:

```csharp
[UserCode, MaxLength(50), Field("user_code"), Caption("User")]
public string? UserCode { get; set; }                                   // Agent: el usuario que trabaja como agente

[UserCode, MaxLength(50), Field("agent_user"), Caption("Agent User"), Computed]
public string? AgentUser { get; set; }                                  // Ticket: el usuario del agente asignado
// In Ticket.Computed:
c.Field(x => x.AgentUser).Lookup<Agent>(a => a.UserCode, (x, a) => a.Code == x.AgentCode);

list.View("My tickets", v => v.Where(t => t.Status, Ticket.OpenFilter).Where(t => t.AgentUser, "%me"));
```

`[UserCode]` en algo que no es texto o junto a `[TableRelation]` o `[FlowFilterField]` es `DF0087`. No hay tabla «User
Setup» de la plataforma: cada extensión guarda su configuración por usuario en su propia tabla con un campo `[UserCode]`
como clave.

## Páginas públicas

Una ficha o una lista puede abrirse sin sesión, como el portal de una app SaaS (punto 2, 15/10/2026):

```csharp
[Page(Access = PageAccess.Public), Caption("Open a ticket")]
public class PublicTicketForm : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card) => card.Group("Your request", g =>
    {
        g.Field(t => t.Subject).FullWidth();
        g.Field(t => t.AccountNo).Help("Your customer number, as it appears on your invoices.");
        g.Field(t => t.Description).Control(FieldControl.Textarea).FullWidth();
    });
}

[Page(Access = PageAccess.Public), Caption("Our services")]
public class PublicServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Name);
        list.Column(s => s.Price).Format("N2");
        list.SourceTableView(v => v.Where(s => s.Online, "Yes"));
    }
}

[PermissionSet("NW-HELPDESK-PUBLIC", "Northwind Helpdesk: public ticket form")]
public sealed class PublicTicketPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Ticket>(TablePermission.Insert).Page<PublicTicketForm>();
}
```

- La dirección es `/{tenant}/{entorno}/public/{caption}` (`/default/production/public/open-a-ticket`), con un layout propio
  sin cabecera de la app. Una página pública no sale en Ctrl+K ni en el inicio salvo que además tenga categoría de uso.
- Una **ficha** es un formulario de alta: los campos de sus grupos con su control (sin calculados, de sistema,
  autoincrementales ni de solo lectura) y «Send», que inserta la fila por `TableService` (validaciones, ganchos, eventos y
  series como siempre) y enseña su clave como referencia. Una **lista** es de solo lectura y paginada.
- `SourceTableView` es un filtro fijo de la lista, con la sintaxis de filtros, que el
  visitante no ve ni puede quitar; también vale en una lista normal.
- El visitante usa el rol del sistema **Anonymous** (ver [seguridad](security.md#páginas-públicas-límites)): la página
  solo se abre si ese rol puede ejecutarla e insertar (ficha) o leer (lista) su tabla, así que la extensión declara el
  conjunto de permisos y el administrador se lo asigna. Hay límites por dirección IP para aperturas y envíos.
- No pueden ser públicas las páginas de configuración, de diagrama ni de API, ni las que tienen acciones, subpáginas,
  FactBoxes o adjuntos, ni una lista con ficha, edición en línea o `DelayedInsert`: es `DF0088`.

## Páginas incrustadas

Una ficha o un diagrama se abre dentro de otra
aplicación en un iframe (13/11/2026), sin sesión, con un enlace firmado y de corta duración. La página se declara incrustable y un cliente de la API
pide el enlace con `IEmbedLinks`, por inyección, en una acción `[ServiceEnabled]`:

```csharp
[Page(Access = PageAccess.Embedded), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }

[PageAction("Embed link", Permission = "Read"), ServiceEnabled]
public void EmbedLink(Account account, ActionContext<Account> context, IEmbedLinks links)
    => context.Hyperlink(links.Create<AccountCard>(account));            // POST …/DotFoundry.embedLink → {"value": "https://…"}

// Un diagrama, con filtros por propiedad (sintaxis de filtros):
links.Create<AccountHierarchy>(new Dictionary<string, string> { ["No"] = "NW-1000|NW-1010" }, TimeSpan.FromMinutes(5));
```

- `PageAccess.Embedded` sigue siendo una página normal dentro de la aplicación; además se puede incrustar. Solo una ficha (un
  registro) o un diagrama, y nunca sobre una tabla de configuración (`DF0326`).
- El enlace es `https://…/{tenant}/{entorno}/embed/{página}?t=…`. El token va cifrado y firmado con Data Protection (las claves
  de `DOTFOUNDRY_KEYS_PATH`) y lleva el entorno, la empresa, la página, el registro o los filtros, el cliente que lo pidió y sus
  roles. Dura 10 minutos si no se dice otra cosa, como mucho una hora. Al abrirlo se canjea y se quita de la dirección.
- Solo lo pide un cliente de la API (13/11/2026): la página incrustada ve lo que dejan leer los roles
  de ese cliente y es de **solo lectura** aunque esos roles den más (sin acciones, sin abrir filas, sin mover nodos).
- La ficha incrustada pinta sus grupos y sus subpáginas; no lleva FactBoxes, adjuntos ni el visor, porque la descarga de
  archivos exige sesión.
- Quién puede meterla en un iframe lo decide `DotFoundry:Embedding:AllowedOrigins` ([despliegue](deployment.md)).

Muestra: la ficha de cuenta y la jerarquía del CRM, con las acciones `embedLink` y `hierarchyLink` de la API de cuentas.

## Crear una extensión

La forma corta es el asistente `dotnet dotfoundry new` (herramienta `tools/DotFoundry.Cli`, paquete `DotFoundry.Tool`; 25/11/2026):
pregunta los datos de la extensión, enseña un resumen y la crea con la plantilla `dotfoundry-extension`, que viaja dentro de
la herramienta (siempre de la misma versión; no hace falta instalar `DotFoundry.Templates`). Con los paquetes publicados en
nuget.org basta con `dotnet tool install -g DotFoundry.Tool` y `dotnet dotfoundry new`. Sin terminal, el repositorio
plantilla [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) (*Use this template* en
GitHub y `./rename.sh Contoso.Sales`) da lo mismo que la plantilla con sus valores por defecto. Para probar con paquetes
compilados en local (antes de publicar una versión):

```bash
for p in Sdk Metadata Data ControlPlane Runtime Security Testing; do
  dotnet pack src/DotFoundry.$p -c Release -o ./nupkgs              # el SDK y el kit de pruebas (y lo que este trae)
done
dotnet pack tools/DotFoundry.Cli -c Release -o ./nupkgs           # el asistente (DotFoundry.Tool.0.4.0.nupkg)
dotnet tool install -g DotFoundry.Tool --add-source ./nupkgs      # o sin -g, en un dotnet-tools.json del repositorio
dotnet dotfoundry new                                             # pregunta todo
```

| Pregunta | Opción | Por defecto | Regla |
| --- | --- | --- | --- |
| Nombre del proyecto (espacio de nombres) | `[nombre]`, `-n`, `--name` | — (obligatorio) | Letras, dígitos y `_` separados por puntos: `Contoso.Sales` (`DF0340`) |
| Nombre visible | `--display-name` | El nombre | `Name` de `[Extension]` |
| Id de la extensión (id del paquete) | `--id` | El nombre en minúsculas | Minúsculas y dígitos separados por `.`, `-` o `_`, como mucho 63 caracteres (el esquema sale de él); `dotfoundry.*` es de la plataforma (`DF0341`) |
| Editor | `--publisher` | La primera parte del nombre (`Contoso`) | `Authors` del paquete |
| Versión | `--version` | `1.0.0` | `mayor.menor.revisión` con un cuarto número opcional, sin sufijos (`DF0342`) |
| Descripción | `--description` | «Extensión de DotFoundry.» | `Description` del paquete y primera línea del README |
| Tablas y páginas de ejemplo | `--sample [true\|false]`, `--no-sample` | Sí | Sin ellas, solo `App.cs`: la extensión empieza vacía |
| Proyecto de pruebas | `--tests [true\|false]`, `--no-tests` | Sí | `<Nombre>.Tests` con el [kit de pruebas](extension-testing.md) |
| Carpeta | `-o`, `--output` | `./<Nombre>` | No puede existir con contenido (`DF0343`) |
| Origen de los paquetes de DotFoundry | `--source` | Vacío (nuget.org) | Una carpeta que exista o una dirección http(s) (`DF0345`): escribe un `nuget.config` que la añade |
| Instancia en la que publicar mientras se desarrolla | `--dev-url` | `https://localhost:7501` | Una dirección http(s) (`DF0524`); el destino `local` de `dotfoundry.json` |
| Sandbox en el que publicar | `--dev-environment` | `default/sandbox` | `organización/entorno` (`DF0524`); ver [Publicar en un sandbox](developer-publish.md) |
| — | `--dotfoundry-version` | La de la herramienta | Versión de `DotFoundry.Sdk` y `DotFoundry.Testing` que se referencian |

Lo que viene en la línea de órdenes no se pregunta y, si está mal, es un error (`error DF0342: …`, código de salida 1; 2 si
la opción no existe, `DF0347`). Con `--yes` o la entrada redirigida no pregunta nada: lo que falta toma su valor por
defecto y el nombre es obligatorio (`DF0346`). Una respuesta no válida se vuelve a preguntar. Los textos salen en español
con la cultura de la interfaz en español (`LANG=es_ES.UTF-8`) y en inglés si no.

```bash
dotnet dotfoundry new Contoso.Sales --publisher "Contoso Ltd" --version 1.0.0 --no-sample --source ./nupkgs --yes
cd Contoso.Sales
dotnet build                                                    # también deja el .nupkg en bin/Debug
dotnet test --project Contoso.Sales.Tests                       # con DOTFOUNDRY_TEST_PG, también las de base de datos
dotnet pack -c Release                                          # contoso.sales.1.0.0.nupkg
```

El proyecto se compila con `<DebugType>embedded</DebugType>`: los símbolos van dentro del ensamblado, así que los errores
en un entorno muestran fichero y línea y la extensión se puede depurar. Un paquete sin símbolos se instala con un aviso
(`DF0430`). Para restaurar exactamente lo que ejecuta un entorno, o para grabar lo que hace la extensión en un entorno y reproducirlo
en VS Code, ver [Depurar extensiones](debugging.md).

Para crear la plantilla de `dotnet new` sin el asistente (los mismos datos son sus parámetros: `--id`, `--displayName`,
`--publisher`, `--extensionVersion`, `--description`, `--sample`, `--tests`, `--dotfoundryVersion`):

```bash
dotnet pack templates -c Release -o ./nupkgs                    # la plantilla (DotFoundry.Templates.0.4.0.nupkg)
dotnet new install ./nupkgs/DotFoundry.Templates.0.4.0.nupkg
dotnet new dotfoundry-extension -n Acme.Sales                       # tablas, listas, fichas y su proyecto de pruebas
cd Acme.Sales && dotnet new nugetconfig && dotnet nuget add source ../nupkgs -n local
```

Mientras los paquetes no estén en un feed, la carpeta `./nupkgs` hace de origen en el `nuget.config` del proyecto. El proyecto
`<Nombre>.Tests` usa el [kit de pruebas](extension-testing.md): comprueba el modelo y el paquete sin base de datos y, con el
ejemplo, instala la extensión en un PostgreSQL de prueba para usar sus fichas y listas.

**Comprobar sin instalar.** `dotnet dotfoundry check`, lanzado en la carpeta de la extensión, compila el proyecto y
compila el modelo de la extensión como lo hará la plataforma (las dependencias, las DLL con `[Extension]` de la carpeta de
salida) y lista los errores `DF` con su tipo, sin base de datos ni host; termina con código 1 si hay alguno. Sin argumento
busca el proyecto de la extensión en la carpeta actual: el único `.csproj` que haya o, en una carpeta con varios proyectos
(una solución), el único de ella o de sus subcarpetas que referencia `DotFoundry.Sdk` y no `DotFoundry.Testing`. También
admite una carpeta, un `.csproj` o un `.dll` ya compilado (`dotnet dotfoundry check Contoso.Sales`), `-c Release` para
compilar y comprobar otra configuración (por defecto `Debug`) y `--no-build` para comprobar la última compilación.
`DF0348` indica que no encontró el proyecto, que la compilación falló o que la DLL no es una extensión. Sirve en el
proceso de compilación de la extensión antes de subir el paquete.

**Publicar en un sandbox en un paso.** El proyecto también tiene un `dotfoundry.json` con el sandbox en el que se
publica y las tareas de VS Code para ello: `dotnet dotfoundry publish` lo comprueba, empaqueta, sube e instala (la
primera vez inicia sesión en el navegador), y F5 hace lo mismo y conecta el depurador. Ver
[Publicar en un sandbox desde el editor](developer-publish.md).

El asistente se prueba en `CliTests`: los argumentos, las reglas, las preguntas con respuestas escritas y la extensión creada
de punta a punta con la plantilla del repositorio (`--template`, opción interna para eso).

### Estructura del proyecto

Un proyecto de extensión tiene **un objeto por archivo**, en una **carpeta por tipo de objeto**, y el tipo va en el
nombre del archivo antes de `.cs` (04/12/2026). La plantilla, el asistente y las extensiones de ejemplo lo siguen; la
plataforma no lo comprueba (el compilador solo ve clases), pero una estructura común hace que cualquier extensión se
recorra igual:

```text
Contoso.Sales/
  App.cs                               [assembly: Extension(...)] y otros atributos de ensamblado
  SalesStartup.Startup.cs              IExtensionStartup
  Tables/Customer.Table.cs
  TableExtensions/CustomerLoyalty.TableExt.cs
  Pages/CustomerList.Page.cs
  Pages/CustomerCard.Page.cs
  PageExtensions/CustomerCardLoyalty.PageExt.cs
  Enums/CustomerKind.Enum.cs
  ...
  Translations/Contoso.Sales.es.json
  Icons/loyalty-card.svg
```

| Objeto | Tipo base o atributo | Carpeta | Sufijo del archivo |
| --- | --- | --- | --- |
| Tabla | `TableEntity`, `SetupTable` (también las tablas virtuales y las opciones de un informe o diálogo) | `Tables/` | `.Table.cs` |
| Extensión de tabla | `TableExtension<T>` | `TableExtensions/` | `.TableExt.cs` |
| Página | `ListPage<T>`, `CardPage<T>`, `ListPartPage<T>`, `FactBoxPage<T>`, `ApiPage<T>`, `SetupPage<T>`, `WizardPage<T>`, `WorksheetPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>`, `DiagramPage<T>` | `Pages/` | `.Page.cs` |
| Extensión de página | `PageExtension<T>`, o una clase con `[ExtendsPage]` que añade acciones | `PageExtensions/` | `.PageExt.cs` |
| Enumerado | `enum` de C#, `ExtensibleEnum<T>` | `Enums/` | `.Enum.cs` |
| Extensión de enumerado | `[ExtendsEnum]` | `EnumExtensions/` | `.EnumExt.cs` |
| Role Center | `RoleCenter` | `RoleCenters/` | `.RoleCenter.cs` |
| Widget | `CueWidget<T>`, `ChartWidget<T>`, `ListWidget<T>`, `LinksWidget`, `ValueWidget<T>` | `Widgets/` | `.Widget.cs` |
| Informe | `ReportDefinition`, `ReportDefinition<TOptions>` | `Reports/` | `.Report.cs` |
| Categoría de uso | `UsageCategoryDefinition` | `UsageCategories/` | `.UsageCategory.cs` |
| Consulta | `QueryDefinition<TRow>` | `Queries/` | `.Query.cs` |
| Fila de consulta | `QueryRow` | `Queries/` | `.QueryRow.cs` |
| Conjunto de permisos | `PermissionSetDefinition` | `PermissionSets/` | `.PermissionSet.cs` |
| Evento de integración | `IIntegrationEvent` (un `record`) | `Events/` | `.Event.cs` |
| Suscriptor de eventos | Una clase con métodos `[EventSubscriber]` (eventos de tabla, de acción de página o de integración) | `EventSubscribers/` | `.EventSubscriber.cs` |
| Trabajo | `IJob` | `Jobs/` | `.Job.cs` |
| Instalación y actualización | `ExtensionLifecycle`; una clase de paso de actualización a la que llama | `Lifecycle/` | `.Lifecycle.cs`, `.Upgrade.cs` |
| Interfaz | `interface` (el contrato de un servicio, la interfaz de un enumerado extensible) | `Interfaces/` | `.Interface.cs` |
| Servicio y otro código | La implementación de un servicio o de la interfaz de un enumerado, una clase auxiliar estática | `Services/` | `.Service.cs` |
| Arranque | `IExtensionStartup` | Raíz del proyecto | `.Startup.cs` |
| Traducciones | `{Ensamblado}.{idioma}.json` | `Translations/` | `.es.json`, … |
| Icono | Un archivo SVG (ver [Iconos](#iconos)) | `Icons/` | `.svg` |

El archivo se llama como su clase: `CustomerCard.Page.cs` contiene `CustomerCard`. Reglas que lo acompañan:

- **Las carpetas no cambian el espacio de nombres**: todas las clases se quedan en el espacio de nombres raíz del
  proyecto (`Contoso.Sales`), así que mover un archivo de carpeta nunca rompe otra extensión ni un test que lo use.
- **Un objeto por archivo.** Un tipo que solo existe como parte de la firma de otro objeto (por ejemplo, el `record`
  que devuelve la interfaz de un servicio) va en el archivo de ese objeto; lo que usan otros objetos tiene su propio
  archivo.
- **El nombre dice lo que es**: las listas acaban en `List`, las fichas en `Card`, las partes en `Part`, los FactBoxes
  en `FactBox`, las páginas API en `Api`, los conjuntos de permisos en `Permissions` y los trabajos en `Job`. Una
  extensión de página se llama como la página que extiende más lo que añade (`CustomerCardFleet`).
- `App.cs` se queda en la raíz con `[assembly: Extension]` y cualquier otro atributo de ensamblado.

## Iconos

Todo lo que muestra un icono (una acción, el botón de un informe, un widget y sus enlaces, el nodo de un diagrama, el
paso de un asistente) recibe el icono como **constante**, nunca como texto libre (16/12/2026):

```csharp
[PageAction("Post", Icon = Icon.Send, Promoted = true)]
public void Post(Invoice invoice) { … }

protected override void Build(CueBuilder<Customer> cue) => cue.Count().Icon(Icon.Users);
```

- **Iconos de serie**: `DotFoundry.Pages.Icon` tiene una constante por cada icono de [Lucide](https://lucide.dev/icons/)
  que trae la interfaz (unos 1.700): `Icon.ShoppingCart` es `"shopping-cart"`, `Icon.Building2` es `"building-2"`. El
  editor los autocompleta, e `IconTests` mantiene la clase igual a los iconos de la versión de Blazor Blueprint en uso.
- **Comprobados al compilar**: el analizador del SDK revisa cada valor que se da a un icono (los parámetros y propiedades
  marcados con `[IconName]`). Un nombre que no es un icono de serie ni un icono de la extensión o de una que referencia
  es un error (`DF0480`); un icono válido escrito como texto (`Icon = "check"`) es un aviso (`DF0481`) con una
  corrección que escribe la constante. Al compilar el modelo la plataforma vuelve a comprobarlo (`DF0480`), lo que
  cubre también nombres construidos en tiempo de ejecución.
- En una clase que tiene un miembro propio llamado `Icon`, el nombre resuelve a ese miembro: ahí se escribe
  `Pages.Icon.Check` (o `DotFoundry.Pages.Icon.Check`).

### Iconos de una extensión

Una extensión añade sus propios iconos como archivos SVG en su carpeta `Icons/`, con el nombre en palabras en minúscula
unidas por guiones (`Icons/loyalty-card.svg`). El SDK los embebe en el ensamblado y genera la clase `ExtensionIcons` en
el espacio de nombres raíz del proyecto, con una constante por archivo cuyo valor es `{id de la extensión}:{nombre del archivo}`:

```csharp
[PageAction("Loyalty", Icon = ExtensionIcons.LoyaltyCard)]   // "contoso.sales:loyalty-card"
```

Las constantes son públicas, así que una extensión que depende de esta también puede usarlas (`Contoso.Sales.ExtensionIcons.LoyaltyCard`).

- **Dibujo**: se dibujan como Lucide, sobre un `viewBox` de 24×24 con `stroke="currentColor"` y `fill="none"` en la
  raíz, para que tomen el color del texto y sigan el tema (claro, oscuro, acciones destructivas). Un icono sin colores
  en su raíz recibe `fill="currentColor"`.
- **Saneados al compilar el modelo** (al validar e instalar un paquete y al arrancar): solo se conservan los elementos
  de dibujo `g`, `path`, `circle`, `ellipse`, `line`, `polyline`, `polygon` y `rect`, con sus atributos de geometría y
  presentación (`d`, `points`, `fill`, `stroke`, `stroke-width`, `transform`, `opacity`…); se descartan scripts,
  manejadores de eventos, estilos, enlaces, `use`, imágenes, `foreignObject` y cualquier valor que no sea un número, un
  color o datos de trazado. Un archivo que no es XML, tiene DTD, no es un `<svg>`, pesa más de 64 KB, tiene un nombre
  inválido o se queda sin nada que dibujar es `DF0482`, y el paquete no se instala.
- **Dónde se pueden usar**: en todos los sitios que llevan icono salvo el paso de un asistente, cuyo indicador de pasos
  solo dibuja iconos de serie (`DF0480`).
- El icono de la instancia del Centro de administración (marca) es siempre un icono de serie.

## Propiedades de campo

`[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]` y `[Secret]` (texto cifrado en la base,
fuera de la API, de Excel y del registro de cambios; ver [Campos secretos](data.md#campos-secretos)) se ponen en la propiedad de la
tabla (o de una extensión de tabla). La regla la aplica la plataforma al validar el campo y al guardar desde
cualquier camino, también desde el código de la extensión, así que no hace falta repetirla en `OnValidate`. Tabla de
atributos, mensajes y caminos en [data.md, «Propiedades de campo»](data.md#propiedades-de-campo); muestra en
`Acme.Customers/Tables/Customer.Table.cs` (`No`, `CreditLimit`, `DiscountPct`, `MonthlyOrders`).

## Enumerados extensibles

Un campo con un conjunto de valores que otras extensiones pueden ampliar se declara con `ExtensibleEnum<T>`
(13/11/2026 y 20/11/2026). Es una clase sellada con un campo
`public static readonly` por valor; el nombre del valor es el del campo y el número que se le da, su **ordinal**, que es lo
que se guarda en la base de datos:

```csharp
[Implements<ICustomerStatusPolicy>(Default = typeof(InvoicingAllowed), UnknownValue = typeof(InvoicingBlocked))]
public sealed class CustomerStatus : ExtensibleEnum<CustomerStatus>
{
    [Caption("Active"), Style(FieldStyle.Favorable)] public static readonly CustomerStatus Active = Value(0);
    [Caption("On hold"), Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);
    [Caption("Closed"), Style(FieldStyle.Unfavorable), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus Closed = Value(2);
}

[Field("status"), Caption("Status")]
public CustomerStatus Status { get; set; } = CustomerStatus.Active;   // obligatorio; CustomerStatus? si puede faltar
```

Otra extensión le añade valores con una clase estática `[ExtendsEnum]`. Sus valores salen en la
ficha, la lista, los filtros, el kanban y la API de todo entorno donde estén instaladas las dos:

```csharp
[ExtendsEnum<CustomerStatus>]
public static class FleetCustomerStatus
{
    [Caption("Fleet review"), Style(FieldStyle.Ambiguous), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus FleetReview = CustomerStatus.Value(50000);
}
```

- **Cuándo usar cada uno** (20/11/2026): un conjunto cerrado que nadie más debe ampliar, o un `[Flags]`, sigue
  siendo un `enum` de C#; lo que otra extensión pueda querer ampliar es un `ExtensibleEnum`. Todo `ExtensibleEnum` se puede
  ampliar.
- **Valores**: cada valor es una única instancia, así que `==` compara valores (también en LINQ: `c.Status == CustomerStatus.Closed`
  se traduce a SQL por el ordinal). `[Caption]`, `[Style]` y `[Obsoleted]` se ponen en el campo como en un `enum`; un valor
  obsoleto se sigue leyendo y mostrando, pero no se ofrece al elegir.
- **Ordinales**: los elige quien declara el valor. Solo se comprueba que no se repitan (20/11/2026: sin tramos
  por extensión): dos valores con el mismo ordinal o el mismo nombre en un entorno impiden instalar la segunda extensión
  (`DF0171`, `DF0172`). Conviene que cada extensión use números altos y propios (50000, 50001…) para no chocar con otras.
- **Valores desconocidos**: si se desinstala la extensión que añadía un valor, sus filas conservan el ordinal. Se leen como
  un valor desconocido (`IsUnknown`, nombre y caption = el número), se pueden filtrar por el número y se vuelven a guardar
  igual; la ficha lo enseña como una opción más que no se puede volver a elegir.
- **Los valores del entorno en código**: `IEnumValues` (por constructor o como parámetro de una acción, un suscriptor o un
  job) da `All<T>()`, `TryParse<T>(texto, out valor)` por nombre, caption u ordinal y `FromOrdinal<T>(n)`. Lo que no hay que
  hacer es un `switch` sobre los valores: no conoce los que añaden otras extensiones.
- **Comportamiento por valor**: `[Implements<IInterfaz>(Default = …, UnknownValue = …)]` en la clase y
  `[Implementation<Clase>]` en cada valor que no use la `Default`. `IEnumImplementations.Get<IInterfaz>(valor)`
  crea la implementación del valor resolviendo su constructor con los servicios de la extensión y de la plataforma; un
  valor desconocido usa `UnknownValue` y, sin ella, da un error que lo explica. Un valor sin implementación ni `Default` es
  `DF0174`. Muestra: `SalesInvoiceEvents` en Acme pregunta a la política del estado del cliente si se le puede facturar,
  y Fabrikam bloquea las facturas de los clientes en «Fleet review» con la suya.
- **Filtros y direcciones**: un valor se escribe por su nombre (`?Status=FleetReview`), su caption o su ordinal, con la
  sintaxis de filtros de siempre (`Active|FleetReview`, `<>Closed`).
- **API**: el campo es un `EnumType` de OData con los valores del entorno, por nombre; un ordinal desconocido viaja como su
  número y no se puede escribir.
- **Errores**: la clase no es sellada, no deriva de `ExtensibleEnum` de sí misma o un valor no es `public static readonly`
  (`DF0170`); `[ExtendsEnum]` en una clase que no es estática, sobre un `enum` de C# o sobre un enumerado que no está
  instalado (`DF0173`); una página que nombra un valor que no declara ninguna extensión instalada (`DF0175`). El analizador
  avisa de `DF0170` y `DF0173` mientras se escribe.

Detalle de cómo se guarda en [data.md, «Enumerados»](data.md#enumerados); recorrido `tests/e2e/enums.mjs`.

## Acceso a datos: ganchos y consultas

El código de una extensión lee y escribe con `IDataContext` (acciones, suscriptores, jobs, instalación y ganchos de tabla),
siempre dentro de la transacción de la acción (15/10/2026, puntos 10 y 16 del plan SaaS):

- **Consultas LINQ** con `Query<T>()`. Ven los cambios pendientes: antes de ejecutar una consulta, lo añadido, cambiado o
  borrado y aún sin escribir se guarda dentro de la misma transacción, así que no hace falta `SaveChangesAsync` entre un cambio y la consulta que lo cuenta. `SaveChangesAsync`
  solo sirve ya para conocer un id autoincremental antes de seguir.
- **Lectura por clave**: `await data.GetAsync<Plan>("BUSINESS")` (los valores en el orden de los campos
  `[Key]`, sin la empresa; un enumerado puede ir como texto) devuelve la fila rastreada con sus extensiones de tabla, o
  lanza el error de siempre: «The Plan does not exist. Identification fields and values: Code='BUSINESS'».
  `FindAsync<T>(…)` hace lo mismo y devuelve null. Las dos miran antes lo que ya rastrea la unidad de trabajo, también lo
  añadido y aún sin escribir.
- **Ganchos de tabla con datos**: `OnInsertAsync`, `OnModifyAsync`, `OnDeleteAsync` y `OnValidateAsync(campo, …)` reciben el
  `IDataContext` de la misma transacción. Por defecto llaman al gancho sin
  datos (`OnInsert`…), así que una tabla sobrescribe uno u otro. La regla que mira otra tabla vive así en su tabla y no en
  un suscriptor (los suscriptores siguen para lo que necesita un servicio inyectado o para reaccionar desde otra extensión):

```csharp
public override async Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
{
    if (fieldName == nameof(ServiceCode) && await data.FindAsync<Service>(ServiceCode) is { } service)
    {
        EndTime = StartTime.AddMinutes(service.DurationMinutes);
        Price = service.Price * Attendees;
    }
}
```

- **Comprobar un campo** con `TestField`, desde un gancho o sobre cualquier fila (`invoice.TestField(invoice.Status, …)`). Tiene dos formas:
  - `TestField(Name)` falla si el campo tiene el valor por defecto de su tipo: null, un texto vacío o en blanco, `0`,
    `false`, la fecha u hora por defecto, `Guid.Empty` o un valor de enumerado con ordinal 0. Mensaje: "Name debe tener un valor."
  - `TestField(Status, DocumentStatus.Open)` falla si el campo tiene cualquier otro valor (el texto se compara exacto y un
    texto null equivale a `""`). Mensaje: "Status debe ser igual a 'Open'. El valor actual es 'Released'."

  Las dos lanzan `FieldValidationException` para ese campo, así que la ficha muestra el error a su lado. El nombre del
  campo se toma de la expresión y el mensaje muestra su caption en el idioma del usuario. No pases el nombre tú:
  `TestField(Code, nameof(Code))` es el error de analizador `DF0135`, porque en un campo de texto el segundo argumento es el
  valor que debe tener.

```csharp
public override void OnInsert()
{
    TestField(CustomerNo);
    TestField(Status, DocumentStatus.Open);
}
```

- **Valor anterior** (19/10/2026): `await data.OriginalAsync(this)` en `OnModifyAsync`/`OnDeleteAsync`
  (o `data.OriginalAsync(fila)` en un suscriptor de antes o después de escribir) da una copia sin rastrear de la fila tal
  como estaba guardada al empezar el guardado; null en una fila nueva. Sirve para el historial de cambios o para comparar
  un estado. La ficha, la lista y la API escriben la fila entera, así que `TableService` lee antes sus valores guardados
  (una consulta más por guardado). Una extensión de tabla pide el suyo con su fila: `data.OriginalAsync(fila.Extension<X>())`.

```csharp
[EventSubscriber<ApprovalDocumentValue>(TableEvent.OnAfterModify)]
public async Task Log(ApprovalDocumentValue value, IDataContext data)
{
    if (await data.OriginalAsync(value) is { } before && before.Value != value.Value)
        data.Add(new ApprovalValueChange { ApprovalNo = value.ApprovalNo, OldValue = before.Value, NewValue = value.Value });
}
```

Límites: los ganchos de guardado corren dentro del propio guardado, así que sus consultas ven la base y no las filas de ese
mismo lote (`GetAsync`/`FindAsync` sí las encuentran, porque miran primero lo rastreado). `OnValidateAsync` corre desde la
ficha o la lista en una transacción corta: lo que cambie en otras tablas se confirma con ella, la fila validada se guarda
después como siempre. `EntityTools.Validate` (sin datos) falla con un error claro si el gancho intenta consultar.


### Bloqueos y confirmar a mitad

```csharp
// Bloquea solo las filas que devuelve esta consulta hasta el final de la transacción.
var setup = await data.Query<SalesSetup>().ForUpdate().SingleAsync();
setup.LastEntryNo++;

// Desde aquí, toda lectura de la tabla en esta transacción bloquea (Query, FindAsync, GetAsync).
data.LockTable<LedgerEntry>();
var last = await data.Query<LedgerEntry>().OrderByDescending(e => e.EntryNo).FirstOrDefaultAsync();

// Sin esperar: error al momento si otra sesión la tiene, o saltar las bloqueadas (para repartir una cola).
var next = await data.Query<Task>().Where(t => t.Status == TaskStatus.Ready).ForUpdate(LockWait.SkipLocked).FirstOrDefaultAsync();

// En un proceso largo: lo hecho queda aunque lo siguiente falle.
if (++batch % 500 == 0) await data.CommitAsync(cancellationToken);
```

- `ForUpdate(LockWait.Wait | NoWait | SkipLocked)` añade `FOR UPDATE OF` la tabla de la consulta (no las de un `LEFT JOIN`).
  PostgreSQL no bloquea agregados: `ForUpdate()` seguido de `Count`, `Sum`, `Any`, `GroupBy`, `Distinct`… es un error claro
  al ejecutar y un aviso del analizador (`DF0193`). Se leen las filas con `ForUpdate` y se cuentan después.
- `LockTable<T>()` hace que toda lectura de la tabla bloquee hasta el próximo `CommitAsync` o el final de la transacción.
  `FindAsync`/`GetAsync` releen bloqueada la copia que ya rastreaba la unidad de trabajo si no tiene cambios.
- Cada transacción espera como mucho `DotFoundry:Data:LockTimeout` (10 s) a que otra suelte una fila. Si se agota, o hay
  un interbloqueo, el usuario ve «We can't save your changes right now, because a record in table '…' is being updated in
  a transaction done by another session.» y la transacción se revierte.
- `CommitAsync` guarda lo pendiente, confirma y abre otra transacción en el mismo contexto: las filas rastreadas siguen
  rastreadas y los bloqueos se sueltan. Vale en acciones, jobs, suscriptores de eventos de integración y pasos de
  instalación. Se niega con `PlatformException` dentro de un guardado (los ganchos `OnInsert`… y los suscriptores de eventos
  de tabla; el analizador avisa con `DF0192`), de una validación de campo y de la transacción compartida de una inserción
  profunda o un grupo atómico de `$batch` de la API.
- Si una acción falla después de un `CommitAsync`, lo confirmado queda y solo se revierte el resto; la página se recarga
  para no enseñar datos viejos. Un proceso que confirma por lotes tiene que poder reanudarse: un job que falla y se repite
  vuelve a hacer lo que ya confirmó.

## Configuración y series numéricas

15/10/2026 (puntos 14 y 8 del plan SaaS): tablas de configuración y series de números.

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

## Archivos: adjuntos y campos `[Media]`

15/10/2026 (punto 9 del plan SaaS). Los archivos de un entorno van a su almacenamiento (por defecto su propia base de datos; una carpeta, un servicio
compatible con S3 o un almacén que añada una extensión si el personal de la plataforma lo elige: [Almacenamiento de ficheros](file-storage.md)), nunca a la fila, y viajan
con él al copiarlo a un sandbox. Para añadir un almacén propio (una unidad en la nube, un servidor FTP), deriva de
`FileStoreHandler<TSettings>`: ver [Escribir un almacén](file-storage.md#escribir-un-almacén).

- **Adjuntos de un registro**: `card.Attachments()` o `list.Attachments()` añade el
  FactBox *Attachments* con los archivos del registro (en la lista, de la fila seleccionada): subir varios, descargar y
  borrar. Leerlos exige poder leer la tabla; adjuntar y borrar, modificarla. Borrar el registro borra sus adjuntos en la
  misma transacción.
- **Campo de archivo**: un `Guid?` con `[Media]` guarda el id de un archivo del almacenamiento.
  La ficha lo edita con `FieldControl.File` (por defecto) o `Image`, que suben el archivo y ponen su id; la lista y los
  FactBoxes enseñan la miniatura o el enlace de descarga. Un archivo que ya no referencia ninguna fila lo borra la
  limpieza diaria (pasadas 24 h). `[Media]` en otro tipo, o junto con `[Key]`, `[Computed]`, `[FlowFilterField]` o
  `[TableRelation]`, es `DF0085`.

```csharp
[Table("agent")]
public class Agent : TableEntity
{
    [Key, MaxLength(20), Field("code")] public string Code { get; set; } = "";
    [Media, Field("photo"), Caption("Photo")] public Guid? Photo { get; set; }
}

// En la ficha: g.Field(a => a.Photo).Control(FieldControl.Image);   y   card.Attachments();
```

### Vista previa de PDF e imágenes

Desde el 13/11/2026 un PDF o una imagen se ven sin descargarlos, con un solo visor
(`Shared/FilePreview`): el PDF en el visor del propio navegador, dentro de un `iframe` (la excepción aprobada a «solo
Blueprint»), y la imagen con `BbImage`; el resto ofrece descargarlo. Va en tres sitios:

```csharp
card.Group("Document", g => g.Field(d => d.DocumentFile).Control(FieldControl.Preview)); // en la ficha: el visor y, debajo, quitar o subir otro
list.Preview(d => d.DocumentFile);                                                        // FactBox «Preview» que sigue a la fila
list.Preview();                                                                           // sin campo: el primer adjunto de la fila
```

- `FieldControl.Preview` y `Preview(campo)` solo valen en un campo `[Media]` (`DF0322`). En una celda de lista el control
  `Preview` es el enlace de descarga, como `File`. Con `ReadOnly()` la ficha solo enseña el visor, con su nombre y los
  botones de abrir en otra pestaña y descargar.
- En el FactBox *Attachments*, pulsar el nombre de un archivo abre el visor en un `BbSheet` ancho, con *Previous* y *Next*
  para recorrer los adjuntos.
- El visor pide `/files/{id}?inline=1`, con los mismos permisos que la descarga. Solo PDF e imágenes de mapa de bits
  (PNG, JPEG, GIF, WebP, BMP, AVIF; `FilePreviews.CanPreview`) se sirven con `Content-Disposition: inline`; SVG, HTML y el
  resto se descargan siempre, para no ejecutar en nuestro dominio el contenido de un archivo subido. Ver
  [seguridad](security.md#vista-previa-de-archivos).

Desde código (una acción, un suscriptor, un job), `IFileStorage` por inyección (`DotFoundry.Files`): `AttachAsync(registro,
nombre, tipo, contenido)`, `AttachmentsAsync(registro)`, `SaveAsync(nombre, tipo, contenido, typeof(Tabla), "Campo")` para
un campo `[Media]`, `OpenReadAsync(id)`, `DeleteAsync(id)` y `DownloadUrl(id)` (`/files/{id}`). Dentro de esa ejecución, la
fila del archivo forma parte de su transacción: si la acción falla, el archivo no queda registrado (y la limpieza borra su
contenido). Un suscriptor de `OnAfterInsert` o `OnAfterModify` va en la transacción de quien guarda (la ficha, la lista o
una petición de la API): puede guardar un archivo y apuntarlo en la fila, y si falla no queda ni la fila ni el archivo.

```csharp
[PageAction("Attach summary", Icon = Icon.Paperclip, Permission = "Modify")]
public async Task AttachSummary(Ticket ticket, IFileStorage files)
{
    var text = $"Ticket {ticket.No}: {ticket.Subject}";
    await files.AttachAsync(ticket, $"{ticket.No}-summary.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)));
}
```

## Registro de cambios

20/11/2026 (punto 3.6 del repaso). Un registro de cambios **siempre activo**: toda tabla de
PostgreSQL de toda extensión deja constancia de lo que cambia, sin configurar nada (13/11/2026). Cada cambio
confirmado deja entradas en la tabla de sistema `dotfoundry.change_log_entry` del entorno:

| Cambio | Entradas |
|---|---|
| Insertar | Una por fila, sin valores (los tiene la propia fila). |
| Modificar | Una por campo que cambió, con el valor anterior y el nuevo. |
| Borrar | Una por fila, con la foto de todos sus campos en `snapshot` (`jsonb`). |

Cada entrada lleva cuándo, quién (`user_id`, `user_code`), el origen (`User`, `API client` o `System`, de los claims de
la sesión), la empresa (vacía en una tabla compartida), la tabla (`esquema.tabla`), la `SystemId` de la fila, su clave en
texto (`No=C0001`) y un `transaction_id` común a todo un guardado. Los valores van como texto invariante: fechas ISO
8601 en UTC, punto decimal, el nombre del miembro de un enumerado. Un campo que alguna página pinta con
`FieldControl.Password` se apunta como `***`: queda que cambió, nunca el valor. Un campo de una extensión de tabla es un
cambio de la fila extendida, con el esquema de la extensión delante (`fabrikam_vehicles.rating`).

**No afecta al guardado.** El interceptor compara en memoria los valores originales y los actuales (sin consultas), guarda
las entradas en el contexto y solo las entrega al confirmarse la transacción; una transacción revertida o un guardado
que falla no deja nada. Una cola en memoria del proceso las escribe cada segundo con `COPY` binario, en otra conexión y
otra transacción: si la base no responde, se reintenta, y lo que no se puede escribir (cola llena tras esperar un
segundo, o cinco intentos fallidos) va entero al log de la aplicación en vez de perderse en silencio. Por eso una entrada
aparece alrededor de un segundo después del guardado. Al parar el host con normalidad se escribe lo pendiente; si el
proceso muere de golpe (sin memoria, `kill -9`, el servidor se apaga), se pierde lo que aún estaba en la cola, como mucho
el último segundo de cambios ya confirmados. El registro es un historial para consultar, no una garantía contable.

**Excluir algo.** `[NoChangeLog]` en la tabla o en un campo. Es para lo que cambia a cada momento o no tiene interés:
telemetría, colas, el «último número usado» de una serie. Las tablas del sistema que son así (`api_change`, `stored_file`,
la bandeja de informes, paquetes, personalización, disposición de diagramas…) ya lo llevan. Las columnas de sistema
(`system_*`) nunca se registran. En una tabla virtual, un campo calculado o un FlowFilter no hace nada y es `DF0281`.

```csharp
[Table("sensor_reading"), NoChangeLog]          // la tabla entera fuera
public class SensorReading : TableEntity { … }

[NoChangeLog, Field("last_seen")]               // solo este campo fuera
public DateTimeOffset LastSeen { get; set; }
```

**Verlo.** La página *Change Log Entries* (Ctrl+K, administración) lista todo el entorno, lo más nuevo primero, con
«Open record» y «Deleted record» (los valores que tenía al borrarse). `card.ChangeLog()` o `list.ChangeLog()` añade a
una página el FactBox *Change Log* con los últimos cambios de la fila y un enlace a la lista filtrada por ella; solo en
listas y fichas cuya tabla tiene registro (si no, `DF0280`). Desde código, `IChangeLog` se recibe por inyección:

```csharp
public async Task Audit(Customer customer, ActionContext<Customer> context, IChangeLog changeLog)
{
    var history = await changeLog.HistoryAsync(customer, take: 20);   // lo más reciente primero
    context.Show("History", string.Join("\n", history.Select(h => $"{h.ChangedAt:g} {h.FieldCaption}: {h.OldValue} → {h.NewValue}")));
}
```

`FlushAsync` escribe ya lo pendiente (para una prueba o un informe que lo necesite al momento).

**Retención y permisos.** *Change Log Setup* guarda cuántos días se conservan las entradas (365 por defecto; 0, para
siempre); un job diario borra por lotes lo más antiguo y la acción «Delete old entries» lo hace al momento. Las entradas
no se pueden insertar, cambiar ni borrar desde la aplicación. `CHANGELOG-VIEW` da la lista y el FactBox; `CHANGELOG-ADMIN`,
además, la configuración.

**Límites.** Lo que no pasa por EF Core no se registra: `ExecuteUpdate`/`ExecuteDelete` y SQL directo (lo mismo que los
ganchos `OnModify`/`OnDelete`). Tampoco las tablas virtuales (los cambios de seguridad tendrán su propio registro) ni las lecturas
(el registro de accesos es otro desarrollo). La clave de la entrada es un `Guid` v7 (`entry_id`) y no un número correlativo: así no
hace falta una secuencia compartida y el orden por clave es el de captura.

## Páginas API (OData v4)

15/10/2026 (punto 4 del plan SaaS). Una clase
`ApiPage<T>` con `[ApiPage]` publica una tabla por OData v4 para integraciones (BI, Power Automate, otro ERP). Solo sale
lo que declara `Build`, con el nombre que se le da; nada de exponer una tabla entera por defecto. Este apartado trata de
publicarla; para llamarla desde una integración (token, leer, escribir, acciones, `$batch`, webhooks, errores), ver
[Llamar a las páginas API](api.md).

```csharp
[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "account", EntitySetName = "accounts")]
public class AccountApi : ApiPage<Account>
{
    protected override void Build(ApiBuilder<Account> api)
    {
        api.Field(a => a.No).Name("number");       // por defecto, el nombre de la propiedad en camelCase
        api.Field(a => a.Name).Name("displayName");
        api.Field(a => a.Type);                    // enumerado: viaja por el nombre del miembro
        api.Field(a => a.OpenPipeline);            // calculado: solo lectura
        api.Field<AccountSupport, SupportTier>(s => s.SupportTier);   // campo de una extensión de tabla
        api.Part<ContactApi>("contacts").Link<Contact>(c => c.AccountNo, a => a.No);
    }

    [PageAction("Mark as won", Permission = "Modify"), ServiceEnabled]
    public Task MarkWon(Account account, ActionContext<Account> context) => ...;
}
```

- **Dirección**: `/{tenant}/{entorno}/api/{publisher}/{group}/{version}/companies({id})/{entitySetName}`. `tenant` es el
  código del cliente del entorno y `entorno` su nombre (`/default/production/api/northwind/crm/v1.0/...` en desarrollo);
  `companies` lista las empresas del entorno con su `id`. `Version` por defecto `v1.0` (o `vX.Y`, `beta`).
- **Clave**: siempre `id`, la `SystemId` de la fila: `accounts(01a1...)`. Va la primera y es de solo lectura.
- **Lectura**: `$filter` (comparaciones, `and`/`or`/`not`, `null`, `contains`, `startswith`, `endswith`, `in`; los textos sin
  distinguir mayúsculas, como la lista), `$orderby`, `$select`, `$expand` de las partes (sin opciones dentro), `$top`,
  `$skip` y `$count=true`. Cada respuesta trae como mucho `PageSize` filas (100 por defecto) y `@odata.nextLink` para
  seguir. Sin `$orderby` ni `$skip`, la lectura va en el orden de `id` y el enlace sigue con `$skiptoken=<último id>`
  (03/12/2026): leer la página 500 cuesta lo mismo que la primera y no se saltan ni repiten filas si otras se insertan
  mientras tanto. Con `$orderby` o `$skip`, el enlace usa `$skip`. Cada cliente tiene un límite de peticiones por minuto
  (`DotFoundry:Api:RequestsPerMinute`, 600): al pasarlo, 429 con `Retry-After` (`DF0387`). `$metadata` da el CSDL (espacio de nombres `DotFoundry`) y la raíz de la ruta, el documento de servicio.
- **Escritura**: `POST` en el conjunto (o en la navegación de una fila, `accounts({id})/contacts`, que rellena los enlaces),
  `PATCH` y `DELETE` sobre `conjunto({id})` con `If-Match` (el `@odata.etag` que devolvió la lectura, o `*`): sin él, 428;
  si la fila cambió, 412. Cada propiedad se valida como en la ficha (`OnValidate`, los suscriptores `OnAfterValidate`), en
  el orden de la página y en la misma transacción que el guardado, así que lo que una validación escribe en otras tablas
  solo se queda si la fila se guarda; después corren los ganchos y la serie numérica igual que al guardar desde la UI. Un
  `DELETE` solo borra la fila si al borrarla aún tiene la versión de `If-Match`. Una propiedad
  desconocida o de solo lectura es un error 400 con la propiedad en `target`. `InsertAllowed`, `ModifyAllowed` y
  `DeleteAllowed = false` responden 405. Un `PATCH` que cambia un campo de la clave [renombra](#renombrar-registros) la
  fila después de guardar lo demás, en la misma transacción; en una tabla que no se renombra es un error 400.
- **Inserción profunda** (19/10/2026): el `POST` de una fila puede traer las filas de sus partes como arrays con el nombre
  de la parte (`{"displayName": "…", "contacts": [{…}, {…}]}`). Todo va en una transacción: la fila primero (con su serie
  o autoincremental ya puestos), después cada parte con los enlaces rellenos, también partes de partes; si una falla, no
  queda nada. La validación de cada propiedad ve lo que ya se escribió en ella. La parte necesita `InsertAllowed`. La
  respuesta (201) trae la fila con las partes insertadas. `TableService.InTransactionAsync` es lo que la sostiene.
- **Acciones**: un método `[PageAction]` con `[ServiceEnabled]` que actúa sobre una fila se publica como acción enlazada:
  `POST .../opportunities({id})/DotFoundry.markWon` (204). Corre como en la página: permiso, `Enabled`, transacción.
  Sus opciones ([Acciones que piden datos](#acciones-que-piden-datos)) son sus parámetros, en camelCase y opcionales:
  `POST .../DotFoundry.markLost` con `{"closedOn": "2026-10-01"}`; cada uno se valida como en el diálogo, dentro de la
  transacción de la acción, y los que no llegan quedan con su valor por defecto. Un parámetro que la acción no tiene es un 400. Una acción que llama a
  `context.Hyperlink(url)` responde 200 con `{"value": "url"}` en vez de 204 (así devuelve el enlace de una
  [página incrustada](#páginas-incrustadas)).
- **Permisos**: el token es de un cliente M2M (`client_credentials`, [seguridad](security.md)); sus roles deciden. Hace
  falta poder ejecutar la página API (`Execute` en el conjunto de permisos) y los permisos de tabla de cada operación;
  si no, 403 con `{"error":{"code":"Forbidden",...}}`.
- Errores del compilador: `DF0086` (nombres, versión, conjuntos repetidos en una ruta, partes y acciones inválidas).
- **`lastModifiedDateTime`** (13/11/2026): toda entidad la lleva, de solo lectura y al final, con el
  `SystemModifiedAt` de la fila; sirve para leer solo lo cambiado (`$filter=lastModifiedDateTime gt …`). Si la
  página ya publica `SystemModifiedAt` (con ese nombre o con otro), no se repite. Ningún otro campo puede llamarse así
  (`DF0086`).
- Muestra: `tests/Fixtures/Northwind.Crm/Pages/` (`AccountApi.Page.cs`, `ContactApi.Page.cs`, `OpportunityApi.Page.cs`) (`accounts`, `contacts`, `opportunities` con `markWon` y `markLost`); recorrido
  `tests/e2e/api.mjs`.

```bash
TOKEN=$(curl -s https://host/connect/token -d grant_type=client_credentials -d client_id=... -d client_secret=... -d scope=dotfoundry | jq -r .access_token)
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies"
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies(<id>)/accounts?\$filter=type eq 'Customer'&\$expand=contacts"
```

### Base de datos ocupada y peticiones repetidas

- **Fallos transitorios** (`DF0530`): si la petición encuentra una fila que otra sesión tiene bloqueada más tiempo que el
  límite de espera (`DotFoundry:Data:LockTimeout`, 10 s), un interbloqueo o un fallo de serialización, no se guarda nada y
  la respuesta es 503 `ServiceUnavailable` con `Retry-After: 2`. La misma petición se puede enviar otra vez tal cual.
  Dentro de un `$batch`, la respuesta de la operación lleva `retry-after`.
- **`Idempotency-Key`**: un `POST` (inserción, acción o un `$batch` entero) con la cabecera `Idempotency-Key` (de 1 a 255
  caracteres ASCII imprimibles, única por cliente) se ejecuta una sola vez. Si el cliente no recibió la respuesta (un
  tiempo de espera agotado, una conexión cortada), envía la misma petición con la misma clave y recibe la respuesta
  guardada con `Idempotent-Replayed: true`, sin insertar ni ejecutar nada otra vez. La clave se reserva antes de ejecutar
  la petición:
  - mientras la primera petición se ejecuta, o si se detuvo antes de saber su resultado, otra con la misma clave recibe 409;
  - la misma clave con otro método, dirección o cuerpo recibe 422 (`DF0532`);
  - una clave vacía, demasiado larga o que no es ASCII imprimible recibe 400 (`DF0534`);
  - una petición que falla (cualquier estado desde 400) libera su clave, porque no se guardó nada, y se puede reintentar con ella;
  - una respuesta de más de 1 MB no se guarda: una repetición recibe 409 (`DF0533`) y el resultado se lee con `GET`.

  Las claves y respuestas se guardan `DotFoundry:Api:IdempotencyHours` (24) en `dotfoundry.api_idempotency_key`
  ([datos](data.md)). Las operaciones de dentro de un `$batch` no usan claves propias: las cubre la clave del lote.

### Lotes: `$batch`

13/11/2026 (punto 6.1 del repaso del sistema base). `POST …/api/{publisher}/{group}/{version}/$batch` con el
formato JSON de OData 4.01 (`Content-Type: application/json`; `multipart/mixed` no se admite y responde 415). Cada
operación es una petición de la misma API con `id`, `method` (`GET`, `POST`, `PATCH`, `DELETE`), `url` (relativa a la
ruta, empezando por `/` o absoluta, pero siempre de este entorno), `headers` y `body`:

```json
{
  "requests": [
    { "id": "1", "atomicityGroup": "g1", "method": "POST", "url": "companies(<id>)/accounts",
      "headers": { "Content-Type": "application/json" }, "body": { "displayName": "Contoso" } },
    { "id": "2", "atomicityGroup": "g1", "method": "POST", "url": "$1/contacts",
      "body": { "name": "Ana" } },
    { "id": "3", "dependsOn": ["g1"], "method": "GET", "url": "companies(<id>)/accounts?$top=5" }
  ]
}
```

- **Respuesta**: siempre 200 con `{"responses": [{"id", "status", "headers", "body"}]}`, una por operación y en el mismo
  orden; cada una lleva el estado y el cuerpo que habría dado la petición suelta (también los errores de OData).
- **Grupos atómicos**: las operaciones con el mismo `atomicityGroup` (seguidas) van en una transacción
  (`TableService.InTransactionAsync`): si una falla, no queda nada del grupo y todas sus respuestas son ese error. Con la
  cabecera `Isolation: snapshot` el lote entero es un grupo.
- **Referencias**: `$<id>` al principio de una `url` es la fila que creó esa operación (su `Location`), también dentro del
  grupo. `dependsOn` lista operaciones o grupos anteriores; si alguno falló, la operación no corre y responde 424.
- **Errores fuera de un grupo**: no paran el lote, salvo `Prefer: odata.continue-on-error=false`, que deja de
  procesar en el primero.
- **Límites**: 100 operaciones por lote (400 `BatchTooLarge`); `id` único, sin coincidir con un grupo; un `$batch` dentro
  de otro, una dirección de otro entorno o fuera de la API es un 400 de esa operación. Los permisos y la empresa son los
  de cada operación, igual que suelta.

### Suscripciones a cambios (webhooks)

13/11/2026 (punto 6.1). Un cliente de la API pide que se le avise cuando cambia un
conjunto de una empresa y la plataforma le hace un `POST` con lo que cambió. La dirección es fija por entorno:
`/{tenant}/{entorno}/api/v1.0/subscriptions`.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "https://host/default/production/api/v1.0/subscriptions" \
  -d '{"notificationUrl": "https://erp.example.com/hooks/dotfoundry",
       "resource": "/api/northwind/crm/v1.0/companies(<id>)/accounts",
       "clientState": "un-secreto-del-cliente"}'
```

- **Alta** (`POST`): `notificationUrl`, `resource` y, opcional, `clientState` (vuelve en cada aviso). `resource` es `{publisher}/{group}/{version}/companies({id})/
  {conjunto}`, con o sin `/api/` o la dirección completa delante; solo conjuntos de primer nivel. Antes de guardar, la
  plataforma hace el *handshake*: `POST notificationUrl?validationToken=…` sin cuerpo, y el receptor tiene que responder
  200 con el token tal cual en el cuerpo en 5 segundos; si no, 400 con `target` `notificationUrl`. Responde 201 con la
  suscripción (`subscriptionId`, `expirationDateTime`, `@odata.etag`…) y, **solo esa vez**, `signingSecret`.
- **Firma** (03/12/2026, auditoría S-08): cada aviso lleva `X-DotFoundry-Timestamp` (segundos Unix) y
  `X-DotFoundry-Signature: v1=<hex>`, el HMAC-SHA256 de `{timestamp}.{cuerpo}` con el `signingSecret`. El receptor lo
  recalcula sobre el cuerpo tal cual llega, lo compara en tiempo constante y descarta los avisos de más de cinco minutos.
  El secreto se guarda cifrado y no se vuelve a enseñar: si se pierde, se borra la suscripción y se crea otra.
- **Caducidad y renovación**: dura 3 días. `PATCH subscriptions('id')` con `If-Match` la renueva (repite el *handshake*;
  puede cambiar `notificationUrl` y `clientState`) y reactiva una desactivada. Una caducada se borra sola.
- **Lectura y baja**: `GET subscriptions` lista las del cliente (las de otros no se ven), `GET subscriptions('id')` una, y
  `DELETE subscriptions('id')` con `If-Match` la quita.
- **Aviso**: cada 30 segundos, `POST notificationUrl` con
  `{"value": [{"subscriptionId", "clientState", "expirationDateTime", "resource", "changeType", "lastModifiedDateTime"}]}`,
  un elemento por fila cambiada (`resource` = `…/accounts(<id>)`, `changeType` = `created`, `updated` o `deleted`). Varios
  cambios de una fila se funden en uno (creada y borrada en la ventana: nada). Con más de 1000, llega un solo elemento
  `collection` con el conjunto como `resource` y el receptor relee con `lastModifiedDateTime gt …`. El receptor responde
  2xx en 10 segundos; si no, se reintenta con espera creciente (30 s, 1 min, 2 min… hasta 1 h) y, tras 36 horas fallando,
  la suscripción se desactiva (se ve en la página *API subscriptions*; un `PATCH` la reactiva).
- **Qué cuenta como cambio**: todo lo que se guarda en la tabla, desde la UI, la API, un job o código de extensión, en la
  misma transacción (un cambio revertido no se avisa). Un cambio en una extensión de tabla es un cambio de la fila base.
  Los avisos de una tabla por empresa son solo los de la empresa de la suscripción.
- **Quién**: solo clientes M2M (un usuario con cookie recibe 403). Hace falta poder ejecutar la página API y leer su tabla.
  Como mucho 200 suscripciones por cliente y entorno.
- **Dirección del receptor**: `https://` (en desarrollo también `http://`), sin usuario ni contraseña. Por defecto se
  rechazan las direcciones privadas, de *loopback* y de enlace local (también si el nombre resuelve a una al llamar), y
  no se siguen redirecciones: un cliente no puede usar la plataforma para llegar a la red interna. Para un ERP en la misma
  red, `DotFoundry__Api__Webhooks__AllowPrivateNetworks=true` ([despliegue](deployment.md#variables-de-entorno)).
- **No avisar de un conjunto**: `[ApiPage(…, WebhooksAllowed = false)]`; pedir una suscripción a él da 400.
- **Administración**: la página *API subscriptions* (Ctrl+K, categoría Administration) lista las del entorno con su
  estado, intentos y último error, con las vistas *Failing* y *Disabled*; desde ahí solo se pueden borrar, las crea el
  cliente.


## Páginas dinámicas: Visible, Editable y variables por fila

Campos visibles o editables según la fila y variables de página calculadas al leer cada registro
(15/10/2026, puntos 13 y 15). Todo se evalúa en el servidor sobre la fila cargada; no hay JavaScript.

```csharp
public class OpportunityCard : CardPage<Opportunity>, IAfterGetRecord<Opportunity>
{
    [PageVariable, Caption("Open Activities")]
    public int OpenActivities { get; set; }

    public Task OnAfterGetRecordAsync(Opportunity o, RecordContext context)
    {
        OpenActivities = context.Data.Query<Activity>().Count(a => a.OpportunityNo == o.No && !a.Done);
        return Task.CompletedTask;
    }

    public bool IsOpen(Opportunity o) => !o.Closed;

    protected override void Build(CardBuilder<Opportunity> card)
    {
        card.Editable(o => !o.Closed, "This opportunity is closed and can no longer be changed.");
        card.Group("Stage", g =>
        {
            g.Field(o => o.ClosedOn).ReadOnly().Visible((Opportunity o) => o.Closed);
            g.Variable(() => OpenActivities);
        });
    }

    [PageAction("Mark as won", Enabled = nameof(IsOpen))]
    public Task MarkWon(Opportunity o, ActionContext<Opportunity> context) { … }
}
```

- **Visible**: `FieldBuilder.Visible((T r) => …)` en un campo o columna (en una lista la celda queda vacía),
  `GroupBuilder.Visible(r => …)` en un grupo y `PartBuilder.Visible(r => …)` en una subpágina o FactBox (según el registro
  anfitrión). En la ficha se reevalúa cada vez que se guarda un campo.
- **Editable**: `FieldBuilder.Editable((T r) => …)` en un campo o columna, `card.Editable(r => …, mensaje)` para toda la
  ficha (aviso arriba y todos los campos de solo lectura) y `list.Editable(r => …)` para las filas en «Edit list». Las
  reglas miran la fila **guardada**, y `TableService.SaveAsync(página, fila, versión)` las vuelve a comprobar en el
  servidor: el cambio de un campo bloqueado es `FieldValidationException`; el de una fila bloqueada, `PlatformException`
  con el mensaje de la página. Son reglas de la página: para impedir un cambio venga de donde venga, la tabla sigue
  teniendo `OnModify`/`OnValidate`. Una ficha que el usuario no puede guardar (sin permiso Modify sobre la tabla, o un
  origen sin `ModifyAsync`) muestra todos los campos de solo lectura, y lo mismo un campo que el origen rellena e ignora al
  guardar: márcalo con `.ReadOnly()` para que no parezca editable.
- **Acciones**: `[PageAction(Enabled = nameof(M), Visible = nameof(M))]` con `public bool M()` o `public bool M(T record)` en la
  misma clase. Con `bool M()` es un booleano de la página, sin fila, y vale en cualquier acción:
  por ejemplo, un campo de estado de la clase o una consulta. Con `bool M(T record)` se evalúa sobre la fila, que en una
  lista es la única seleccionada; sin fila no restringe, y solo vale en acciones de una fila. Deshabilitada, el botón se apaga;
  oculta, no se pinta. Muestra en `tests/Fixtures/Acme.Customers` (ficha de cliente): «Hidden by a boolean» (`Visible`) y
  «Disabled by a boolean» (`Enabled`), ambas con `bool Off()`; lo cubre `tests/e2e/actions.mjs`.
  `PageActionRunner` las comprueba también al ejecutar (con la fila leída, si la hay). Un `M` mal
  declarado (otro tipo de retorno, otros parámetros, o `M(T)` en una acción de página) es `DF0083`.
- **Variables de página**: propiedades públicas con `[PageVariable]` en la clase de la página, pintadas con
  `list.Variable(() => X)`, `g.Variable(() => X)` o `factBox.Variable(() => X)`. La página implementa
  `IAfterGetRecord<T>` (una llamada por fila; antes de cada fila las variables vuelven a su valor inicial) y, si necesita
  leer otras tablas para todo el tramo, `IAfterGetRecords<T>` (una llamada con todas las filas antes, para no hacer una
  consulta por fila). `RecordContext` da `Data` (de solo lectura: lo que se cambie se revierte), `User`, `Now`, `Today`
  y la cancelación. Se calcula el tramo cargado (una página de la lista, la fila de la ficha o del FactBox), nunca la
  tabla entera; en la ficha, también después de cada guardado. Una variable no está en la base de datos: no se ordena,
  no se filtra ni sale en el panel de filtros (para eso están los campos calculados). Mal declaradas: `DF0084`.
- Lo que no hay: variables declaradas desde una extensión de página.
- **Estado de página y condiciones por método** (03/12/2026): `[PageState]` en una propiedad de la página la conserva entre
  instancias mientras la página está abierta, y `.Visible(nameof(M))` / `.Editable(nameof(M))` usan un `bool M()` o
  `bool M(T)` de la página. Ver [Diálogos y triggers de página](dialogs-triggers.md#estado-de-la-página-y-condiciones-por-método).

### Triggers de página y preguntas al usuario

Una página puede implementar `IOnOpenPage` (filtros al abrir, o negarse), `IOnNewRecord<T>` (valores de una fila nueva),
`IOnQueryClosePage<T>` (quedarse al salir) y poner un botón «…» junto a un campo con `.AssistEdit(nameof(M))`. El código
pregunta a mitad con `context.ConfirmAsync(...)` / `StrMenuAsync(...)` (o la clase estática `Dialog`), antes de escribir
en la base de datos. Muestra en Northwind CRM (*My Opportunities* y la ficha de oportunidad); guía completa en
[Diálogos y triggers de página](dialogs-triggers.md).

## Acciones en las páginas

Una página declara sus acciones como métodos con `[PageAction]`. La barra de acciones (`ActionBar`) las pinta junto a las operaciones del CRUD: las promocionadas
(`Promoted = true`) como botón propio y las demás en un menú desplegable por área (`Area`: `Process` → «Actions»,
`Navigation` → «Navigate», `Reports`, `Related`), con un submenú por `Group`. Todos los
botones de la barra son planos y van en una sola fila; las secciones (`ActionGroup`: Filters, New, selección y Delete,
promocionadas, menús, Back) se separan con una línea, y una sección que se queda vacía (sin permiso de insertar o
borrar, sin acciones permitidas para el usuario, sin nada seleccionado) no se pinta ni deja su separador. A la derecha
van solo iconos: editar la lista, el menú *Excel*, personalizar, recargar y FactBoxes.

```csharp
[Page(UsageCategory.Lists), Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list) { /* columnas */ }

    [PageAction("Block", Icon = Icon.Ban, Promoted = true, Confirm = "Block {count} customer(s)?", Destructive = true)]
    public void Block(IQueryable<Customer> selected)            // la selección de la lista
    {
        foreach (var customer in selected) customer.Blocked = true;   // se guarda al terminar
    }

    [PageAction("Customer statistics", Icon = Icon.ChartBar, Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)      // acción de página
        => context.Message($"{context.Data.Query<Customer>().Count()} customers.");

    [PageAction("Customers (scroll)", Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();
}
```

Un informe de verdad (dataset, petición, PDF y Excel) es un `[Report]` y se pone en el área con `[PageReport]`; ver
[Informes](reports.md).

- **Firma.** Método público de instancia que devuelve `void`, `Task` o `ValueTask`. Sus parámetros, en cualquier orden:
  `ActionContext<TEntity>`, la entidad (`TEntity`), `IQueryable<TEntity>` (las filas seleccionadas), `IDataContext`,
  `ICurrentUser` y `CancellationToken`. Otra cosa es un error de metadatos `DF0011` y el paquete no se instala.
- **Ámbito.** Se deduce de los parámetros o se fija con `Scope`: con la entidad, `Record` (habilitada con la fila de la
  ficha o con exactamente una fila seleccionada en la lista); con `IQueryable`, `Selection` (una o más filas; si el
  usuario eligió «seleccionar todas las que coinciden», la consulta abarca todas las filas que cumplen los filtros,
  aunque no estén cargadas); sin filas, `Page` (siempre habilitada). En una ficha con una fila nueva sin guardar, las
  acciones de fila y de selección están deshabilitadas.
- **Transacción.** Cada ejecución abre su propio `UnitOfWorkScope`: la fila y la selección llegan rastreadas, los cambios
  que se les hagan (y lo que se añada o borre con `context.Data`) se guardan y confirman al terminar el método; si lanza,
  se revierte todo y el mensaje de una `PlatformException` se muestra en la página. La ficha guarda sus cambios
  pendientes antes de ejecutar una acción, y se vuelve a leer después; la lista se recarga.
- **Confirmación y avisos.** `Confirm` pide confirmación antes de ejecutar (`{count}` es el número de filas) y
  `Destructive` la pinta en rojo. `context.Message("…")` muestra una notificación al terminar; `context.Open<TPage>()`
  (o `Open<TPage>(fila)`) navega a otra página (su dirección); atrás vuelve.
- **Permisos.** `Permission = "…"` nombra el permiso que la acción exige. El runtime pregunta a `IPageActionAuthorizer`
  (en `DotFoundry.Runtime.Actions`) antes de mostrar y antes de ejecutar cada acción; mientras no haya sistema de permisos
  está registrado `AllowAllActions`, y el sistema de permisos lo sustituye registrando su propio autorizador. **Sin
  `Permission`** (03/12/2026), una acción de *Process* exige `Modify` sobre la tabla de la página y las de *Navigation*,
  *Reports* y *Related*, `Read`: una acción de *Process* que solo lee lo declara con `Permission = "Read"`.
- **Errores.** Una `PlatformException` (o un error de validación) llega al usuario con su mensaje. Cualquier otra excepción
  del código de la extensión no tumba la página: el aviso dice que algo falló, con un identificador (`DF0381`), y el
  detalle va al registro de la aplicación con ese mismo identificador. Un conflicto de concurrencia es `DF0382` y un error
  de la base que no traduce ninguna regla, `DF0383`.
- **Acciones desde otra clase.** `[ExtendsPage<CustomerList>]` sobre una clase con métodos `[PageAction]` las
  añade a esa página, también desde otra extensión (declarando la dependencia). La
  clase necesita un constructor sin parámetros (`DF0012` si la página no existe).
- **Un archivo.** Un parámetro `ActionFile` (nombre, tipo y contenido) hace que la acción pida el archivo antes de
  ejecutarse: la UI abre un diálogo con su selector y sin archivo no se ejecuta.
  `[PageAction(Accept = ".nupkg", MaxFileSize = 32 * 1024 * 1024)]` limita los tipos y el tamaño (10 MB por defecto).
  Más de un `ActionFile`, un tamaño que no es positivo o `Accept`/`MaxFileSize` en una acción sin archivo es `DF0101`.
- **Abrir otra cosa al terminar.** `context.OpenNew<TPage>(valores)` abre la ficha nueva de una página con campos ya
  puestos (por nombre de propiedad), sin insertar nada hasta que el usuario la completa: «Copy» de un entorno abre el
  entorno nuevo con el origen y el tipo rellenos. `context.OpenFiltered<TPage>(new() { ["Campo"] = "filtro" })` abre una
  lista, un diagrama, un calendario, un kanban o un Gantt con filtros en su dirección
  (el diagrama de un solo flujo: `/flow-designer?FlowCode=STANDARD`). `context.Hyperlink(url)` navega a una dirección entera al terminar
  (el panel `/jobs`, otro entorno `/{cliente}/{entorno}/`, `?company=Main`); una dirección `http(s)` de otro sitio se abre
  en otra pestaña. `context.Show(título, texto)` enseña un diálogo con un texto largo que se puede copiar (un informe, un
  secreto que solo se ve una vez); para un aviso corto, `Message`.
- **Descargar un archivo** (19/10/2026). `context.Download("export.csv", "text/csv", bytes)` entrega el archivo al
  navegador al terminar, sin salir de la página. Uno por acción (varios, en un ZIP). No
  pasa por el almacenamiento: `ActionDownloads` lo tiene en memoria cinco minutos bajo un vale aleatorio, para una sola
  descarga de quien ejecutó la acción (`/{cliente}/{entorno}/downloads/{vale}`). Un archivo que deba quedarse con un
  registro va por `IFileStorage`.

### Acciones que piden datos

Una acción que necesita que el usuario escriba algo antes de ejecutarse (un motivo de rechazo, a quién reasignar, una
fecha) recibe sus **opciones**: una fila de una tabla virtual sin origen
(19/10/2026). No hace falta una tabla «de petición» con su ficha ni un
`TableSource`: la tabla no se guarda en ningún sitio.

```csharp
[Table("reject_options", Type = TableType.Virtual), Caption("Reject")]
public class RejectOptions : TableEntity
{
    [MaxLength(250), Field("reason"), Caption("Reason")] public string Reason { get; set; } = "";
    [Field("notify_requester")] public bool NotifyRequester { get; set; } = true;          // el valor por defecto lo da C#
    [MaxLength(50), Field("delegate_to"), UserCode] public string DelegateTo { get; set; } = "";   // lookup de usuarios
}

[PageAction("Reject", Icon = Icon.X)]
public void Reject(IQueryable<ApprovalStep> selected, RejectOptions options, IDataContext data)
{
    if (options.Reason.Length == 0) throw new PlatformException(T("Give a reason."));
    …
}
```

- **El diálogo.** La UI abre un diálogo con el caption de la acción y un editor por campo (los de sistema y los
  obsoletos no salen), con los mismos controles que la ficha: lookups de `[TableRelation]` y de `[UserCode]`,
  enumerados, fechas, `OnValidate`/`OnValidateAsync` de la clase y los suscriptores `OnAfterValidate`. El botón del
  diálogo ejecuta la acción; si lanza una `PlatformException`, el error sale en el diálogo con lo escrito y el usuario
  corrige y vuelve a intentarlo. Cancelar no ejecuta nada. Con `Confirm` se confirma antes de abrirlo; con un
  `ActionFile`, el archivo se pide antes.
- **Sin diálogo.** Quien ejecuta la acción por código (`PageActionRunner.RunAsync(…, options: …)`) pasa las opciones o,
  sin ellas, la acción las recibe con sus valores por defecto. Lo obligatorio lo comprueba la propia acción.
- **Errores.** Una acción con un parámetro que es una fila de una tabla que no es virtual (salvo la de la página), de
  una extensión de tabla o con dos opciones es `DF0112`.

## Excel desde las listas

Toda lista (`ListPage`, `ListPartPage`; no las públicas ni las incrustadas) tiene a la derecha de la barra un menú *Excel* (icono de hoja de cálculo) con
**Export to Excel** e **Import from Excel**, sin declarar nada (20/11/2026,
segundo PR del plan «Informes, Excel y copiar empresa»). Una página los quita con
`[Page(ExcelExport = false, ExcelImport = false)]`; ponerlos a `true` en una página que no es lista es `DF0257`.

- **Exportar** saca la vista actual: los filtros (del grid, del panel, de la dirección, del enlace de la subpágina y la
  búsqueda), el orden y las columnas visibles, con **todas** las filas que cumplen, no solo las cargadas. Con filas
  marcadas pregunta si exportar solo esas. Las celdas llevan su tipo (números con los decimales del campo, fechas,
  booleanos; los enumerados por su caption) y la cabecera es el caption de la columna en el idioma de quien exporta. Una
  hoja oculta `_dotfoundry` guarda la tabla, la página y el campo de cada columna, así el archivo sirve de plantilla aunque
  cambien los captions o el idioma. Las filas se leen por lotes de 1.000 con `TableService` (los permisos de quien
  exporta). Más de 50.000 filas (`ExcelLimits.MaxExportRows`) no se descargan al momento: el usuario confirma y la
  exportación se encola en la cola `reports` y llega a su *Report Inbox* (`report = "@excel"`).
- **Importar** pide el `.xlsx` (10 MB como mucho) y las opciones: *Add and update* (por defecto; una fila cuya clave ya
  existe se modifica, solo con toda la clave en el archivo) o *Add only*, y *Validate only*. Nunca borra. Las columnas se
  emparejan por la hoja `_dotfoundry`; sin ella, por el caption de la columna en la página, el del campo, la clave o el
  nombre de la propiedad (sin distinguir mayúsculas). Se ignoran las columnas que no casan y las de solo lectura en la
  lista, calculadas, de sistema o autoincrementales. Cada celda se convierte al tipo del campo (`ExcelValues.Convert`: un
  número o una fecha de Excel, o un texto en el idioma de quien importa o invariante; los enumerados por caption o
  nombre, los `[Flags]` separados por comas) y se valida como en la ficha (`EventDispatcher.ValidateAsync`: reglas del
  campo, relaciones, `OnValidate` y suscriptores), y la fila se guarda con `SaveAsync(page, …)`, con los ganchos y los
  `Editable` de la página. Una subpágina pone los valores de su enlace en las filas nuevas.
- **Todo o nada.** La importación va en una transacción con un punto de guardado por fila: si alguna falla no se escribe
  ninguna, y la lista enseña cuántas fallaron con la primera y ofrece descargar el mismo libro con una columna *Error*
  con el mensaje de cada fila. *Validate only* hace lo mismo y deshace al final. Si todo va bien: «N added, M updated».
  Hacen falta los permisos de insertar (y de modificar en *Add and update*); un libro exportado de otra tabla se
  rechaza. Como mucho 10.000 filas por archivo (`ExcelLimits.MaxImportRows`).

Desde código, `IExcelExport` (en el SDK, `DotFoundry.Files`) exporta una tabla con las columnas de su primera lista (o las
que se pidan, por `Key`) y filtros con la sintaxis de filtros:

```csharp
[PageAction("Export open tickets", Area = ActionArea.Process)]
public async Task ExportOpen(ActionContext<Ticket> context, IExcelExport excel)
{
    var file = await excel.ExportAsync<Ticket>(new Dictionary<string, string> { ["Status"] = "Open" });
    context.Download(file.FileName, file.ContentType, file.Content);
}
```

Por dentro: `DotFoundry.Runtime/Excel` (`ExcelListService`, `ExcelValues`, `ExcelLimits`, `IExcelWorkbook`) y el motor
ClosedXML `DotFoundry.Reporting/ExcelListWorkbook`, que registra `AddDotFoundryReporting()`; sin motor, la lista no enseña el
menú. Pruebas en `tests/DotFoundry.Tests/ExcelAndCopyCompanyTests.cs`; recorrido `tests/e2e/excel.mjs`.

## Copiar empresa

La acción **Copy** de *Companies* crea una empresa nueva con todos los datos de otra (ver
[entornos](environments.md#copiar-empresa)). Una tabla por empresa que no debe copiarse (registros, colas, bandejas) lo
declara con `[Table("x", CopyWithCompany = false)]`; en una tabla que no es por empresa es `DF0258`. Tras copiar, en la
misma transacción y con la empresa nueva como actual, se publica el evento de integración `CompanyCopied(Source, Target)`
para que una extensión ajuste lo que haga falta:

```csharp
[EventSubscriber]
public void OnCompanyCopied(CompanyCopied copied, IDataContext data)
{
    foreach (var entry in data.Query<SyncState>()) entry.LastSync = null; // la copia empieza sin sincronizar
}
```

## Consultas declarativas

Para resúmenes que unen y suman varias tablas («ventas por cliente y año») hay consultas declarativas (03/12/2026): una
fila `QueryRow` y una `QueryDefinition<TFila>` con `[Query("nombre")]` que declara `From`, `Join`, columnas `Group`/`Sum`/
`Count`…, campos de filtro, filtros, orden y `Top`. La plataforma la traduce a una sola sentencia SQL y la fila se usa
como una tabla de solo lectura en una `ListPage` (con `DrillDown` a la lista origen), los widgets, una `ApiPage` (solo
`GET`) y el código (`data.Query<TFila>()`). Guía completa en [Consultas](queries.md).

## Correo saliente

Una extensión manda correo encolándolo con `IEmail.EnqueueAsync` (03/12/2026) en la transacción de quien lo pide: si la
acción se revierte, no sale. El buzón lo elige el administrador en la configuración de la extensión con un campo
`[EmailAccountCode]` (`null`: el buzón por defecto); la bandeja envía en segundo plano con reintentos y publica
`OnAfterEmailSent`/`OnAfterEmailFailed`. Guía completa en [Correo saliente](email.md).

## Tablas virtuales y orígenes

Una tabla cuyos datos no están en la base de datos del entorno (los usuarios de Identity, los entornos del plano de
control, los trabajos de Hangfire) se declara **virtual** (así son
*Users*, *Companies* o *Permission sets*), y sus filas las da un **origen**. Así las pantallas de sistema son páginas normales: lista, ficha,
acciones, filtros, vistas, dirección propia y Ctrl+K (15/10/2026).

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
[centro de administración](admin-center.md) llevan `[AdminCenterPage]` y solo se abren en `/admin`.

## Instalar un paquete

Un paquete llega al entorno de dos maneras: subido a mano, como sigue, o descargado de una galería NuGet (nuget.org o un
feed privado) desde **Extension gallery**, que además enseña las versiones y las actualizaciones; ver
[Galerías de extensiones](galleries.md). Lo descargado entra en el paso 2 de este mismo ciclo y, si la validación lo da
por válido, se instala solo.

1. `Ctrl+K` → **Extensions** (página `ExtensionPackageList`, dirección `extensions`) y **Upload**, que pide el `.nupkg`
   (hasta 32 MB).
2. Se guarda en la tabla `dotfoundry.extension_package` del tenant y un job de Hangfire (cola `validation`) lo valida:
   formato del paquete, un ensamblado con `[assembly: Extension]`, id igual al del paquete, referencia a
   `DotFoundry.Sdk`, dependencias instaladas y metadatos que compilan junto a lo ya instalado (`DF0001`…).
   Un paquete no puede usar un id que empiece por `dotfoundry.` ni llevar un ensamblado con un nombre reservado
   (`System.*`, `Microsoft.*`, `DotFoundry.*`, una biblioteca que aporta el host): referencia el paquete NuGet en lugar
   de copiar su DLL (`DF0121`). Los paquetes se suben en un entorno, nunca en el centro de administración (`DF0128`).
   Si las únicas API fuera de la lista blanca están en bibliotecas que trae el paquete, espera en *Needs consent*: el
   personal de la plataforma lee el informe y pulsa **Consent to libraries** para esa versión (`DF0410`, ver
   [seguridad](security.md#bibliotecas-que-trae-el-paquete-consentimiento)).
   La lista se relee sola mientras el paquete se valida; el informe queda en la fila («Reports» → «Validation report»).
   Un paquete compilado contra un `DotFoundry.Sdk` más nuevo que el de la plataforma (usa un atributo, una clase o
   un miembro que aquí no existe) queda *Invalid* con el tipo que falta: hay que actualizar la plataforma antes de
   instalarlo. Cualquier otro fallo inesperado del validador también deja el paquete *Invalid* con el motivo, nunca en
   *Validating*.
   El informe también dice qué versión sustituye y si sus dependencias están (ver
   [Dependencias y versiones](#dependencias-y-versiones)) y qué cambiará en la base al instalar: las tablas, columnas,
   índices y claves que se crearán, avisos de lo que se borra por estar `[Obsoleted(Removed)]` y, como error, un cambio
   destructivo (ver [Plan de esquema](data.md#plan-de-esquema)). Nada se aplica hasta pulsar **Install**.
3. **Install**: se carga en su propio `AssemblyLoadContext` (compartiendo `DotFoundry.Sdk` con el host), se recompila
   el `MetadataModel`, se crean sus esquemas y tablas (solo añadidos; un cambio destructivo lo deja en *Failed* con el
   motivo) y las páginas aparecen en `Ctrl+K` sin reiniciar; quien tiene una página abierta ve un aviso con «Reload» para
   pasar al modelo nuevo (el anterior sigue sirviendo dos minutos a lo que ya estaba en marcha). Solo el personal de la
   plataforma (`Administrator`) sube, valida, instala o desinstala paquetes (`DF0120`), y la validación rechaza el código
   que usa API prohibidas (`DF0121`) o llama a algo que no existe (`DF0122`): ver
   [seguridad](security.md#extensiones-código-de-confianza). En producción, una actualización copia antes la base del
   entorno ([entornos](environments.md#papelera-y-copias)). Una versión nueva de la misma extensión sustituye a la
   instalada; sus datos se conservan y las extensiones que dependen de ella se vuelven a cargar contra la nueva.
4. **Uninstall** quita la extensión del modelo y deja sus tablas con sus datos. Si otra instalada depende de ella, se
   rechaza con el nombre de esa otra; **Uninstall with dependents** (con confirmación) quita las dos, también con sus
   datos intactos. Al arrancar, la plataforma carga los paquetes con estado *Installed*.

## Dependencias y versiones

Dependencias y versiones de una extensión (punto 5.1 del repaso, 13/11/2026; respuestas por defecto del plan):

```csharp
[assembly: Extension("northwind.helpdesk", Name = "Northwind Helpdesk", Dependencies = ["northwind.crm>=1.0"])]
[assembly: AssemblyVersion("1.2.0")]
```

- `ShowMyCode = false` en el mismo atributo oculta el código de la extensión en el feed de símbolos del entorno: quien
  la descarga para construir sobre ella recibe solo su estructura, sin cuerpos de métodos ni símbolos
  ([Depurar extensiones](debugging.md)).
- Cada dependencia es el id de otra extensión y, opcionalmente, `>=` y su versión mínima, de 2 a 4 números (`1.2`,
  `1.2.0` y `1.2.0.0` son la misma). Sin versión vale cualquiera. Una mal escrita, repetida o que se nombra a sí misma es
  `DF0290` (también en el analizador); una que falta o es más antigua que la mínima, `DF0291`; un ciclo, `DF0292`.
- La versión de la extensión es la de su ensamblado (`AssemblyVersion`, la que también usa el ciclo de vida). La del
  paquete (`<Version>` del `.csproj`) tiene que coincidir en los números; puede llevar sufijo preliminar
  (`1.2.0-beta1`), que a igualdad de números es anterior, como en NuGet.
- **No se baja de versión**: un paquete con una versión menor que la instalada es *Invalid*. Para volver atrás se publica
  una versión nueva con el código anterior.
- **La misma versión** se acepta con un aviso (WARN), para reinstalar un paquete rehecho sin cambiar el número; su
  código de upgrade no corre porque la versión no sube.
- Una versión nueva de una extensión de la que dependen otras se valida y se instala junto a ellas: si una necesita una
  versión mínima mayor (`ERR The installed extension '…' needs …`) o deja de compilar con la nueva, el paquete es
  *Invalid*.
- Al arrancar, un paquete cuya dependencia falta o es más antigua que la mínima no se carga (queda *Failed* con el motivo)
  y el resto del entorno arranca igual.

## Metadatos e inspección de página

Metadatos consultables e inspección de página
(punto 5.4 del repaso, 13/11/2026). El modelo del entorno se expone como **tablas de metadatos**: tablas virtuales que se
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
| `permission_information` (`PermissionInformation`) | *Permission Information*, `permission-information` | Cada permiso de esos conjuntos: conjunto, tipo de objeto (tabla, página, informe), objeto, si es indirecto y, en una tabla, leer, insertar, modificar y borrar. |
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

**Inspección de página**: `Ctrl+Alt+F1` o **Inspect page** en el menú de usuario abre un panel lateral (`BbSheet`,
`Shell/PageInspector`) con la página que se está viendo (nombre, tipo, tabla, extensión y versión, quién la extiende y las
extensiones de tabla de su tabla), los filtros aplicados y los campos del registro en curso con su valor (en una lista, la
fila seleccionada si es una sola; los de las extensiones de tabla, con la extensión que los añade; los de sistema al
final). Un enlace abre *Fields* filtrada por esa tabla.

Permisos: son tablas normales para la seguridad. El conjunto del sistema **PAGE INSPECTION** («Page inspection and
metadata», `PageInspectionPermissions`) da leer las tablas de metadatos y abrir sus páginas; `SUPER` lo incluye. Sin permiso de
leer *Page Information* no se ofrece la inspección (ni el atajo ni la entrada del menú).

## Role Centers y widgets (página de inicio)

La página de inicio es el **Role Center** del perfil del usuario. Una extensión declara
widgets y un Role Center que los coloca; cada usuario puede después cambiar su propia disposición (ver
`tests/Fixtures/Acme.Customers/RoleCenters/SalesManagerRoleCenter.RoleCenter.cs` con sus `Widgets/` y `src/DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`).

```csharp
[Caption("Blocked customers")]
public class BlockedCustomersCue : CueWidget<Customer>              // indicador: recuento o suma, abre la lista filtrada
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.Blocked, FilterOperator.IsTrue)               // filtros fijos; van también a la lista que abre
        .Icon(Icon.Ban).Description("Need attention")
        .OpensPage<CustomerList>();                                 // por defecto, la primera lista de la tabla
}

[Caption("Credit limit")]
public class CreditLimitCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue.Sum(c => c.CreditLimit).Format("N0").Icon(Icon.Wallet);
}

[Caption("Customers by kind")]
public class CustomersByKindChart : ChartWidget<Customer>          // gráfico: GroupBy + Count/Sum; Bar, StackedBar, Line, Area, Pie…
{
    protected override void Build(ChartBuilder<Customer> chart) => chart.GroupBy(c => c.Kind).Count().Kind(ChartKind.Donut);
}

[Caption("Latest customers")]
public class LatestCustomersList : ListWidget<Customer>            // lista resumida: columnas, orden y Take; una fila abre su ficha
{
    protected override void Build(ListWidgetBuilder<Customer> list)
    {
        list.Column(c => c.No); list.Column(c => c.Name);
        list.OrderBy(c => c.SystemCreatedAt, descending: true).Take(6);
    }
}

[Caption("Sales")]
public class SalesLinks : LinksWidget                               // enlaces rápidos a páginas (por tipo) o direcciones
{
    protected override void Build(LinksBuilder links) => links
        .Page<CustomerList>("Customers", "table")
        .Page<ExtensionPackageList>("Extensions", "package");
}

[Profile("SALES MANAGER", Caption = "Sales Manager", IsDefault = true), Caption("Sales Manager")]
public class SalesManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<CustomersCue>();                          // sin At, a continuación del anterior (12 columnas)
        roleCenter.Widget<BlockedCustomersCue>();
        roleCenter.Widget<LatestCustomersList>().Size(5, 7);        // ancho en columnas y alto en filas de 40 px
        roleCenter.Widget<CustomersByKindChart>().At(6, 4).Size(4, 7);
    }
}
```

- **Widgets**: cinco tipos, `CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget` y `ValueWidget<T>` (ver
  «Gráficos e indicadores por periodo y widgets de valor»). Se identifican por su
  nombre de tipo, llevan `[Caption]` y entran en el **catálogo** del tenant (`MetadataModel.Widgets`): cualquier usuario
  puede añadir a su inicio un widget de cualquier extensión instalada. Los filtros fijos (`Where`) usan los mismos
  operadores que las listas (`FilterOperator`) o un filtro (`.Where(t => t.DueDate, "<t")`, también con fechas
  relativas, que se recalculan en cada carga), también sobre campos calculados (FlowFields, como `%me` en un
  `Exist`), y los agregados (`Count`, `Sum`, `GroupBy`) se calculan en SQL.
- **Role Center**: `RoleCenter` con `Build`, que coloca widgets en una rejilla de 12 columnas (`At`, `Size`; sin `At`
  se colocan de izquierda a derecha; un widget que taparía a uno colocado antes baja hasta quedar libre). El `[Profile]` sobre la clase crea el perfil en `dotfoundry.profile` la primera vez
  que se ve la extensión (no se sobrescribe después); `IsDefault` lo hace el perfil de los usuarios sin perfil, si
  no había ya uno por defecto. Un entorno nuevo, sin extensiones, ya tiene uno: `ADMINISTRATOR` («Platform
  Administrator», `DotFoundry.Runtime/RoleCenters/SystemRoleCenter.cs`), con información técnica del entorno (extensiones
  instaladas y pendientes, empresas, perfiles y enlaces a las páginas del sistema). Por eso
  instalar después una extensión con `IsDefault` no cambia el inicio de quien no ha elegido perfil.
- **Perfiles**: `dotfoundry.profile` (código, caption, Role Center, por defecto) se administra desde la página
  **Profiles** (`Ctrl+K`, grupo Administration). La ficha del perfil elige su Role Center en un desplegable con los Role
  Centers de las extensiones instaladas (tabla virtual `dotfoundry.role_center_page`, leída del modelo; el valor guardado
  es el nombre completo del tipo de la página, y el desplegable y la lista muestran solo su título). Un perfil cuyo Role
  Center ya no está instalado (se desinstaló su extensión) se borra, junto con la elección de los usuarios, la próxima vez
  que se resuelve una página de inicio; esos usuarios vuelven al perfil por defecto. Cada usuario elige su perfil en el desplegable de la derecha del inicio o
  en «My settings» (`dotfoundry.user_profile`); sin elección, el perfil por defecto. El administrador asigna el perfil de
  cada usuario en la ficha del usuario (página **Users**). Los tres sitios escriben la misma fila: lo que elige un
  usuario es un perfil, y el perfil lleva el Role Center.
- **Permisos**: un widget solo se pinta (y se ofrece en «Add widget») si quien actúa puede leer su tabla (o, uno de
  valor, las de `Reads<T>()`); pulsar un
  widget solo abre páginas que puede ejecutar y los enlaces a páginas sin permiso no aparecen (ver `docs/es/security.md`).
- **Disposición por usuario**: «Edit layout» en el inicio (Dashboard Grid de Blueprint) permite mover, redimensionar,
  quitar y añadir widgets; «Save» la guarda en `dotfoundry.role_center_layout` para ese usuario y ese Role Center y
  «Restore default» vuelve a la declarada. Un widget guardado cuya extensión se desinstale se omite al pintar.
- **Navegación**: un indicador navega a su lista con los filtros puestos en la dirección (el usuario los ve
  en las columnas y puede quitarlos); un tramo del gráfico añade el filtro de su grupo; una fila de la lista resumida
  abre su ficha; `OpensUrl` sirve para lo que no es una página declarativa (el panel `/jobs`, una web externa).
- **Errores de metadatos**: un widget sobre una tabla que no está instalada o que falla al construirse es `DF0015`;
  un Role Center que coloca un widget desconocido o repetido, `DF0016`.

### Gráficos e indicadores por periodo y widgets de valor

Desde el 13/11/2026 un gráfico agrupa por periodos de una fecha, con series, y un indicador se acota al periodo actual y
se compara con otro. Los cortes se hacen en la **zona horaria del usuario** (ver «Zona horaria» abajo).

```csharp
[Caption("Decisions by month")]
public class DecisionsByMonth : ChartWidget<Decision>
{
    protected override void Build(ChartBuilder<Decision> chart) => chart
        .GroupBy(d => d.DecidedAt, DatePeriod.Month)    // Day, Week (empieza el lunes), Month, Quarter o Year
        .Periods(12)                                    // los últimos 12 hasta el actual (por defecto 12, máximo 60)
        .Series(d => d.Result)                          // una serie por valor; a partir de 8, el resto en «Other»
        .Kind(ChartKind.StackedBar);                    // Bar, HorizontalBar, StackedBar, Line, Area, Pie, Donut
}

[Caption("Approved this month")]
public class ApprovedThisMonth : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Where(d => d.Result, "Approved")
        .Period(d => d.DecidedAt, DatePeriod.Month)     // solo las filas de este mes
        .Compare(Comparison.PreviousPeriod, Better.Higher);  // variación frente al mes pasado, verde si sube
}

[Caption("Approval rate")]
public class ApprovalRate : CueWidget<Decision>
{
    protected override void Build(CueBuilder<Decision> cue) => cue
        .Rate(r => r.Where(d => d.Result, "Approved"))  // las que además cumplen esto entre todas, como porcentaje (P1)
        .Period(d => d.DecidedAt, DatePeriod.Month);
}

[Caption("Average approval time")]
public sealed class AverageApprovalTime : ValueWidget<TimeSpan>
{
    protected override Task<TimeSpan> ComputeAsync(IDataContext data, WidgetPeriod period, CancellationToken ct)
    {
        var steps = data.Query<ApprovalStep>().Where(s => s.DecidedAt >= period.Start && s.DecidedAt < period.End).ToList();
        return Task.FromResult(steps.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)steps.Average(s => (s.DecidedAt - s.CreatedAt).Ticks)));
    }

    protected override void Build(ValueWidgetBuilder value) => value
        .Period(DatePeriod.Month).Compare(Comparison.PreviousPeriod, Better.Lower)
        .Reads<ApprovalStep>();                         // solo lo ve quien puede leer esa tabla
}
```

- **Por periodo**: `GroupBy(campo, DatePeriod.X)` sobre un `DateOnly`, `DateTime` o `DateTimeOffset` (`DF0323` si no).
  El periodo de cada fila es un `CASE` sobre las fronteras ya calculadas (`DatePeriods`, en `DotFoundry.Data/Querying`), así
  que se agrupa en SQL y el corte es exacto en la zona del usuario; los periodos sin filas salen con 0 para que la línea
  no tenga huecos. Pulsar un periodo abre la lista con ese tramo (`?DecidedAt=2026-10-01..2026-10-31`) y, con series,
  también con la serie pulsada.
- **Series**: `Series(campo)` añade una segunda agrupación, en cualquier gráfico salvo tarta y anillo (`DF0324`). Las
  series se ordenan por su peso y se pintan con los colores del tema (`--chart-1`…`--chart-5`).
- **Indicador por periodo**: `Period(fecha, DatePeriod.X)` cuenta o suma solo el periodo actual (y abre la lista con él);
  `Compare(Comparison.PreviousPeriod | SamePeriodLastYear, Better.Higher | Lower)` pone la variación en una insignia
  verde o roja; sin `Period` es `DF0324`. `Rate(r => r.Where(…))` divide lo que cumple además esos filtros entre el total
  (sin filas, «—»).
- **Widget de valor** (`ValueWidget<T>`, `WidgetKind.Value`): la cifra la calcula la extensión en C#, con el tipo
  declarado y comprobado por el compilador de C#, como un `computed` de Vue: `int`, `long`, `decimal`, `double` o
  `TimeSpan` (`DF0325` con otro; un `TimeSpan` se pinta como duración, «3 h 20 min»). `ComputeAsync` recibe el
  `IDataContext` y el `WidgetPeriod` (`Start`/`End` como instantes UTC, `StartDate`/`EndDate` como fechas, fin excluido;
  sin `Period`, `IsAll` y todo el tiempo); con `Compare` se llama dos veces. Corre en un `ExtensionExecution` dentro de
  una transacción que nunca se confirma, con un límite de 5 s (`WidgetDataService.ValueTimeout`): un error o el tiempo
  agotado se ven en el widget y el resto del inicio sigue. El código de extensión no pasa por los permisos, así que
  `Reads<T>()` declara las tablas que lee y el widget solo se ofrece y se pinta a quien puede leerlas.

#### Zona horaria

Los días, semanas y meses empiezan a medianoche en la zona del usuario (`UserTimeZone`, 13/11/2026): la que elige en
*My settings*; si no, la de su navegador (`Intl.DateTimeFormat().resolvedOptions().timeZone`, que `Routes.razor` lee al
abrir el circuito); si no, la del entorno (campo *Time zone* de la ficha del entorno, para lo que corre sin navegador:
jobs, API, correos); si no, `DotFoundry:TimeZone` de la plataforma; y si no, UTC. Las fechas con hora se siguen guardando en
UTC: la zona solo decide dónde corta cada periodo. Los nombres son IANA (`Europe/Madrid`); las zonas que se ofrecen
salen de la tabla virtual *Time Zones* (`dotfoundry.time_zone`).

## Para probarlo con la muestra

```bash
dotnet pack tests/Fixtures/Fabrikam.Vehicles -c Release -o ./nupkgs    # fabrikam.vehicles.1.0.0.nupkg
```

## Relaciones entre tablas

Un campo que guarda un valor de otra tabla lleva una relación. Vale para una tabla de la misma extensión o de otra de la
que esta dependa (`Dependencies` en `[assembly: Extension]`; el proyecto la referencia con `PrivateAssets="all"`, como
`tests/Fixtures/Fabrikam.Vehicles`). Una relación simple se declara con `[TableRelation]`:

```csharp
[MaxLength(20), Field("customer_no"), Caption("Customer No.")]
[TableRelation<Customer>(DisplayField = nameof(Customer.Name))]
public string CustomerNo { get; set; } = string.Empty;          // string? si la relación es opcional
```

- Apunta por defecto a la clave primaria de la tabla relacionada; un argumento nombra otro campo
  (`nameof(Item.SearchName)`, `nameof(TableEntity.SystemId)`), único o no. El campo debe tener el mismo tipo .NET que el
  campo al que apunta.
- **Clave foránea** cuando el destino es único: la clave primaria (de un solo campo, o completada por la fila, ver más
  abajo) o `SystemId`. El sincronizador la crea (`fk_<tabla>_<campo>`), también entre esquemas de extensiones distintas.
  `OnDelete` elige `Restrict` (por defecto: no se puede borrar la fila mientras alguien la referencie; la UI muestra qué
  tabla la retiene), `Cascade` o `SetNull` (el campo debe admitir null; solo se vacía el campo, nunca la empresa ni los
  demás campos de la clave).
- **Sin clave foránea** cuando el destino no es único (cualquier otro campo, también uno con `[Unique]`, cuyo índice
  ignora los valores vacíos): el framework comprueba al guardar que alguna fila tenga ese valor, e impide borrar, o cambiar
  el valor de, la última fila que lo tiene mientras alguien la referencie. `OnDelete = RelationDelete.None` lo desactiva;
  `Cascade` y `SetNull` no son posibles (`DF0183`). Cada guardado busca el valor, así que la tabla relacionada necesita un
  índice que empiece por ese campo: sin él la validación del paquete avisa con `DF0187`.
- Multiempresa: toda tabla es por empresa salvo `[Table("x", DataPerCompany = false)]` (ver `docs/es/environments.md`).
  Entre dos tablas por empresa el valor se busca en la empresa de la fila (la clave foránea lleva la empresa delante);
  una tabla compartida solo puede tener clave foránea a una tabla por empresa por `SystemId` (`DF0030`).
- En la ficha el campo se edita con un desplegable de Blueprint (`BbCombobox`) que busca en el servidor por el campo de
  destino y por `DisplayField`, en lotes de 50 con desplazamiento infinito (una opción por valor, aunque varias filas lo
  compartan). Un valor que no existe se rechaza al guardar con un error junto al campo.
- Cada opción muestra el valor y el campo de `DisplayField` (`C0001 · Acme`). Con `ShowKey = false` (y un
  `DisplayField`) el desplegable y el valor de solo lectura (celdas de lista, FactBoxes) muestran solo ese campo: para
  claves que son identificadores técnicos, como el nombre de tipo de un Role Center. El texto de solo lectura se busca una
  vez por valor y circuito, así que úsalo con tablas relacionadas pequeñas.
- Un campo de relación añadido a una tabla que ya tiene filas debe admitir null: si no, el valor por defecto de las
  filas existentes no estaría en la tabla relacionada y la clave foránea no se podría crear.
- Todas las claves foráneas llevan `ON UPDATE CASCADE`: renombrar la fila a la que apuntan (más abajo) cambia también
  el campo de las filas que la referencian. El sincronizador rehace las que se crearon sin él.

### Relaciones con condiciones y filtros

Las relaciones que dependen de la fila o filtran la tabla relacionada se declaran en código: la tabla implementa
`ITableRelations<T>` y las enumera en su método estático `Relations`, con expresiones tipadas en vez de texto, así que
renombrar un campo es un error de compilación. Un campo no puede tener a la vez `[TableRelation]` y una línea en
`Relations` (`DF0185`).

```csharp
public class SalesLine : TableEntity, ITableRelations<SalesLine>
{
    public SalesLineType Type { get; set; }
    [MaxLength(20)] public string? No { get; set; }
    [MaxLength(10)] public string? VariantCode { get; set; }

    public static void Relations(RelationBuilder<SalesLine> r)
    {
        // Branches: the first whose When holds applies.
        r.Field(x => x.No).When(x => x.Type == SalesLineType.Item)
            .To<Item>().Where((x, i) => !i.Blocked).Display(i => i.Description);
        r.Field(x => x.No).When(x => x.Type == SalesLineType.Resource)
            .To<Resource>().Display(res => res.Name);

        // The variant of the line's item: the key (ItemNo, Code) is completed by the row.
        r.Field(x => x.VariantCode).To<ItemVariant>(v => v.Code).Where((x, v) => v.ItemNo == x.No);
    }
}
```

- `Field(x => x.F)` es el campo que guarda el valor; `To<T>()` apunta a la clave primaria de `T` y
  `To<T>(t => t.Campo)` a cualquier campo. `Display`, `ShowKey(false)` y `OnDelete(…)` son el `DisplayField`, el
  `ShowKey` y el `OnDelete` del atributo.
- `Where((x, t) => …)` limita qué filas se pueden elegir: una comparación con un campo de la fila
  (`c.AccountNo == x.AccountNo`) toma el valor de la fila que se edita, una con una constante filtra siempre.
  `Where(t => !t.Blocked)` cuando no hace falta la fila; varias llamadas se combinan con AND. El desplegable solo ofrece
  esas filas y guardar otra falla junto al campo («Contact '7' does not meet the filter Account No.=C0001.»).
- Si el destino es un campo de la clave y `Where` toma el resto de la clave de campos de la fila (`v.ItemNo == x.No`), la
  relación es única y lleva una clave foránea compuesta
  (`(company_name, no, variant_code) → item_variant(company_name, item_no, code)`); `To<ItemVariant>()` sin campo elige el
  campo de la clave que `Where` deja libre. El resto de `Where` lo comprueba el framework además de la clave foránea.
- `When(x => …)` convierte la línea en una rama: varias líneas sobre el mismo campo se evalúan en el orden en que se
  declaran, vale la primera cuyo `When` se cumple, una sin `When` (como mucho una, va la última) es la de «si no», y sin
  ninguna activa el campo admite cualquier valor (la ficha lo edita como texto). Un campo de la clave no puede tener ramas
  (`DF0183`).
- `LookupOnly()` ofrece el desplegable pero no comprueba nada ni crea clave foránea.
- `When` y `Where` se ejecutan en memoria (para elegir la rama mientras se edita) y en SQL (desplegable, comprobaciones,
  borrados), así que solo usan campos guardados de la fila y de la tabla relacionada, constantes y valores de enumerados
  (también de `ExtensibleEnum`), `==`, `!=`, `<`, `<=`, `>`, `>=`, `&&`, `||`, `!`, campos sí/no,
  `new[] { … }.Contains(t.Campo)`, `StartsWith`, `EndsWith` y `Contains` sobre texto, y `== null`. Cualquier otra cosa es
  `DF0180` (`When`) o `DF0181` (`Where`); `When` no puede usar el propio campo de la relación.
- Una relación condicional no tiene clave foránea: el framework comprueba el valor al validar el campo (ficha, lista,
  API, `IDataContext.ValidateAsync`) y en todo guardado, también desde código, cuando cambia el campo o algo de lo que lee
  su relación (los campos de la fila en `When` y `Where`). Los errores son los mismos que los de la clave foránea:
  «'X' does not exist in Account.».
- Borrar una fila que una relación sin clave foránea referencia se impide, como `Restrict` (`Cascade` y `SetNull` dan
  `DF0183`; `None` lo permite). Renombrarla actualiza las filas que la referencian por esa relación, en su empresa, cuando
  el destino es único.
- El desplegable de la ficha sigue a la fila: si cambia `Type`, se recarga con la otra tabla. Las comparaciones simples de
  `Where` pasan a ser filtros fijos del diálogo «Seleccionar de la lista completa» (y valores por defecto de una fila
  creada allí); el resto se aplica como condición fija. El panel de filtros, el kanban y la planificación solo usan
  relaciones simples (una sin `When`).

Una extensión de tabla añade ramas a un campo de la tabla que extiende, por ejemplo para un valor que añade a un enumerado
extensible. El autor de la tabla lo permite con `Extensible()` en el campo (entonces toda rama del campo necesita `When`);
las ramas añadidas van detrás de las de la tabla.

```csharp
[ExtendsTable<SalesLine>]
public class SalesLineRental : TableExtension<SalesLine>, ITableRelations<SalesLineRental>
{
    public static void Relations(RelationBuilder<SalesLineRental> r)
        => r.Base<SalesLine>().Field(x => x.No).When(x => x.Type == SalesLineTypes.Rental).To<RentalAsset>();
}
```

Una rama sobre un campo que no es `Extensible()`, o sin `When`, es `DF0186`.

### Renombrar registros

Cambiar la clave de una fila guardada es renombrarla. Se puede en toda tabla salvo las virtuales, las de configuración,
las de clave autoincremental y las que no tienen `[Key]`; `[Table("x", AllowRename = false)]` lo impide en una tabla
concreta (`AllowRename = true` en una de las que no se pueden renombrar es `DF0184`).

- En la ficha la clave de una fila guardada se puede editar: al salir del campo se pregunta «Do you want to rename the
  record?», y al aceptar se renombra y la dirección pasa a la clave nueva. La lista en edición no renombra.
- Desde código: `await data.RenameAsync(cliente, "C0099")` (los valores de los campos `[Key]` en orden, sin la empresa), en la
  transacción de quien llama. Por la API, un `PATCH` que cambia un campo de la clave renombra después de guardar lo demás.
  `TableService.RenameAsync(tabla, systemId, versión, clave)` es lo que usan la ficha y la API.
- El orden: el evento `TableEvent.OnBeforeRename`, el gancho `OnRename()`/`OnRenameAsync(data, ct)` de la tabla (la fila ya
  tiene la clave nueva; la anterior se lee con `data.OriginalAsync(this)`), el `UPDATE` de la clave (con la versión leída:
  si otra sesión cambió la fila, conflicto de concurrencia), las relaciones condicionales que apuntan a la fila y
  `TableEvent.OnAfterRename`. No pasa por `OnModify`. Las claves foráneas cambian solas con `ON UPDATE CASCADE`.
- Si ya existe una fila con la clave nueva: «Customer 'C0099' already exists.». El registro de cambios apunta el cambio
  de cada campo de la clave.

## Campos calculados

Un FlowField es un campo calculado que agrega otra tabla: no tiene columna; es una subconsulta sobre esa tabla que viaja
en la misma consulta que trae las filas de la lista o la ficha (una consulta, no una por fila). Se muestra de solo
lectura y, como cualquier columna, se puede ordenar y filtrar (la subconsulta entra en el `ORDER BY` y en el `WHERE`). Es
una propiedad `[Computed]` declarada en el `IComputedFields<T>` de la tabla (como los
[campos computed](#campos-computed)) con expresiones tipadas: la tabla origen, su campo y la condición que dice qué filas
suyas cuentan.

```csharp
public class Customer : TableEntity, IComputedFields<Customer>
{
    [Key, MaxLength(20)] public string No { get; set; } = string.Empty;

    [Computed] public decimal Balance { get; private set; }
    [Computed] public int InvoiceCount { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.Balance).Sum<SalesInvoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No && i.Open);
        c.Field(x => x.InvoiceCount).Count<SalesInvoice>((x, i) => i.CustomerNo == x.No);
    }
}

// In SalesInvoice: the customer's name.
c.Field(x => x.CustomerName).Lookup<Customer>(cu => cu.Name, (x, cu) => cu.No == x.CustomerNo);
```

| Método | Qué calcula | Tipo de la propiedad |
| --- | --- | --- |
| `Sum<T>(t => t.Campo, …)` | suma del campo origen (0 sin filas) | el del campo origen (`decimal`, `int`...) |
| `Count<T>(…)` | filas que cumplen la condición | `int` |
| `Exist<T>(…)` | si alguna fila cumple la condición | `bool` |
| `Lookup<T>(t => t.Campo, …)` | el campo origen de la primera fila por clave primaria | el del campo origen, anulable (`string?`, `decimal?`) |
| `Min`, `Max` | mínimo o máximo (null sin filas) | el del campo origen, anulable |
| `Average` | media (null sin filas) | anulable; `double?` si el origen es entero |

La condición `(x, t) => …` (opcional: sin ella cuentan todas las filas) es una cadena de `&&` cuyas partes son:

- un campo origen igual a un campo de la fila: `i.CustomerNo == x.No`;
- un campo origen comparado con una constante: `i.Open`, `!i.Blocked`, `t.Status != TicketStatus.Closed`,
  `i.Amount > 0`, `i.Note == null`;
- un campo origen en una lista constante: `new[] { TaskState.Open, TaskState.Blocked }.Contains(t.State)` (en vez de `||`);
- un campo FlowFilter de la fila: `x.DateFilter.Matches(t.Date)` (más abajo);
- un texto de filtro, para fechas relativas: `t.DueDate.MatchesFilter("..t-1D")`.

Cualquier otra cosa (`||`, un método, un cálculo) es `DF0014`, que el compilador de metadatos da también para una tabla
que no está instalada, un origen que no es un campo guardado o un tipo de propiedad que no encaja con el método. Un texto
de `MatchesFilter` que no se entiende es `DF0082`. Cada parte pasa también a ser un filtro del drill-down (más abajo), por
eso la condición solo admite estas formas.

**Filtrar por otro campo calculado.** El campo origen de una condición puede ser a su vez un FlowField de la tabla origen
(un solo nivel): una dependencia de tarea filtra por `FromState`, un `Lookup` del estado de la tarea de la que depende,
sin guardar una copia booleana.

**Campos FlowFilter (`[FlowFilterField]`).** No tienen columna, no son columnas ni campos de ficha y solo sirven para
filtrar los totales. Tienen que ser anulables. Una condición `x.DateFilter.Matches(t.Date)` usa el filtro que el usuario
haya puesto en él, y se ignora mientras está vacío; filtrar por él no quita filas de la lista. En el panel de filtros
salen bajo **Filter totals by**:

```csharp
[Field("date_filter"), Caption("Date Filter"), FlowFilterField]
public DateOnly? DateFilter { get; set; }

[Computed] public decimal HoursLogged { get; private set; }

// In Computed:
c.Field(x => x.HoursLogged).Sum<TimeEntry>(t => t.Hours, (x, t) => t.ProjectCode == x.Code && x.DateFilter.Matches(t.Date));
```

Con `DateFilter` = `-CM..CM` la lista de proyectos muestra las horas del mes en curso.

**En consultas de código.** `data.Query<Customer>().Where(c => c.Balance > 0).OrderBy(c => c.Balance)` se traduce:
al compilar la consulta, `Querying/CalculatedFieldsQueries` sustituye cada FlowField (y cada campo computed `Sql`) por su
subconsulta. Las filas que devuelve `Query` llegan **sin calcular**; para tener los valores, `CalcFieldsAsync` (más
abajo). Las fechas relativas de un `MatchesFilter` (`t`, `-7D`) se fijan al compilar la consulta la primera vez: en una
consulta de código que se repite durante varios días, mejor un filtro con la fecha como parámetro.

## Búsqueda, drill-down y lookup

Tres ayudas de la interfaz (03/12/2026, puntos 4.1–4.3 del repaso) que salen solas de los metadatos y se ajustan desde
la página o la tabla:

```csharp
public sealed class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No);
        list.Column(c => c.Name);
        list.Column(c => c.Balance);
        list.SearchIn(c => c.No, c => c.Name, c => c.Email);  // sin SearchIn: las columnas visibles que se pueden buscar
        // list.Searchable(false);                             // sin lupa
    }
}

[Table("customer", LookupPage = typeof(CustomerList))]           // la lista del botón «Select from full list»
public sealed class Customer : TableEntity { … }

[Table("sales_invoice", DrillDownPage = typeof(SalesInvoiceList))] // la lista que abre un calculado sobre esta tabla
public sealed class SalesInvoice : TableEntity { … }
```

- **Búsqueda**: la lupa de toda lista busca en `SearchIn` o en las columnas visibles guardadas de texto, número, fecha,
  sí/no o enumerado (no en calculados, variables, FlowFilter, `[Media]` ni JSON; `DF0140` si `SearchIn` nombra uno de
  esos). Es un O entre los campos: texto que contiene, enumerado cuyo nombre visible contiene, y número, fecha o sí/no
  iguales si el texto se lee como ese tipo. Para el código es `ListFilter.Search(campos, texto)` en un `ListQuery`, que
  `TableQuery.Where` traduce; recuento, borrar todo, acciones y Excel lo respetan.
- **Drill-down**: el valor de un FlowField en listas, fichas y FactBoxes es un enlace a la lista de su tabla origen
  con las partes de su condición como filtros de la dirección (un campo de la fila → igual al valor de la fila, o vacío
  si es null; una constante → la misma comparación; una lista → uno de sus valores; `MatchesFilter` → el texto tal cual;
  `Matches` con un `[FlowFilterField]` → el valor que tenga el panel, o nada si está vacío). La lista es `DrillDownPage` o, sin él, la primera `ListPage` de la tabla (`MetadataModel.DrillDownPageFor`);
  `DF0141` si no es una lista de esa tabla.
- **Lookup**: junto al desplegable de una relación hay un botón que abre la lista completa en un diálogo para buscar,
  filtrar y elegir. Es `LookupPage`, o la del drill-down (`MetadataModel.LookupPageFor`); `DF0142` si no es una lista de
  esa tabla. Los filtros de la relación (`Where`, condicionales) se aplican como fijos. «New» solo sale si esa lista
  es `[Page(DelayedInsert = true)]`. En una celda de la lista en edición el botón no sale (le quitaba al desplegable casi
  todo el ancho de la columna): ahí se busca en el desplegable.

Ninguno tiene regla en el analizador. Muestra: `Customer` y `SalesInvoice` en Acme.Customers; recorrido
`tests/e2e/search.mjs`.

## Campos computed

Un campo computed (03/12/2026) se calcula a partir de la propia fila, como una propiedad *computed* de un componente: sin
columna, de solo lectura, con su cálculo declarado en la tabla. La propiedad lleva `[Computed]` y `{ get; private set; }`
(sin `[Field]`, su nombre es el de la propiedad en snake_case), y la tabla implementa `IComputedFields<T>` con un método
estático `Computed` que define cada uno exactamente una vez:

```csharp
public class Customer : TableEntity, IComputedFields<Customer>
{
    [Computed, Caption("Available Credit")]
    public decimal AvailableCredit { get; private set; }

    [Computed, Caption("Credit Used %")]
    public decimal CreditUsedPct { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.AvailableCredit).Sql(x => x.CreditLimit - x.Balance);
        c.Field(x => x.CreditUsedPct).Value(x => x.CreditLimit == 0 ? 0 : Math.Round(x.Balance / x.CreditLimit * 100, 1));
    }
}
```

| Forma | Dónde se calcula | Ordenar y filtrar | Para qué |
| --- | --- | --- | --- |
| `.Sql(x => …)` | En la misma consulta que la fila (como un FlowField) | Sí, también en las consultas del código y en los totales | Aritmética y texto sobre columnas, FlowFields y otros `Sql` |
| `.Sum<T>(…)`, `.Count<T>(…)`… | En la misma consulta que la fila | Sí | FlowFields: agregados sobre otra tabla ([Campos calculados](#campos-calculados)) |
| `.Value(x => …)` | En memoria, al leer, y otra vez en la ficha cada vez que se acepta un campo | No | Lo que no se traduce a SQL y no lee datos |
| `.ValueAsync((x, ctx) => …)` | En memoria, una llamada por fila, con `RecordContext` (datos, usuario, hoy) | No | Lo que lee datos, con pocas filas (la ficha) |
| `.Batch((rows, ctx) => …)` | En memoria, una llamada para todo el tramo; devuelve un diccionario fila → valor | No | Lo que lee datos en una lista: una consulta para todas las filas |

Los de memoria se calculan en el orden en que se definen, después de los FlowFields y los `Sql` (que ya tienen valor), en
la lista, la ficha, los FactBoxes, la API, Excel e informes (todo lo que lee por `TableService`). Corren como código de la
extensión, con los permisos de quien actúa más los indirectos de la tabla, en una unidad de trabajo que se revierte: lo
que cambien no se guarda. Si uno falla en una lista, el campo queda con su valor por defecto en todo el tramo y la lista
avisa una vez («No se ha podido calcular…»); en la ficha sale como error de la página. En la lista, la columna de un
computed de memoria no se ordena ni se filtra y no sale en el panel de filtros; un `Total()` sobre él es `DF0154`.

Desde el código, `Query` trae las filas sin calcular y `CalcFieldsAsync` calcula FlowFields y computed:

```csharp
var customers = await data.Query<Customer>().Where(c => c.AvailableCredit < 0).ToListAsync(); // Sql: se traduce
await data.CalcFieldsAsync(customers);                    // todos los calculados, con un Batch para todas las filas
await data.CalcFieldsAsync(customer, c => c.Balance);     // solo esos
```

Usar un computed de memoria en una consulta (`Where(c => c.CreditUsedPct > 80)`) lanza con `DF0154`. Un calculado cuya
tabla origen no puede leer quien actúa se queda sin calcular, como en la lista. La expresión `Sql` solo puede usar campos
de la fila (no la fila entera ni campos de memoria) y se comprueba al validar el paquete: si EF Core no la traduce a SQL,
`DF0152`. Los computed se declaran en tablas; una extensión de tabla solo declara FlowFields, y una tabla virtual ningún `Sql` (`DF0153`). El
resto de códigos (`DF0150`–`DF0156`) está en [errors.md](errors.md#campos-computed-df0150df0159).

**Consultas asíncronas.** Las extensiones solo ven el SDK, así que los operadores asíncronos de EF Core no están; los del SDK
están en `using DotFoundry.Linq;`: `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `FirstAsync`, `FirstOrDefaultAsync`,
`SingleOrDefaultAsync`, `CountAsync`, `AnyAsync`, `SumAsync`, `MinAsync` y `MaxAsync`, con lo pendiente guardado antes como
cualquier consulta de `IDataContext`. Sobre una consulta en memoria (pruebas, tablas virtuales) se ejecutan sin más.

## Fase 3: extensibilidad entre extensiones

Lo que hace que una extensión pueda construirse sobre otra sin tocarla (10/10/2026). La muestra completa es `tests/Fixtures/Fabrikam.Vehicles`, que extiende `Customer` de `tests/Fixtures/Acme.Customers`; su recorrido en el navegador es `tests/e2e/extensibility.mjs`. Los errores de metadatos de esta fase son `DF0050` a `DF0055`.

### Extensiones de tabla

```csharp
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>
{
    [Field("fleet_discount"), Caption("Fleet Discount %")]
    public decimal FleetDiscount { get; set; }

    [MaxLength(60), Field("fleet_manager"), Caption("Fleet Manager")]
    public string? FleetManager { get; set; }

    public override void OnValidate(string fieldName) { /* como en una tabla */ }
}
```

- Los campos viven en una **tabla compañera** del esquema de la extensión que extiende, con el mismo nombre que la tabla
  extendida (`fabrikam_vehicles.customer`): una fila por fila base, clave `system_id` igual al `SystemId` de la fila base,
  clave foránea en cascada (al borrar el cliente se va su compañera) y la empresa copiada si la tabla es por empresa. La
  tabla extendida no cambia; `SchemaSynchronizer` crea la compañera como una tabla más.
- En código, `customer.Extension<CustomerFleet>()` da la extensión de esa fila (se crea vacía si no hay fila compañera;
  `IsPersisted` dice si existe en la base de datos) y lo que se cambie se guarda con la fila base en el mismo
  `SaveChanges`, también si solo se tocaron campos de la extensión. Una fila leída con `IDataContext.Query<T>()` trae sus
  compañeras con `data.LoadExtensionsAsync(fila)`; las que carga `TableService` (lista, ficha, acciones) ya vienen con ellas.
- Un campo de extensión no puede llamarse como un campo de la tabla o de otra extensión suya (`DF0050`, que el analizador
  también marca frente a la tabla): pon a los campos de una extensión su propio prefijo (`FleetDiscount`), así la tabla
  puede añadir campos en una versión posterior sin romperla. Los nombres de clase de las extensiones, como los de todo
  objeto, también son únicos en el entorno (`DF0006`; ver [Nombres físicos](data.md#nombres-físicos)).
- Un campo de extensión se identifica en filtros y orden por su **clave** `Extensión.Propiedad`
  (`FieldMetadata.Key`: `CustomerFleet.FleetDiscount`); los campos propios siguen siendo `Propiedad`.
  `TableMetadata.AllFields` recorre los propios y los de todas las extensiones; `FindField(clave)` y `Field(PropertyInfo)`
  encuentran cualquiera. Un campo de extensión solo se calcula y se filtra si quien actúa puede leer la tabla compañera.
- Reglas (`DF0050`): la clase deriva de `TableExtension<T>` y lleva `[ExtendsTable<T>]` con la misma `T`; `T` es
  una tabla instalada y no otra extensión; dos extensiones de la misma tabla no comparten nombre de clase.
- **Relaciones y campos calculados** (15/10/2026): una extensión de tabla declara `[TableRelation]`, FlowFields y
  `[FlowFilterField]` como una tabla (su `IComputedFields<T>` solo puede declarar FlowFields). La relación es una clave
  foránea de la tabla compañera (la violación llega como error del campo `Extensión.Propiedad`; borrar el destino
  referenciado se impide). En la condición de un FlowField, `x.Campo` es un campo de la propia extensión y
  `x.Base().Campo` uno de la tabla extendida. El calculado se evalúa sobre la fila extendida, así que tiene valor aunque
  la fila no tenga compañera, y se ordena, filtra y usa en vistas como cualquier otro (`AccountSupport.OpenTickets` con
  `>0`). Muestra en el helpdesk, sobre la cuenta del CRM:

  ```csharp
  [ExtendsTable<Account>]
  public class AccountSupport : TableExtension<Account>, IComputedFields<AccountSupport>
  {
      [MaxLength(20), Field("support_agent"), Caption("Support Agent")]
      [TableRelation<Agent>(DisplayField = nameof(Agent.Name))]
      public string? SupportAgent { get; set; }

      [Field("support_agent_email"), Caption("Agent E-Mail"), Computed]
      public string? SupportAgentEmail { get; set; }

      [Field("open_tickets"), Caption("Open Tickets"), Computed]
      public int OpenTickets { get; set; }

      public static void Computed(ComputedBuilder<AccountSupport> c)
      {
          c.Field(x => x.SupportAgentEmail).Lookup<Agent>(a => a.Email, (x, a) => a.Code == x.SupportAgent); // field of the extension
          c.Field(x => x.OpenTickets).Count<Ticket>((x, t) => t.AccountNo == x.Base().No                     // field of the extended table
              && t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed);
      }
  }
  ```
- Lo que no hay: cambiar campos de la tabla base.

### Extensiones de página con disposición

```csharp
[ExtendsPage<CustomerCard>]
public class CustomerCardFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddField<CustomerFleet>(f => f.FleetManager).After<Customer>(c => c.Email);   // en el grupo del ancla
        page.AddGroup("Fleet", g => { g.Field<CustomerFleet>(f => f.FleetDiscount).Format("N2"); g.Field<CustomerFleet>(f => f.PreferredFuel); });
    }

    [PageAction("Vehicles", Area = ActionArea.Related)]                                    // las acciones van igual
    public void OpenVehicles(ActionContext<Customer> context) => context.Open<VehicleList>();
}

[ExtendsPage<CustomerList>]
public class CustomerListFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddColumn<CustomerFleet>(f => f.FleetDiscount).After<Customer>(c => c.CreditLimit).Format("N2");
        page.AddFilterField<CustomerFleet>(f => f.FleetManager);
    }
}
```

- `AddColumn` (listas, ListParts y widgets de lista), `AddField` (fichas y FactBoxes; `InGroup("…")`, `After`/`Before` de un
  campo que la página ya muestra; sin ancla, al final del último grupo), `AddGroup` (fichas), `AddFilterField`, `AddPart` y
  `AddFactBox`. El campo puede ser de la tabla de la página o de cualquiera de sus extensiones de tabla.
- El campo o la columna añadidos admiten las mismas opciones que en la página propia (`Control`, `Format`, `ReadOnly`,
  `Help`, `Placeholder`, `Range`, `Mask`, `Importance`, `FullWidth`, `Style`, `Style<T>(fila => …)`), validadas igual
  (`DF0040`, `DF0041`); por ejemplo `page.AddColumn<AccountSupport>(s => s.Tier).After<Account>(a => a.Type).Control(FieldControl.Badge)`.
- Las extensiones se funden al compilar el modelo, en orden de dependencias; la página resultante es la que ven la UI,
  los permisos y las acciones. Errores `DF0051`: campo que no es de la tabla ni de sus extensiones, ancla o grupo que la
  página no muestra, columna en una ficha, campo repetido, `PageExtension<T>` de una tabla distinta a la de la página.

**Anclas** (25/11/2026): una extensión coloca elementos junto a cualquier elemento con nombre de la página (ver
[Páginas compuestas](#páginas-compuestas-zonas-y-elementos-con-nombre)), también de otra extensión que ya se haya fundido, y
cambia sus propiedades:

```csharp
page.AddAfter("General", c => c.Group("Support", g => g.Field<AccountSupport>(s => s.SupportTier)));
page.AddBefore("AccountContactsPart", c => c.Part<AccountTicketsPart>().Caption("Tickets").Link<Ticket>(t => t.AccountNo, a => a.No));
page.AddLast("Selected", c => c.Group("Totals", g => g.Field(o => o.Amount)).Span(4));   // dentro de una fila, pestaña o zona
page.Modify("Activities", m => m.Visible(false));                                        // también Caption, Collapsed y Span
```

- `AddAfter`/`AddBefore` ponen los elementos detrás o delante del ancla, en su mismo contenedor; `AddFirst`/`AddLast`, al
  principio o al final de un contenedor (fila, pestaña, grupo o una zona: `PageZones.Content`, `Start`, `End`). Dentro de un
  grupo solo van campos (`c.Field(…)`), y un campo también sirve de ancla.
- `Modify(nombre, …)` cambia el caption, la visibilidad, si nace plegado o el `Span` de un elemento; un elemento oculto no
  se pinta ni sale en *Personalizar*.
- Los atajos de antes siguen valiendo: `AddGroup` añade el grupo detrás del último grupo del contenido, `AddPart` al final
  del contenido y `AddFactBox` al final del panel derecho.
- Un ancla que la página no tiene es `DF0023`; lo demás se valida como en la página propia (`DF0022`, `DF0024`, `DF0025`).

### Eventos entre extensiones

```csharp
public class CustomerEvents
{
    [EventSubscriber<Customer>(TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithVehicles(Customer customer, IDataContext data)
    {
        if (data.Query<Vehicle>().Any(v => v.CustomerNo == customer.No))
            throw new PlatformException($"Customer {customer.No} still has vehicles.");
    }

    [EventSubscriber<Customer>(TableEvent.OnAfterValidate, Field = nameof(CustomerFleet.FleetDiscount))]
    public void RequireManager(Customer customer) { /* al aceptar el valor en la ficha */ }
}

public sealed record VehicleRetired(string Plate) : IIntegrationEvent;

public class VehicleRetiredHandler
{
    [EventSubscriber] public void OnRetired(VehicleRetired retired, IDataContext data) { /* … */ }
}
```

- **Eventos de tabla** (`TableEvent`): `OnBeforeInsert/Modify/Delete` corren dentro de `SaveChanges`, después de los
  ganchos propios de la fila y antes de escribir; `OnAfterInsert/Modify/Delete`, después de escribir, en la misma
  transacción (lo que cambien se guarda también; si los suscriptores «después» siguen cambiando filas tras 10 vueltas
  seguidas, la transacción se deshace con `DF0380`, para que dos suscriptores que se disparan entre sí no la cuelguen). `OnAfterValidate` corre cuando la ficha acepta un valor
  (`EntityTools.Validate` + `OnValidate` sin error), con `Field` para un campo concreto (propio o de una extensión). Un
  suscriptor que lanza revierte todo y su mensaje llega al usuario. Suscribirse a `TableEntity` escucha todas las tablas.
- **Eventos de integración**: un `record` que implementa `IIntegrationEvent`, publicado con `IEventPublisher.PublishAsync`
  (inyectable en acciones, jobs, suscriptores y servicios); los suscriptores lo reciben en la misma transacción.
- **Firma** (`DF0052`): método público de una clase concreta (o estático) que devuelve `void`, `Task` o `ValueTask`;
  parámetros en cualquier orden: la fila (el tipo de la tabla o una base), el evento, `string` (nombre del campo en
  `OnBeforeValidate` y `OnAfterValidate`), `IDataContext`, `ICurrentUser`, `CancellationToken` y cualquier servicio (propio
  o de la plataforma). La clase se instancia por inyección cada vez.

#### Antes de validar un campo (`OnBeforeValidate`) y validar desde código

`TableEvent.OnBeforeValidate` corre con el valor nuevo ya asignado y antes de `OnValidate` de la tabla; con `Field` se
limita a un campo, como `OnAfterValidate`. El orden completo al validar es: asignar el valor, suscriptores de
`OnBeforeValidate`, `OnValidate`/`OnValidateAsync` de la tabla y suscriptores de `OnAfterValidate`. Si cualquiera lanza, el
campo recupera su valor anterior y el error sale junto a él. Lo usan la ficha, la lista editable, la API, la planificación,
Excel y el código:

```csharp
[EventSubscriber<Customer>(TableEvent.OnBeforeValidate, Field = nameof(Customer.CreditLimit))]
public async Task CheckLimit(Customer customer, IDataContext data)
{
    if (customer.CreditLimit > 100_000 && !await data.Query<Manager>().AnyAsync())
        throw new FieldValidationException(nameof(Customer.CreditLimit), T("Only a manager can set a limit over 100,000."));
}

// Desde el código, el mismo camino que la ficha, en la transacción de quien llama:
await data.ValidateAsync(customer, c => c.CreditLimit, 5000m);
```

`data.ValidateAsync(fila, x => x.Campo, valor)` comprueba el tipo del valor al compilar y aplica antes las propiedades del
campo (`[MaxLength]`, `[NotBlank]`, mínimos y máximos, decimales) y la comprobación de los campos de usuario. Sin él, asignar
la propiedad no ejecuta nada.

#### Eventos de acción

Una extensión se engancha a una acción de página de otra, propia de la página o añadida con `[ExtendsPage]`:

```csharp
public class CustomerCardActions
{
    [EventSubscriber<CustomerCard>(nameof(CustomerCard.ToggleBlocked), ActionEvent.OnBefore)]
    public void WarnAboutVehicles(Customer customer, ActionContext<Customer> context, IDataContext data)
    {
        if (customer.Blocked) return;
        var vehicles = data.Query<Vehicle>().Count(v => v.CustomerNo == customer.No);
        if (vehicles > 0) context.Message(T("{0} vehicle(s) of {1} will be released.", vehicles, customer.Name));
    }
}
```

- El suscriptor recibe, en el orden que quiera, lo mismo que la acción (la fila, `IQueryable<T>` con la selección,
  `ActionContext<T>`, `IDataContext`, `ICurrentUser`, `CancellationToken`, servicios) y `PageActionEvent`, con la página,
  el nombre de la acción y `Handled`. Una página que no está instalada, una acción que no existe en ella o un parámetro que
  no se puede dar es `DF0190`.
- Orden en `PageActionRunner`: permiso, `Enabled`/`Visible`, suscriptores `OnBefore`, el método de la acción, suscriptores
  `OnAfter` y la confirmación. Todo en la misma transacción, también desde la API (`[ServiceEnabled]`); un suscriptor que
  lanza revierte todo.
- Un `OnBefore` que pone `e.Handled = true` **sustituye la acción**: su método no corre, los siguientes `OnBefore`
  tampoco, y los `OnAfter` sí (con `Handled` a `true`).
- Sin suscriptores no cuesta nada: los metadatos ya dicen quién escucha cada acción.

#### Eventos que se pueden resolver (`HandledEvent`)

Un evento de integración que hereda de `HandledEvent` lleva `Handled`. El primer suscriptor que lo pone a `true` corta la
cadena: el despachador no llama a los siguientes y el publicador lo mira para no hacer lo suyo. Es una clase, no un
`record struct`, para que el publicador vea lo que cambian los suscriptores.

```csharp
public sealed class OnBeforeCalcDiscount : HandledEvent
{
    public required SalesLine Line { get; init; }
    public decimal Discount { get; set; }
}

var e = new OnBeforeCalcDiscount { Line = line };
await events.PublishAsync(e);
if (!e.Handled) e.Discount = StandardDiscount(line);

[EventSubscriber]
public void VipDiscount(OnBeforeCalcDiscount e)
{
    if (e.Line.CustomerGroup != "VIP") return;
    e.Discount = 15;
    e.Handled = true;
}
```

Los eventos de tabla y `OnBeforeValidate` no tienen `Handled`: ahí se rechaza lanzando.

### Instalación y actualización (`Install`/`Upgrade`)

```csharp
public sealed class FabrikamLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context) { /* datos de partida por empresa */ }

    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "FLEET-DEFAULT-DISCOUNT-2026-10";
        if (await context.HasTagAsync(tag)) return;
        /* migración de datos */
        await context.SetTagAsync(tag);
    }
}
```

- Una clase por extensión (`DF0053`), con `OnInstallAsync`, `OnInstallPerCompanyAsync`, `OnUpgradeAsync` y
  `OnUpgradePerCompanyAsync`. La plataforma compara la versión del ensamblado con `dotfoundry.installed_extension` al
  arrancar el entorno y al instalar o desinstalar un paquete: sin fila, instala (una vez y una vez por empresa); con una
  versión menor, actualiza (`UpgradeContext.FromVersion`). Una empresa nueva recibe la instalación por empresa de todas
  las extensiones (`CompanyService`, aprovisionador). Cada método corre en su propia transacción con la empresa en el
  contexto (`context.Company`; null en los pasos por entorno); si lanza, el paquete queda *Failed* con el motivo y al
  reintentar no se repiten las empresas ya instaladas.
- Para sembrar datos basta `context.Data.Add(...)` las filas que hagan falta: `IDataContext.Add` asigna el `SystemId` al
  añadir (antes lo hacía el interceptor al guardar y dos filas nuevas chocaban en EF Core por la clave alternativa vacía).
  Las consultas ven lo recién añadido sin guardar a mano ([acceso a datos](#acceso-a-datos-ganchos-y-consultas)); un
  gancho de tabla que dependa de filas sembradas antes necesita que se hayan escrito, así que entre un lote y el siguiente
  se llama a `SaveChangesAsync`. Las extensiones de ejemplo Northwind siembran así sus datos (ver [ejemplos](samples.md)).
- Las **etiquetas de upgrade** (`dotfoundry.upgrade_tag`) marcan migraciones hechas: una migración marcada no se repite
  aunque la actualización se reintente o la versión vuelva atrás.

### Servicios y jobs

```csharp
public sealed class FabrikamStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IMileageService, MileageService>();
}

[Job("add-daily-mileage", Caption = "Add daily mileage", Cron = "0 3 * * *", MaxAttempts = 3, RerunDelaySeconds = 300)]   // PerCompany = true por defecto
[JobParameter("km", Description = "Kilometres added to each vehicle in service (100 if empty).")]
public sealed class AddDailyMileageJob : IJob
{
    public Task RunAsync(JobContext context) { /* context.Data, context.Company, context.Parameter("km") */ }
}
```

- `IExtensionStartup` registra los servicios de la extensión (`Microsoft.Extensions.DependencyInjection.Abstractions`
  es la única dependencia que añade `DotFoundry.Sdk`). Cada entorno tiene un contenedor por modelo
  (`ExtensionServiceProvider`) y cada ejecución de código de extensión (acción, suscriptor, job, paso de instalación)
  abre un ámbito en el que también se resuelven los de la plataforma: `IDataContext`, `ICurrentUser`, `IPermissions`,
  `ITenantContext`, `ICompanyContext`, `IEventPublisher`, `IJobScheduler`, `IJobQueue`, `ILogger<T>`, `TimeProvider`. Las acciones
  de página aceptan esos servicios como parámetros.
- `[Job]` + `IJob` declara un job (03/12/2026: todo pasa por la [cola de trabajos](job-queue.md) del entorno). Con
  `Cron` (cinco campos, UTC) la instalación crea una entrada recurrente por empresa (salvo `PerCompany = false`) que el
  administrador puede cambiar; `TimeoutMinutes`, `MaxAttempts`, `RerunDelaySeconds` y `Category` son los valores iniciales
  de las entradas, y `[JobParameter]` declara los parámetros. Una vez: `IJobScheduler.EnqueueAsync<TJob>(parámetros,
  empresa)` o `ScheduleAsync` con retraso; programar desde el código: `IJobQueue`. Cada ejecución es una transacción con la
  empresa fijada; `DF0054` para un `IJob` sin atributo, nombre repetido o cron inválido, `DF0260`–`DF0262` para
  parámetros, intentos y categoría.
- Solidez de los jobs: lo que se encola desde una acción o un suscriptor **se encola al confirmar** la transacción (si se
  revierte, no se encola nada) y **corre como quien lo encoló** o puso preparada la entrada, con sus permisos (si el
  usuario ya no existe, falla con un mensaje); las entradas de la instalación corren como el sistema. Una entrada **no se
  solapa** consigo misma (mientras está en proceso no se vuelve a tomar) y dos de la misma categoría tampoco.
  El tiempo máximo cancela una ejecución que se alarga y la deja fallida (`DF0386`); los intentos que quedan la reintentan.

### Llamadas a servicios externos

Una extensión llama a un servicio de fuera (cobros, un calendario, un transportista) con `IOutboundHttp`, nunca con un
`HttpClient` propio (la validación lo rechaza). Puede llamar a cualquier host público sin declararlo (16/12/2026):

```csharp
public sealed class Charges(IOutboundHttp http)
{
    public async Task<string> CreateAsync(StripeSetup setup, decimal amount)
    {
        using var client = http.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", setup.ApiKey);   // ApiKey: campo [Secret]
        var response = await client.PostAsync("https://api.stripe.com/v1/charges", …);
        …
    }
}
```

Solo HTTPS, nada de direcciones privadas, de loopback ni de metadatos de la nube (se comprueba en cada conexión, también
en las redirecciones; como mucho cinco redirecciones, nunca de HTTPS a HTTP), con tiempo y tamaño máximos y cada llamada
en el registro; lo rechazado es `OutboundRequestDeniedException` (`DF0126`). Ver
[seguridad](security.md#llamadas-salientes-de-las-extensiones).

`IHttpClientFactory` y los clientes tipados también funcionan; cada cliente sigue pasando por ese canal, sea cual sea el
manejador configurado:

```csharp
public sealed class Startup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services)
        => services.AddHttpClient<CarrierClient>(c => c.BaseAddress = new Uri("https://api.example.com/"));
}
```

### API de .NET que puede usar una extensión

El código de una extensión usa las API de .NET de una lista blanca ([seguridad](security.md#lista-blanca-de-api-de-las-extensiones)):
colecciones, LINQ, texto, JSON y XML sobre flujos, fechas, criptografía, `Task`/`Parallel`, `Regex` (con un tiempo
máximo por defecto de 2 s), flujos y las funciones de texto de `Path`, entre otras. Archivos, procesos, variables de
entorno, hilos, sockets, reflexión que invoca, código inseguro o nativo no están disponibles; el SDK da la alternativa
(`IFileStorage`, `ActionContext.Download`, `IOutboundHttp`, la cola de trabajos). El analizador lo avisa en el editor
(`DF0121`) y `dotnet dotfoundry check` compila y comprueba la extensión y las
bibliotecas que trae.

### Conjuntos de permisos en código

```csharp
[PermissionSet("FLEET", "Fleet management")]
public sealed class FleetPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions)
    {
        permissions.AllTables(TablePermission.All).AllPages();                            // lo de esta extensión
        permissions.Table<Customer>(TablePermission.Read).Page<CustomerList>().Page<CustomerCard>();
    }
}
```

Un conjunto también da permisos **indirectos** (03/12/2026): `permissions.Indirect<CustLedgerEntry>(TablePermission.Read |
TablePermission.Insert)` solo vale dentro del código que lo declara con `[IndirectPermission]`:

```csharp
[IndirectPermission<CustLedgerEntry>(TablePermission.Insert | TablePermission.Read)]
[PageAction("Post", Area = ActionArea.Process)]
public async Task PostAsync(ActionContext<SalesInvoice> context, IDataContext data) { … }
```

El código de una extensión lee y escribe con los permisos de quien actúa más esos indirectos (acciones, suscriptores, jobs
y ganchos de tabla; `[IndirectPermission]` en la clase vale para todos sus métodos y en una tabla para sus ganchos); los
pasos de instalación y actualización lo pueden todo. Detalle en [seguridad](security.md#permisos-en-el-código).

Al instalar o actualizar la extensión, el conjunto aparece en la página **Permission sets** como **del sistema** (no se edita
ni se borra a mano; una versión nueva lo actualiza en sitio) y el administrador lo asigna a roles. `AllTables`/`AllPages`
abarcan las tablas (también las compañeras) y páginas de la propia extensión; una tabla o página que no existe es `DF0055`.
Un conjunto creado a mano con el mismo código no se toca (queda avisado en el registro).

## Asistentes (`WizardPage<T>`)

Un asistente (03/12/2026, punto 4.5 del repaso) guía al usuario por pasos con campos y texto, y nada se escribe hasta el
último botón. El estado es una fila de una **tabla virtual sin origen** (`[Table("…", Type = TableType.Virtual)]` sin
`TableSource`; `DF0220`): vive en el circuito, nace con los valores de C# de la clase (y los de `OpenNew` si se abrió desde
una acción) y cada campo se valida al salir de él como en la ficha (`OnValidate`, relaciones, propiedades de campo).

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

Un diario (03/12/2026, punto 4.5 del repaso) es una lista que siempre está en edición: las líneas de un **lote** se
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
- **Runtime**: `DotFoundry.Runtime/Pages/WorksheetService` (`BatchesAsync`, `Filters`, `Prepare`, `LastBatchAsync`,
  `RememberAsync`) y `ActionTarget.Batch`/`BatchKey` de `PageActionRunner`; la interfaz es `ListView` en modo diario.

Muestra: «Time Journal» y «Time Journal Batches» en Northwind.Projects 1.2 («Post» crea partes de horas); pruebas
`WizardsAndWorksheetsTests`, recorrido `tests/e2e/worksheet.mjs`.

## Diagramas (`DiagramPage<T>`)

Una página de diagrama (10/10/2026) pinta las filas de una tabla como nodos y las relaciones entre ellas como
flechas, con [Z.Blazor.Diagrams](https://github.com/Blazor-Diagrams/Blazor.Diagrams) (MIT) como motor del lienzo. Se
declara como cualquier otra página: la extensión solo referencia `DotFoundry.Sdk`, y el nodo se pinta con componentes
de Blueprint (`BbItem` con icono, título, subtítulo, insignias y los campos elegidos; la etiqueta de un enlace es un
`BbBadge`). Todo lo que se ve y lo que puede hacer el usuario se declara en el `Build` (11/10/2026): qué muestra
cada nodo y con qué forma, cómo se pintan las flechas, cómo se colocan los nodos y con cuánto aire, el zoom y los permisos.

```csharp
[Page(UsageCategory.Lists), Caption("Customer Network")]
public class CustomerNetworkDiagram : DiagramPage<Customer>
{
    protected override void Build(DiagramBuilder<Customer> diagram)
    {
        // El nodo
        diagram.Title(c => c.Name);                                   // obligatorio: el texto del nodo
        diagram.Subtitle(c => c.No);                                  // en pequeño bajo el título
        diagram.Icon(Icon.Building2);
        diagram.Badge(c => c.Status);                                 // insignia en la cabecera, con el [Style] del valor
        diagram.Accent(c => c.Status);                                // franja e icono con el color del [Style] del valor
        diagram.Field(c => c.Kind);                                   // líneas del nodo, siempre de solo lectura
        diagram.Field(c => c.Balance).Format("N2");
        diagram.NodeSize(DiagramNodeSize.Medium);                     // Compact (12 rem) | Medium (16 rem) | Wide (20 rem)
        diagram.NodeShape(DiagramNodeShape.Card);                     // Card | Rounded | Plain

        // Las flechas
        diagram.Links<CustomerLink>(l => l.FromNo, l => l.ToNo)       // una flecha por fila de la tabla de enlaces
            .Label<CustomerLink, CustomerLinkKind>(l => l.Kind)       // etiqueta sobre la flecha
            .Style<CustomerLink, CustomerLinkKind>(l => l.Kind)       // color de la flecha por el [Style] del valor
            .Line(DiagramLine.Orthogonal)                             // Orthogonal | Straight | Curved
            .Arrows(DiagramArrows.Forward)                            // None | Forward | Both  (Directed(false) = None)
            .Width(2)                                                 // grosor del trazo, de 1 a 6
            .Labels(true)                                             // false: sin etiqueta aunque haya Label
            .CardPage<CustomerLinkCard>();                            // doble clic en la flecha abre su ficha
        diagram.CardPage<CustomerCard>();                             // doble clic en el nodo navega a su ficha
        diagram.OrderBy(c => c.No);

        // La colocación y el lienzo
        diagram.Arrangement(DiagramArrangement.Layered);              // Layered (por los enlaces) | Grid
        diagram.Direction(DiagramDirection.LeftToRight);              // LeftToRight | TopToBottom (un organigrama)
        diagram.Spacing(betweenNodes: 56, betweenLayers: 160);        // píxeles sin zoom (los valores por defecto)
        diagram.Margin(64);                                           // alrededor del conjunto al encuadrar
        diagram.Zoom(DiagramZoom.Fit, min: 0.2, max: 2);              // Fit (encuadrar, sin ampliar) | Natural (100 %)
        diagram.MaxNodes(100);                                        // 200 por defecto, 1000 como máximo

        // Lo que puede hacer el usuario
        diagram.Movable();                                            // arrastrar nodos (se guarda); false: fijos y sin «Arrange»
        diagram.Zoomable();                                           // false: zoom fijo
        diagram.MultiSelect();                                        // false: un nodo cada vez, sin caja de selección
        diagram.Editable(create: true, delete: true);                 // crear enlaces arrastrando y borrar el seleccionado
        diagram.FactBox<CustomerDetailsFactBox>();
    }
}
```

- **Nodos**: las filas de la tabla, con `Where(...)` como filtros fijos y `OrderBy(...)`. Se cargan como máximo `MaxNodes`
  (la cabecera avisa de cuántas quedan fuera). `Key(...)` es el campo con el que los enlaces apuntan al nodo; si la tabla
  tiene una sola clave de negocio no hace falta declararlo. `Title` es obligatorio; `Subtitle`, `Badge` (tantos como se
  quiera) y `Field` son opcionales. `Accent` colorea la franja izquierda y el icono según el `FieldStyle` del valor: el
  `[Style]` del miembro del enumerado, o favorable/subordinado en un booleano; los colores son las variables del tema
  (principal, éxito, aviso, peligro, información), así siguen al modo oscuro.
- **Enlaces**: `Links<TLink>(from, to)` sobre una tabla de enlaces cuyos dos campos tienen el tipo de la clave del nodo
  (lo normal es que lleven `[TableRelation]`), o `Parent(c => c.ParentNo)` para un árbol sobre la propia tabla. `Line`,
  `Arrows`, `Width`, `Labels` y `Style` (color por el `FieldStyle` del valor de un campo de la fila de enlace) deciden el
  aspecto de la flecha; sin declarar nada, en ángulo recto, con punta en el destino, grosor 2, etiqueta y el color
  atenuado del tema.
- **Posiciones**: al cargar, los nodos se colocan por capas siguiendo las flechas (`Layered`, orden topológico; los ciclos
  se cortan; las capas se centran entre sí) o en rejilla (`Grid`), en el sentido de `Direction` y con la separación de
  `Spacing` (el tamaño con el que se cuenta cada nodo sale de `NodeSize` y de cuántas líneas muestra). Arrastrar un nodo
  guarda su posición por empresa en la tabla de sistema `dotfoundry.diagram_layout` (diagrama, nodo, x, y) y se respeta en
  las cargas siguientes; **Arrange** olvida las posiciones guardadas y vuelve a colocar. **Fit** encuadra todos los
  nodos con el `Margin` declarado, sin ampliar por encima del tamaño natural (`Zoom(Natural)` abre al 100 %, centrado).
- **Selección y acciones**: un clic selecciona (Shift para varios; la caja de selección arrastrando sobre el fondo,
  salvo con `MultiSelect(false)`) y los FactBoxes siguen al nodo en curso; las `[PageAction]` de la página corren sobre
  los nodos seleccionados, como en una lista. **Open** y el doble clic navegan a la ficha (atrás vuelve al diagrama).
- **Editable**: con una tabla de enlaces, `Editable(create: true)` y permiso de inserción sobre ella, el nodo
  seleccionado muestra un asa a su derecha; arrastrarla hasta otro nodo inserta una fila (`OnInsert` de la tabla de
  enlaces puede rechazarla, por ejemplo un enlace a sí mismo). Con `Editable(delete: true)` y permiso de borrado,
  **Delete link** o Suprimir borra la fila del enlace seleccionado. `Editable()` es las dos cosas. Los nodos nunca se
  borran desde el diagrama: eso se hace desde su ficha o su lista. `Movable(false)` deja los nodos fijos.
- **Filtros en la dirección** (19/10/2026): como una lista, `/customer-network?No=C0001|C0002` pinta solo esos nodos (y las
  flechas entre ellos), sumados a los `Where` del diagrama. Así se enseña el diagrama de un solo registro: una acción lo
  abre con `context.OpenFiltered<TDiagrama>(…)` (por ejemplo, el flujo de un solo documento).
- **Permisos**: los nodos exigen leer la tabla; sin lectura sobre la tabla de enlaces el diagrama sale sin flechas; sin
  inserción, sin asa; sin borrado, sin **Delete link**.
- **Validación** (`MetadataCompiler`): `DF0060` el título, el subtítulo, una insignia, un campo, el campo de color o un
  filtro no es un campo de la tabla, o no hay clave con la que enlazar; `DF0061` la tabla de enlaces no está instalada,
  sus campos origen/destino (o el campo padre) no tienen el tipo de la clave, o la etiqueta o el campo de color no son
  campos suyos.

Es la única hoja de estilos ajena a Blueprint que carga la aplicación: `_content/Z.Blazor.Diagrams/style.min.css` es la
estructural del lienzo (posicionamiento de capas, nodos y enlaces, sin colores ni tipografía) y hace falta para que el
diagrama funcione; su tema por defecto (`default.styles.css`) no se carga. Junto a su `script.min.js` se carga
`_content/DotFoundry.UI/js/diagrams.js`, un remiendo de pocas líneas sobre sus observadores de tamaño (recoge el error de la
llamada a .NET cuando el nodo ya se ha quitado, que la librería deja escapar a la consola). Colores de las flechas, de las
franjas y de la selección salen de las variables del tema (`--primary`, `--alert-success`, `--alert-warning`,
`--destructive`, `--alert-info`, `--muted-foreground`), así el modo oscuro funciona sin más.

## Calendario, kanban y Gantt

Tres tipos de página más (15/10/2026, punto 5 del plan SaaS) que pintan las filas de una tabla sin escribir Razor, con
componentes de Blueprint: `CalendarPage<T>` (el Scheduler), `KanbanPage<T>` (listas Sortable conectadas) y
`GanttPage<T>` (el Gantt). Se declaran como el diagrama y comparten lo básico del `PlanningBuilder`:

| Método | Qué hace |
| --- | --- |
| `Title(x => x.Campo)` | Obligatorio: el texto de cada cita, tarjeta o tarea |
| `Field(...)` | Campos que se enseñan con el título (de solo lectura, con su control; devuelve el `FieldBuilder`) |
| `Color(x => x.Estado)` | Color por el `FieldStyle` del valor (el `[Style]` del miembro del enumerado; en un booleano, favorable si es cierto) |
| `Where(campo, "filtro")` / `Where(campo, operador, valor)` | Filtros fijos (los de la dirección se suman) |
| `OrderBy(...)`, `MaxRows(n)` | Orden y máximo de filas (200 por defecto, 1000 como mucho); no se paginan |
| `Editable(false)` | Solo lectura: no se arrastra nada; la ficha sigue abriéndose |
| `CardPage<TFicha>()`, `FactBox<TParte>()` | La ficha de «Open» y del doble clic (por defecto, la primera de la tabla) y FactBoxes que siguen a la selección |

Arrastrar **guarda como la ficha**: `PlanningService.ChangeAsync` lee la fila con su versión, valida cada campo que cambia
(`OnValidate`, `OnValidateAsync` con `IDataContext` y los suscriptores `OnAfterValidate`) y la guarda con
`OnModify`/`OnBeforeModify`. Si algo lo rechaza, la fila no cambia, la vista vuelve a como estaba y el error se enseña
arriba. Hace falta permiso de modificar la tabla (sin él, todo es de solo lectura) y de ejecutar la página.

### Calendario

```csharp
[Page(UsageCategory.Tasks), Caption("Booking Calendar")]
public class BookingCalendar : CalendarPage<Booking>
{
    protected override void Build(CalendarBuilder<Booking> calendar)
    {
        calendar.Start(b => b.Date, b => b.StartTime).End(b => b.EndTime);  // día y hora aparte; o Start(b => b.StartsAt)
        calendar.Title(b => b.CustomerName).Color(b => b.Status).Resource(b => b.ResourceCode);
        calendar.Field(b => b.ServiceName);
        calendar.Where(b => b.Status, Booking.ActiveFilter);
        calendar.View(CalendarView.Week).Hours(7, 21).Slots(15);           // Day | Week | WorkWeek | Month
        calendar.CardPage<BookingCard>();
    }
}
```

- **Inicio**: un `DateTime`, `DateTimeOffset` o `DateOnly` (una cita de día entero), o un `DateOnly` y un `TimeOnly` con
  `Start(día, hora)`. **Fin**: `End(...)` del mismo tipo (un `TimeOnly` si la hora va aparte; un `DateOnly` cuenta el día
  entero) o `Duration(x => x.Minutos)` en un `int`; sin ninguno, un hueco. Las horas son UTC, como las guarda la
  plataforma.
- **Recurso** (opcional): un carril por recurso con su filtro. Salen de la tabla relacionada (con su `DisplayField`) si
  el campo tiene `[TableRelation]`, de los miembros si es un enumerado, o de los valores de las citas.
- **Arrastrar** una cita la mueve de hora, de día o de recurso; **estirarla** cambia el fin (o la duración). El doble
  clic abre el editor del Scheduler con la cita, «Open card» y, si se puede editar, título, horas y recurso; **Delete**
  la borra (con permiso de borrar). En un hueco vacío, el editor ofrece «Open new card»: la ficha nueva con el día, la
  hora y el recurso puestos (`?Date=…&StartTime=…`); «New» de la barra abre la ficha vacía.
- Se leen las citas de lo que se ve (el día, la semana de lunes a domingo o las seis semanas del mes).
- `DF0089`: el título, un campo, el color, un filtro o el recurso no son campos de la tabla, el inicio no es una fecha,
  el fin no tiene el tipo del inicio o la duración no es `int`.

### Kanban

```csharp
[Page(UsageCategory.Tasks), Caption("Task Board")]
public class TaskBoard : KanbanPage<ProjectTask>
{
    protected override void Build(KanbanBuilder<ProjectTask> board)
    {
        board.Column(t => t.State).Order(t => t.BoardOrder).Limit(TaskState.Review, 5);
        board.Title(t => t.Title).Subtitle(t => t.ProjectName);
        board.Field(t => t.Assignee);
        board.Badge(t => t.Priority);                                   // insignia a la derecha de la tarjeta
        board.Color(t => t.Priority);
        board.CardPage<TaskCard>();
    }
}
```

- **Columnas**: los miembros del enumerado (con su `[Caption]` y el color de su `[Style]`) o las filas de la tabla
  relacionada si el campo tiene `[TableRelation]`; `Columns(TaskState.ToDo, TaskState.Done)` elige cuáles y en qué
  orden. Cada columna lee como mucho `MaxRows` tarjetas y enseña el total.
- **Soltar** una tarjeta en otra columna valida y guarda ese campo; `Limit(columna, n)` rechaza la que llenaría la
  columna (la cabecera enseña `total / límite` y se pone en rojo al llegar).
- **Orden** (opcional): un campo `int`; con él, arrastrar dentro de la columna reordena y la columna de destino se
  renumera 10, 20, 30… Sin él, las tarjetas van por el `OrderBy` de la página y no se reordenan a mano.
- Clic selecciona (FactBoxes, acciones de página), doble clic abre la ficha.
- `DF0090`: la columna no es un enumerado ni tiene `[TableRelation]`, o es calculada; una columna o un límite no son
  valores del enumerado; el orden no es `int`.

### Gantt

```csharp
[Page(UsageCategory.ReportsAndAnalysis), Caption("Project Plan")]
public class ProjectGantt : GanttPage<ProjectTask>
{
    protected override void Build(GanttBuilder<ProjectTask> gantt)
    {
        gantt.Start(t => t.StartDate).End(t => t.DueDate).Progress(t => t.PercentComplete);
        gantt.Title(t => t.Title).Color(t => t.State);
        gantt.Field(t => t.Assignee);                                   // una columna más en la lista de tareas
        gantt.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo);
        gantt.Scale(GanttScale.Week).Editable(dates: true, links: true);
        gantt.CardPage<TaskCard>();
    }
}
```

- **Barras**: de `Start` a `End` (fechas del mismo tipo; un `DateOnly` de fin cuenta el día entero). Con una sola de las
  dos, un hito; sin ninguna, la fila no sale. `Progress` es un porcentaje (0–100) en un campo numérico.
- **Árbol**: `Parent(x => x.Padre)` sobre la clave de la tarea. **Dependencias**: `Links<TLink>(origen, destino)` sobre
  una tabla de enlaces cuyos campos tienen el tipo de la clave (`Key(...)` o la clave de negocio de un solo campo).
- **Arrastrar** una barra la mueve; sus bordes cambian inicio o fin; el rombo, el avance. `Editable(dates, links)`:
  con `links`, arrastrar de una barra a otra inserta la dependencia (su `OnInsert` y los suscriptores pueden
  rechazarla) y una flecha seleccionada se borra con **Delete dependency** (con permisos de insertar y borrar en la
  tabla de enlaces).
- La barra de herramientas del Gantt cambia la escala (hora a año; `Scale` es la inicial: Day, Week, Month o Quarter) y
  pliega el árbol; la línea de hoy y los fines de semana sombreados vienen activados.
- `DF0091`: inicio y fin no son fechas del mismo tipo, el avance no es numérico, hay padre o dependencias sin una clave
  con la que enlazar, o el padre o los campos de la tabla de dependencias no tienen el tipo de la clave.

Las tres tienen dirección de lista (`/booking-calendar`, `/task-board`) con los filtros en la query, salen en Ctrl+K con
su categoría de uso y aceptan `[PageAction]` (sobre la fila seleccionada), también desde un `[ExtendsPage]`. No hay calles
(swimlanes) en el kanban ni citas periódicas en el calendario. Muestras en Bookings, CRM y Projects; recorrido
`tests/e2e/planning.mjs`.
