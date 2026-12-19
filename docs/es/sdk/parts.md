# Subpáginas, FactBoxes y páginas compuestas

[English](../../sdk/parts.md) · **Español**

Una página puede colocar otras dentro:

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
  caja de texto con la sintaxis de filtros (ver [Filtros](lists.md#filtros)).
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

## Páginas compuestas: zonas y elementos con nombre

La disposición de una lista o una ficha es un **árbol de elementos con nombre** repartido en tres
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
