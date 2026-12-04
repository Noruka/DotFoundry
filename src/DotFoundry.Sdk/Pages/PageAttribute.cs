namespace DotFoundry.Pages;

/// <summary>
/// Marca una clase como página. Su identidad es el nombre completo del tipo; no hay ids numéricos. La categoría de uso
/// decide si la página aparece en el buscador (Ctrl+K) y en qué grupo
/// (Shiruka, 10/10/2026): sin categoría no se busca, aunque se siga abriendo desde otras páginas (una ficha desde su lista).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PageAttribute(UsageCategory category = UsageCategory.None) : Attribute
{
    public UsageCategory Category { get; } = category;

    /// <summary>
    /// Inserción diferida: la fila nueva no se inserta al completar su clave
    /// sino al salir de ella. En una lista o subpágina de lista (Shiruka, 11/10/2026), «New» añade una línea vacía en el
    /// propio grid en vez de abrir la ficha; el usuario la rellena celda a celda y la fila se inserta al salir de la línea
    /// (pasar a otra fila, otra línea nueva, dejar de editar o salir de la página); la lista debe mostrar editables los
    /// campos de la clave que no sean autoincrementales ni lleguen por el enlace de la subpágina (<c>DF0071</c>). En una
    /// ficha (Shiruka, 17/10/2026), el registro nuevo se inserta al salir de la página o cuando una subpágina lo necesita
    /// (añadir la primera línea). Por defecto no: una lista abre la ficha con «New» y una ficha
    /// inserta en cuanto la clave está completa. Solo en <c>ListPage</c>, <c>ListPartPage</c> y <c>CardPage</c>.
    /// </summary>
    public bool DelayedInsert { get; set; }

    /// <summary>
    /// Quién abre la página (punto 2, 15/10/2026). <see cref="PageAccess.Public"/> la sirve también sin sesión en
    /// <c>/{tenant}/{entorno}/public/{página}</c>, con un diseño sin la cabecera de la aplicación: un formulario de alta
    /// (<c>CardPage</c>: abrir un ticket, pedir una reserva) o una lista de solo lectura (<c>ListPage</c>: horarios, servicios).
    /// Lo que un visitante puede leer o insertar lo dan los conjuntos de permisos del rol del sistema <c>Anonymous</c>.
    /// Sin acciones, subpáginas ni FactBoxes (<c>DF0088</c>).
    /// </summary>
    public PageAccess Access { get; set; }

    /// <summary>
    /// Si los usuarios (y los perfiles) pueden personalizar la página: ocultar, ordenar y ensanchar columnas, ordenar y
    /// ocultar grupos, subpáginas y FactBoxes (13/11/2026). Por defecto sí.
    /// </summary>
    public bool Personalizable { get; set; } = true;

    /// <summary>
    /// «Export to Excel» en la barra de una lista (20/11/2026): la vista actual
    /// (filtros, orden y columnas) con todas las filas que cumplen los filtros, o solo las seleccionadas. Por defecto sí en
    /// toda <c>ListPage</c> y <c>ListPartPage</c>; <c>false</c> lo quita. En otra clase de página no vale (<c>DF0257</c>).
    /// </summary>
    public bool ExcelExport { get; set; } = true;

    /// <summary>
    /// «Import from Excel» en la barra de una lista (20/11/2026): añade o actualiza filas desde un <c>.xlsx</c> (el que se
    /// exportó sirve de plantilla), todo o nada y con las mismas validaciones que la ficha. Por defecto sí en toda
    /// <c>ListPage</c> y <c>ListPartPage</c>, y solo se ve con permiso de insertar o modificar; <c>false</c> lo quita. En otra
    /// clase de página no vale (<c>DF0257</c>).
    /// </summary>
    public bool ExcelImport { get; set; } = true;
}

/// <summary>Quién puede abrir una página: solo usuarios con sesión, o también visitantes sin sesión.</summary>
public enum PageAccess
{
    Internal,
    Public,
    /// <summary>
    /// Se abre también incrustada en otra aplicación (13/11/2026, en un iframe), sin sesión, con un enlace
    /// firmado y de corta duración que da un cliente de la API (<see cref="IEmbedLinks"/>). Solo una ficha (un registro) o un
    /// diagrama; incrustada es de solo lectura, con los permisos del cliente que pidió el enlace.
    /// </summary>
    Embedded,
}

/// <summary>Grupo del buscador en el que aparece una página; <see cref="None"/> la deja fuera de la búsqueda.</summary>
public enum UsageCategory
{
    None,
    Lists,
    Tasks,
    ReportsAndAnalysis,
    Documents,
    History,
    Administration,
}

/// <summary>
/// Cómo pagina una lista. Toda lista declarativa va paginada siempre (Shiruka, 10/10/2026); el desarrollador solo elige
/// entre páginas numeradas o desplazamiento infinito.
/// </summary>
public enum PagingMode
{
    Pages,
    InfiniteScroll,
}

/// <summary>
/// Control con el que se pinta un campo. El framework elige uno por el tipo .NET (<see cref="Default"/>) y el desarrollador
/// puede fijarlo con <c>Control(...)</c>. Cada valor se corresponde con un componente de Blazor Blueprint del motor de UI
/// (ver <c>docs/componentes.md</c>): los de edición se usan en la ficha y, en listas y FactBoxes, su versión de solo
/// lectura; los marcados como «solo lectura» no se editan nunca. El compilador de metadatos rechaza un control que no
/// encaja con el tipo del campo (<c>DF0040</c>).
/// </summary>
public enum FieldControl
{
    Default,
    /// <summary>Cuadro de texto de una línea (<c>BbInput</c>). Cualquier tipo; es el control de reserva.</summary>
    Text,
    /// <summary>Texto de varias líneas (<c>BbTextarea</c>), con contador si el campo tiene longitud máxima. Solo <c>string</c>.</summary>
    Textarea,
    /// <summary>Número sin botones (<c>BbNumericInput</c>). Tipos numéricos.</summary>
    Number,
    /// <summary>Importe con separadores de miles (<c>BbCurrencyInput</c>). Tipos numéricos.</summary>
    Currency,
    /// <summary>Fecha por segmentos con calendario (<c>BbDateInput</c>) o fecha y hora (<c>BbDateTimePicker</c>). <c>DateOnly</c>, <c>DateTime</c>, <c>DateTimeOffset</c>.</summary>
    Date,
    /// <summary>Interruptor (<c>BbSwitch</c>). Solo <c>bool</c>.</summary>
    Switch,
    /// <summary>Desplegable de opciones (<c>BbSelect</c>). Enumerados.</summary>
    Select,
    /// <summary>Desplegable con búsqueda paginada sobre la tabla relacionada (<see cref="DotFoundry.Tables.TableRelationAttribute"/>).</summary>
    Lookup,

    // ---- Añadidos (10/10/2026) ----

    /// <summary>Hora por segmentos con reloj (<c>BbTimeInput</c>). Solo <c>TimeOnly</c>; es el control por defecto de ese tipo.</summary>
    Time,
    /// <summary>Número con botones de más y menos (<c>BbNumericInput</c> con botones); <c>Range</c> fija mínimo, máximo y paso. Tipos numéricos.</summary>
    Stepper,
    /// <summary>Barra deslizante (<c>BbSlider</c>); <c>Range</c> fija mínimo, máximo y paso (sin él, de 0 a 100). Tipos numéricos no anulables.</summary>
    Slider,
    /// <summary>Valoración con estrellas (<c>BbRating</c>); el máximo es el de <c>Range</c> (5 sin él). <c>int</c> o <c>double</c>.</summary>
    Rating,
    /// <summary>Casilla de verificación (<c>BbCheckbox</c>). Solo <c>bool</c>.</summary>
    Checkbox,
    /// <summary>Botones de opción (<c>BbRadioGroup</c>), para enumerados con pocas opciones.</summary>
    Radio,
    /// <summary>Botones conmutables en fila (<c>BbToggleGroup</c>), para enumerados con pocas opciones.</summary>
    ToggleGroup,
    /// <summary>Selección múltiple con etiquetas (<c>BbMultiSelect</c>). Enumerados con <c>[Flags]</c>; es su control por defecto.</summary>
    MultiSelect,
    /// <summary>Etiquetas libres (<c>BbTagInput</c>), guardadas en el texto separadas por comas. Solo <c>string</c>.</summary>
    Tags,
    /// <summary>Selector de color (<c>BbColorPicker</c>); guarda el color en hexadecimal (<c>#RRGGBB</c>). Solo <c>string</c>.</summary>
    Color,
    /// <summary>Texto con máscara (<c>BbMaskedInput</c>): <c>Mask("AA-9999")</c>, con 9 = dígito, A = letra, * = ambos. Solo <c>string</c>.</summary>
    Masked,
    /// <summary>Correo electrónico (<c>BbInput</c> de tipo e-mail); en listas se muestra como enlace <c>mailto:</c>. Solo <c>string</c>.</summary>
    Email,
    /// <summary>Dirección web (<c>BbInput</c> de tipo URL); en listas se muestra como enlace que abre en otra pestaña. Solo <c>string</c>.</summary>
    Url,
    /// <summary>Teléfono (<c>BbInput</c> de tipo teléfono); en listas se muestra como enlace <c>tel:</c>. Solo <c>string</c>.</summary>
    Phone,
    /// <summary>Contraseña u otro secreto (<c>BbInput</c> de tipo password); en listas no se muestra el valor. Solo <c>string</c>.</summary>
    Password,
    /// <summary>Texto enriquecido (<c>BbRichTextEditor</c>); guarda HTML saneado. Solo <c>string</c>; ocupa todo el ancho.</summary>
    RichText,
    /// <summary>Markdown con vista previa (<c>BbMarkdownEditor</c>). Solo <c>string</c>; ocupa todo el ancho.</summary>
    Markdown,
    /// <summary>Archivo (<c>BbFileUpload</c>) guardado en la columna. Solo <c>byte[]</c>.</summary>
    File,
    /// <summary>Imagen: subida con <c>BbFileUpload</c> y mostrada con <c>BbImage</c> si el campo es <c>byte[]</c>; mostrada desde su dirección si es <c>string</c>.</summary>
    Image,

    // ---- Solo lectura: se muestran, no se editan ----

    /// <summary>Insignia (<c>BbBadge</c>) con el estilo del valor (<see cref="FieldStyle"/>, <see cref="DotFoundry.Tables.StyleAttribute"/>). Enumerados, <c>bool</c> y texto.</summary>
    Badge,
    /// <summary>Barra de progreso (<c>BbProgress</c>) hasta el máximo de <c>Range</c> (100 sin él). Tipos numéricos.</summary>
    Progress,
    /// <summary>Código de barras (<c>BbBarcode</c>, Code 128; <c>Format("Ean13")</c> elige otra simbología). Solo <c>string</c>.</summary>
    Barcode,
    /// <summary>Código QR (<c>BbQrCode</c>) con el valor del campo. Solo <c>string</c>.</summary>
    QrCode,

    // ---- 13/11/2026 ----

    /// <summary>
    /// Archivo con visor (13/11/2026): en la ficha, el archivo de un campo <c>[Media]</c> con su vista previa debajo (un PDF
    /// en el visor del navegador, una imagen con <c>BbImage</c>); en listas, el enlace. Solo <c>[Media]</c> (DF0322).
    /// </summary>
    Preview,
}

/// <summary>
/// Estilo visual de un valor. Lo lleva un valor de enumeración
/// (<see cref="DotFoundry.Tables.StyleAttribute"/>) o un campo de página (<c>Style(...)</c>) y la UI lo traduce a la variante
/// de insignia de Blazor Blueprint.
/// </summary>
public enum FieldStyle
{
    /// <summary>Sin énfasis (insignia secundaria).</summary>
    Standard,
    /// <summary>Con el color principal.</summary>
    StandardAccent,
    /// <summary>Destacado.</summary>
    Strong,
    /// <summary>Favorable (verde).</summary>
    Favorable,
    /// <summary>Desfavorable (rojo).</summary>
    Unfavorable,
    /// <summary>Atención (ámbar).</summary>
    Attention,
    /// <summary>Ambiguo o informativo (azul).</summary>
    Ambiguous,
    /// <summary>Secundario, en segundo plano (contorno).</summary>
    Subordinate,
}

/// <summary>
/// Importancia de un campo en la ficha: los campos adicionales se ocultan
/// bajo «Show more» dentro de su grupo hasta que el usuario los despliega.
/// </summary>
public enum Importance
{
    Standard,
    /// <summary>Se oculta tras «Show more» en la ficha.</summary>
    Additional,
    /// <summary>Se promociona: también se muestra en la cabecera plegada del grupo (FastTabs).</summary>
    Promoted,
}

/// <summary>Cómo se reparten los grupos de una ficha.</summary>
public enum CardLayout
{
    /// <summary>Una tarjeta por grupo, una debajo de otra.</summary>
    Cards,
    /// <summary>FastTabs: grupos plegables (<c>BbAccordion</c>), con los campos promocionados en la cabecera.</summary>
    FastTabs,
    /// <summary>Pestañas (<c>BbTabs</c>): un grupo por pestaña.</summary>
    Tabs,
}
