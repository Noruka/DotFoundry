# Controles y layouts de Blazor Blueprint en las páginas

[English](../components.md) · **Español**

Una página declara **qué** campo se muestra y la plataforma elige **con qué** componente de Blazor Blueprint se pinta
(10/10/2026). El desarrollador de una extensión no escribe Razor: elige un control con `.Control(FieldControl.X)`
cuando no le vale el que toca por el tipo .NET, y le da opciones con `.Range(...)`, `.Mask(...)`, `.Help(...)`,
`.Placeholder(...)`, `.Importance(...)`, `.FullWidth()` o `.Style(...)`. Todo se valida al compilar los metadatos:
un control que no sirve para el tipo del campo es `DF0040`; unas opciones incoherentes, `DF0041`.

Este documento es el inventario de la librería (Blazor Blueprint 4.1.0, consultado con su MCP) frente a lo que la
plataforma pinta: lo que ya se usaba, lo añadido el 10/10/2026 y lo que se deja fuera, con el porqué.

## Control por defecto

Sin `Control(...)`, el tipo .NET del campo decide (`FieldControls.Default`):

| Tipo .NET | Control | Componente |
|---|---|---|
| `string` | `Text` | `BbInput` |
| `bool` | `Switch` | `BbSwitch` |
| enumerado | `Select` | `BbSelect` |
| enumerado `[Flags]` | `MultiSelect` | `BbMultiSelect` (un bit por opción) |
| `int`, `long`, `short`, `decimal`, `double`, `float` | `Number` | `BbNumericInput` (o `BbInput` numérico si admite vacío) |
| `DateOnly` | `Date` | `BbDateInput` |
| `DateTime`, `DateTimeOffset` | `Date` | `BbDateTimePicker` |
| `TimeOnly` | `Time` | `BbTimeInput` (24 h) |
| `byte[]` | `File` | `BbFileUpload` |
| `Guid?` con `[Media]` | `File` | `BbFileUpload` que sube al almacenamiento del entorno |
| campo con `[TableRelation]` | `Lookup` | `BbCombobox` con búsqueda paginada |
| campo con `.Style(...)` | `Badge` | `BbBadge` de solo lectura |

Un enumerado cuyos miembros llevan `[Style(FieldStyle.X)]` se muestra como insignia en listas y FactBoxes sin pedirlo
(en la ficha sigue siendo editable con el control que toque). Lo mismo un [enumerado extensible](extensions.md#enumerados-extensibles):
las opciones de `Select`, `Radio` y `ToggleGroup` son los valores del entorno (también los que añaden otras extensiones),
sin los obsoletos, y un valor guardado que ya no se puede elegir se enseña como una opción más.

## Controles

Cada `FieldControl` y los tipos que admite. En una **lista** o un **FactBox** el valor se pinta de solo lectura con
`FieldValue` (insignia, estrellas, enlace, barra…); en la **ficha**, con el editor.

| `FieldControl` | Tipos | Ficha | Lista / FactBox | Notas |
|---|---|---|---|---|
| `Text` | cualquiera | `BbInput` (con `maxlength` de `[MaxLength]`) | texto | |
| `Textarea` | `string` | `BbTextarea` con contador si hay `[MaxLength]` | primera línea | ocupa todo el ancho |
| `Number` | numéricos | `BbNumericInput` con `Min`/`Max` de `[MinValue]`/`[MaxValue]` | texto alineado a la derecha | `Format("N2")`; sin él, el de `[DecimalPlaces]` |
| `Currency` | numéricos | `BbCurrencyInput` | texto | |
| `Stepper` | enteros, `decimal`, `double` | `BbNumericInput` con botones ± | texto | `Range(min, max, step)` |
| `Slider` | numéricos | `BbSlider` con el valor al lado | texto | `Range(min, max, step)`; teclado: flechas, PageUp/Down |
| `Rating` | enteros, `double`, `decimal` | `BbRating` | `BbRating` de solo lectura | `Range(0, max)` da el número de estrellas (5 por defecto) |
| `Progress` | numéricos | `BbProgress` (no se edita) | `BbProgress` | `Range(0, max)` da el máximo (100 por defecto) |
| `Date` | fechas | `BbDateInput` / `BbDateTimePicker` | texto | |
| `Time` | `TimeOnly` | `BbTimeInput` | texto | |
| `Switch` | `bool` | `BbSwitch` | Yes / No | |
| `Checkbox` | `bool` | `BbCheckbox` | `BbCheckbox` deshabilitada | |
| `Select` | enumerado | `BbSelect` | caption del valor | `[Caption]` en los miembros del enumerado |
| `Radio` | enumerado | `BbRadioGroup` | caption | para pocas opciones |
| `ToggleGroup` | enumerado | `BbToggleGroup` (una opción) | caption | botones de estado |
| `MultiSelect` | enumerado `[Flags]` | `BbMultiSelect` | una insignia por bit | se guarda como entero |
| `Tags` | `string` | `BbTagInput` | una insignia por etiqueta | se guarda separado por comas |
| `Lookup` | con `[TableRelation]` | `BbCombobox` | texto | |
| `Color` | `string` | `BbColorPicker` | texto (`#RRGGBB`) | un campo opcional sin color dice «Not set» y *Clear* lo vacía |
| `Masked` | `string` | `BbMaskedInput` | texto | obliga a `Mask("999 999 999")`: `9` dígito, `A` letra, `*` cualquiera |
| `Email` | `string` | `BbInput` de tipo e-mail | `BbLink` `mailto:` | |
| `Url` | `string` | `BbInput` de tipo URL | `BbLink` en pestaña nueva | |
| `Phone` | `string` | `BbInput` de tipo teléfono | `BbLink` `tel:` | |
| `Password` | `string` | `BbInput` de tipo contraseña | puntos | |
| `RichText` | `string` | `BbRichTextEditor` (HTML saneado) | texto sin etiquetas | todo el ancho |
| `Markdown` | `string` | `BbMarkdownEditor` | primera línea | todo el ancho |
| `File` | `byte[]` o `[Media]` | `BbFileUpload` (un archivo; el valor son sus bytes, o en `[Media]` el id del archivo guardado) + *Remove* | tamaño, o enlace de descarga con el nombre | 10 MB en `byte[]`; en `[Media]`, `Storage:MaxFileSize` (50 MB) |
| `Image` | `byte[]`, `string` (URL) o `[Media]` | `BbFileUpload` con vista previa `BbImage`, o cuadro de URL | miniatura `BbImage` (en `[Media]`, servida por `/files/{id}`) | |
| `Preview` | `[Media]` | `BbFileUpload` + *Remove* y, debajo, el visor del archivo (`Shared/FilePreview`: PDF en el visor del navegador, imagen con `BbImage`) | enlace de descarga en una celda; el visor en un FactBox | 13/11/2026; en otro tipo es `DF0322` |
| `Badge` | cualquiera | `BbBadge` (no se edita) | `BbBadge` | estilo de `.Style(...)` o del `[Style]` del miembro |
| `Barcode` | `string` | `BbBarcode` (no se edita) | `BbBarcode` pequeño | `Format("Ean13")` elige la simbología; Code 128 por defecto |
| `QrCode` | `string` | `BbQrCode` (no se edita) | `BbQrCode` pequeño | |

Los controles que no se editan (`Badge`, `Progress`, `Barcode`, `QrCode`) sirven para campos calculados, claves o
cualquier valor que se quiera enseñar sin dejar cambiarlo.

### Estilos (`FieldStyle`)

Estilos: `Standard`, `StandardAccent`, `Strong`, `Favorable`, `Unfavorable`, `Attention`,
`Ambiguous`, `Subordinate`, cada uno con su variante de `BbBadge`. Tres formas de darlo:

```csharp
public enum CustomerKind { [Style(FieldStyle.Favorable)] Company, [Style(FieldStyle.Ambiguous)] Person }   // un enum de C#
[Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);                       // un valor de un ExtensibleEnum

list.Column(c => c.Status).Control(FieldControl.Badge);                       // el [Style] de cada valor
g.Field(c => c.Balance).Style(FieldStyle.Strong);                             // fijo
list.Column(c => c.Balance).Style<Customer>(c => c.Balance > c.CreditLimit ? FieldStyle.Unfavorable : FieldStyle.Standard); // calculado
```

### Otras opciones de campo

Las [propiedades de campo](data.md#propiedades-de-campo) de la tabla llegan solas a los controles: `[MaxLength]` va como
atributo `maxlength` del `<input>` de `BbInput` (por su `AdditionalAttributes`, documentado como «additional HTML
attributes to apply to the input element»: Blueprint 4.1.0 no tiene parámetro propio) y como `MaxLength` de
`BbTextarea`; `[MinValue]`/`[MaxValue]` como `Min`/`Max` de `BbNumericInput` (y del contador, si la página no da
`Range`; con mínimo 0 o más no admite negativos); `[DecimalPlaces]` da el formato del numérico (`0.00###`) y el de
`FieldValue` (`#,##0.00###`) cuando la página no pone `Format`; `[BlankZero]` pinta vacío el 0 en `FieldValue`. Lo que el
control no impide lo rechaza el servidor y el error sale bajo el campo.

- `.Help("…")`: texto bajo el control (`BbFieldDescription`).
- `.Placeholder("…")`: texto del control vacío.
- `.Importance(Importance.Promoted)`: en una ficha con FastTabs, el valor se resume en la cabecera del grupo plegado.
  `Importance.Additional`: el campo va bajo *Show more* (`BbCollapsible`).
- `.Visible((T r) => …)` y `.Editable((T r) => …)`: el campo depende de la fila; y
  `Variable(() => X)` pinta una variable de página de solo lectura. Ver
  [extensions.md, «Páginas dinámicas»](extensions.md#páginas-dinámicas-visible-editable-y-variables-por-fila).
- `.FullWidth()`: el campo ocupa las dos columnas del grupo.
- `[PageAction(..., Tooltip = "…")]`: el botón de la acción lleva un `BbTooltip`.

## Layouts de la ficha

`card.Layout(CardLayout.X)` decide cómo se colocan los grupos:

- **`Cards`** (por defecto): una tarjeta por grupo, apiladas. Cada una se pliega y despliega pulsando su título o la flecha
  de la derecha (`Shared/FoldableCard`, sobre `BbCollapsible`), igual que un FastTab; el resto de la cabecera no la
  pliega. Plegada, sus campos no se montan.
- **`FastTabs`**: un `BbCollapsible` por grupo dentro de una sola tarjeta. Cada grupo se pliega y despliega pulsando su
  título o la flecha (no el resto de la cabecera); plegado, su
  cabecera resume los campos `Promoted`. Un grupo declarado `.Collapsed()` llega plegado y no monta sus editores hasta abrirse.
- **`Tabs`**: `BbTabs` con una pestaña por grupo (responsivas: se convierten en desplegable si no caben).

Opciones de grupo: `.Description("…")` (texto bajo el título), `.Columns(1)` (una sola
columna) y `.Collapsed()` (llega plegado, en `Cards` y en `FastTabs`).

El estado de plegado de cada grupo y de cada subpágina se recuerda por página mientras dura el circuito (`Services/CardFolds`):
al volver a la ficha desde la propia aplicación queda como se dejó. No se guarda en la base de datos: al recargar la página
vuelve al estado inicial.

```csharp
card.Layout(CardLayout.FastTabs);
card.Group("General", g =>
{
    g.Description("Identification and how to reach the customer.");
    g.Field(c => c.Name).Importance(Importance.Promoted);
    g.Field(c => c.Status).Control(FieldControl.ToggleGroup).Importance(Importance.Promoted);
    g.Field(c => c.Phone).Control(FieldControl.Masked).Mask("999 999 999").Help("Nine digits.");
    g.Field(c => c.Blocked).Importance(Importance.Additional);
});
card.Group("Notes", g => { g.Columns(1).Collapsed(); g.Field(c => c.Notes).Control(FieldControl.RichText); });
```

La muestra `Acme.Customers` usa todo esto: `CustomerCard` (FastTabs), `CustomerTabsCard` (pestañas, con Markdown),
`CustomerList` (insignias, estrellas, enlaces) y `CustomerDetailsFactBox` (progreso, código de barras, QR).

## Inventario de la librería

Lo que Blazor Blueprint 4.1.0 ofrece (201 componentes) frente a lo que la plataforma usa.

### Ya se usaba antes del 10/10/2026

Shell y navegación: `BbCommand` (Ctrl+K), `BbBreadcrumb`, `BbDropdownMenu`, `BbButtonGroup`,
`BbButton`, `BbAvatar`, `BbToast`, `BbDialog`/`BbAlertDialog`, `BbCollapsible` (paneles), `BbTheme`. Datos: `BbDataGrid`
(paginado y virtualizado, filtros, selección), `BbDashboardGrid` (Role Centers), `BbChart`, `BbItemGroup`/`BbItem` (FactBoxes
y widgets), `BbEmpty`, `BbSpinner`, `BbSkeleton`, `BbBadge`, `BbCard`, `BbAlert`, `BbTypography*`. Formularios: `BbField*`,
`BbInput`, `BbTextarea`, `BbNumericInput`, `BbCurrencyInput`, `BbSelect`, `BbCombobox`, `BbSwitch`, `BbDateInput`,
`BbDateTimePicker`.

### Añadido el 10/10/2026

`BbTimeInput`, `BbNumericInput` con botones, `BbSlider`, `BbRating`, `BbCheckbox`, `BbRadioGroup`, `BbToggleGroup`,
`BbMultiSelect`, `BbTagInput`, `BbColorPicker`, `BbMaskedInput`, `BbInput` de e-mail / URL / teléfono / contraseña,
`BbRichTextEditor`, `BbMarkdownEditor`, `BbFileUpload`, `BbImage`, `BbBadge` con estilos, `BbProgress`, `BbBarcode`,
`BbQrCode`, `BbLink`, `BbTabs`, `BbCollapsible` (*Show more*, FastTabs, y los grupos y subpáginas plegables), `BbCardDescription`,
`BbFieldDescription` (ayuda), `BbTooltip` (acciones).

### Añadido el 03/12/2026

`BbStepper`/`BbStep` en los asistentes (`Pages/WizardView`, controlado con `ActiveStep`/`ActiveStepChanged`, vertical
con seis pasos o más) y `BbSelect` como selector de lote de los diarios en la barra de acciones. `BbWizard` no se usa: el
estado del asistente es una fila de tabla virtual editada con `FieldEditor`, no un formulario de Blueprint.

### Se deja fuera, y por qué

| Componente | Motivo |
|---|---|
| `BbDateRangePicker`, `BbRangeSlider` | Un rango son dos campos de la tabla. Se puede añadir como control sobre un par de propiedades cuando haga falta. |
| `BbCascader`, `BbTreeSelect`, `BbTreeView` | Necesitan datos jerárquicos que las tablas no declaran todavía (una relación padre-hijo). |
| `BbInputOTP`, `BbSignature`, `BbPinInput` | Casos de flujo (inicio de sesión, firma), no de campo de tabla. |
| `BbCheckboxGroup` | Lo cubre `MultiSelect` sobre un `[Flags]`; con muchas opciones el selector múltiple es más compacto. |
| `BbQuantityStepper` | Es un contador con mínimo 1 para carritos; `Stepper` con `Range` lo cubre. |
| `BbAutocomplete` | El `Lookup` sobre `[TableRelation]` ya busca en el servidor; el autocompletado libre sobre texto queda para cuando haya un origen de sugerencias declarable. |
| `BbCalendar`, `BbTimeline`, `BbKanban`, `BbGantt`, `BbScheduler`, `BbMap` | Son vistas de página, no controles de campo; irían como nuevos tipos de página (como `ListPage`). El primero de esos tipos es `DiagramPage<T>` (10/10/2026): Blueprint no trae diagrama, así que el lienzo es Z.Blazor.Diagrams y los nodos son `BbItem`; ver `extensions.md`, «Diagramas». |
| `BbChart` en campos, `BbSparkline` | Un gráfico por celda necesita series, no un valor. Los gráficos viven en los widgets del Role Center. |
| `BbCarousel`, `BbGallery`, `BbVideo`, `BbAudio` | Varios archivos por registro: pide una tabla de adjuntos (relación 1-N), fuera de este alcance. |
| `BbEditor` de código, `BbJsonViewer` | Sin caso en un ERP de momento; `RichText`/`Markdown` cubren el texto largo. |
| `BbWizard`, `BbDrawer`, `BbPopover`, `BbHoverCard`, `BbContextMenu` | Patrones de interacción de página; se usarán desde las acciones y los asistentes, no desde la declaración de campos. |
| `BbNotificationBadge`, `BbKbd`, `BbMarquee`, `BbAspectRatio`, `BbResizable`, `BbScrollArea` … | Decoración o utilidades de layout sin equivalente declarativo. |

La lista completa está en el MCP de Blueprint (`list_components`); cualquier componente que se añada entra por el
mismo camino: un valor en `FieldControl`, los tipos que admite en `FieldControls.Accepts`, su editor en
`FieldEditor.razor`, su versión de solo lectura en `FieldValue.razor`, una fila en esta tabla y un campo en la muestra.
