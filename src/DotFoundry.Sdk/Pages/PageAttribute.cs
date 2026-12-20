namespace DotFoundry.Pages;

/// <summary>
/// Marks a class as a page. Its identity is the full type name; there are no numeric ids. The usage category decides
/// whether the page appears in the search (Ctrl+K) and in which group: without a category it is not searchable, although
/// it can still be opened from other pages (a card from its list). Besides the built-in categories, an extension can
/// declare its own group (<see cref="UsageCategoryDefinition"/>) and pass its type: <c>[Page&lt;FleetCategory&gt;]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public class PageAttribute : Attribute
{
    /// <summary>A page in a built-in search group, or out of the search with <see cref="UsageCategory.None"/>.</summary>
    public PageAttribute(UsageCategory category = UsageCategory.None) => Category = category;

    private protected PageAttribute(Type category) => CategoryType = category;

    /// <summary>The built-in search group; <see cref="UsageCategory.None"/> when the page uses <see cref="CategoryType"/>.</summary>
    public UsageCategory Category { get; }

    /// <summary>The extension's own search group (<see cref="UsageCategoryDefinition"/>), or null.</summary>
    public Type? CategoryType { get; }

    /// <summary>
    /// Delayed insert: a new row is not inserted when its key is complete but when the user leaves it. In a list or list
    /// part, "New" adds an empty line in the grid itself instead of opening the card; the user fills it cell by cell and
    /// the row is inserted when leaving the line (moving to another row, adding another new line, ending editing or
    /// leaving the page). The list must show as editable the key fields that are neither auto-increment nor supplied by
    /// the part's link (<c>DF0071</c>). In a card, the new record is inserted when leaving the page or when a part needs
    /// it (adding the first line). Off by default: a list opens the card on "New" and a card inserts as soon as the key is
    /// complete. Only on <c>ListPage</c>, <c>ListPartPage</c> and <c>CardPage</c>.
    /// </summary>
    public bool DelayedInsert { get; set; }

    /// <summary>
    /// Who can open the page. <see cref="PageAccess.Public"/> also serves it without a session at
    /// <c>/{tenant}/{environment}/public/{page}</c>, with a layout without the application header: a sign-up form
    /// (<c>CardPage</c>: open a ticket, request a booking) or a read-only list (<c>ListPage</c>: timetables, services).
    /// What a visitor can read or insert is granted by the permission sets of the <c>Anonymous</c> system role.
    /// No actions, parts or FactBoxes (<c>DF0088</c>).
    /// </summary>
    public PageAccess Access { get; set; }

    /// <summary>
    /// Whether users (and profiles) can personalize the page: hide, reorder and widen columns, reorder and hide groups,
    /// parts and FactBoxes. True by default.
    /// </summary>
    public bool Personalizable { get; set; } = true;

    /// <summary>
    /// A short explanation of what the page is for and how it is used, which the user opens from an icon next to the
    /// title. A translation key, like any text.
    /// </summary>
    public string? AboutText { get; set; }

    /// <summary>
    /// "Export to Excel" in a list's action bar: the current view (filters, sort order and columns) with all rows matching
    /// the filters, or only the selected ones. On by default for every <c>ListPage</c> and <c>ListPartPage</c>;
    /// <c>false</c> removes it. Not allowed on other page kinds (<c>DF0257</c>).
    /// </summary>
    public bool ExcelExport { get; set; } = true;

    /// <summary>
    /// "Import from Excel" in a list's action bar: adds or updates rows from an <c>.xlsx</c> (an exported file works as a
    /// template), all or nothing and with the same validations as the card. On by default for every <c>ListPage</c> and
    /// <c>ListPartPage</c>, and only shown with insert or modify permission; <c>false</c> removes it. Not allowed on other
    /// page kinds (<c>DF0257</c>).
    /// </summary>
    public bool ExcelImport { get; set; } = true;
}

/// <summary>A page in a search group declared by an extension: <typeparamref name="TCategory"/> derives from <see cref="UsageCategoryDefinition"/>.</summary>
public sealed class PageAttribute<TCategory> : PageAttribute where TCategory : UsageCategoryDefinition
{
    public PageAttribute() : base(typeof(TCategory)) { }
}

/// <summary>Who can open a page: only signed-in users, or also visitors without a session.</summary>
public enum PageAccess
{
    Internal,
    Public,
    /// <summary>
    /// Can also be opened embedded in another application (in an iframe), without a session, through a signed,
    /// short-lived link issued to an API client (<see cref="IEmbedLinks"/>). Only a card (one record) or a diagram; when
    /// embedded it is read-only, with the permissions of the client that requested the link.
    /// </summary>
    Embedded,
}

/// <summary>Search group in which a page appears; <see cref="None"/> leaves it out of the search.</summary>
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
/// How a list pages its rows. Every declarative list is always paged; the developer only chooses between numbered
/// pages and infinite scroll.
/// </summary>
public enum PagingMode
{
    Pages,
    InfiniteScroll,
}

/// <summary>
/// Control used to render a field. The framework picks one from the .NET type (<see cref="Default"/>) and the developer
/// can set it with <c>Control(...)</c>. Each value maps to a Blazor Blueprint component of the UI engine
/// (see <c>docs/components.md</c>): editing controls are used on the card and, in lists and FactBoxes, their read-only
/// version; those marked "read-only" are never editable. The metadata compiler rejects a control that does not fit the
/// field's type (<c>DF0040</c>).
/// </summary>
public enum FieldControl
{
    Default,
    /// <summary>Single-line text box (<c>BbInput</c>). Any type; the fallback control.</summary>
    Text,
    /// <summary>Multi-line text (<c>BbTextarea</c>), with a counter if the field has a maximum length. Only <c>string</c>.</summary>
    Textarea,
    /// <summary>Number without buttons (<c>BbNumericInput</c>). Numeric types.</summary>
    Number,
    /// <summary>Amount with thousands separators (<c>BbCurrencyInput</c>). Numeric types.</summary>
    Currency,
    /// <summary>Segmented date with calendar (<c>BbDateInput</c>) or date and time (<c>BbDateTimePicker</c>). <c>DateOnly</c>, <c>DateTime</c>, <c>DateTimeOffset</c>.</summary>
    Date,
    /// <summary>Switch (<c>BbSwitch</c>). Only <c>bool</c>.</summary>
    Switch,
    /// <summary>Option dropdown (<c>BbSelect</c>). Enums.</summary>
    Select,
    /// <summary>Dropdown with paged search over the related table (<see cref="DotFoundry.Tables.TableRelationAttribute"/>).</summary>
    Lookup,

    /// <summary>Segmented time with clock (<c>BbTimeInput</c>). Only <c>TimeOnly</c>; the default control for that type.</summary>
    Time,
    /// <summary>Number with plus and minus buttons (<c>BbNumericInput</c> with buttons); <c>Range</c> sets minimum, maximum and step. Numeric types.</summary>
    Stepper,
    /// <summary>Slider (<c>BbSlider</c>); <c>Range</c> sets minimum, maximum and step (0 to 100 without it). Non-nullable numeric types.</summary>
    Slider,
    /// <summary>Star rating (<c>BbRating</c>); the maximum is <c>Range</c>'s (5 without it). <c>int</c> or <c>double</c>.</summary>
    Rating,
    /// <summary>Checkbox (<c>BbCheckbox</c>). Only <c>bool</c>.</summary>
    Checkbox,
    /// <summary>Radio buttons (<c>BbRadioGroup</c>), for enums with few options.</summary>
    Radio,
    /// <summary>Row of toggle buttons (<c>BbToggleGroup</c>), for enums with few options.</summary>
    ToggleGroup,
    /// <summary>Multiple selection with tags (<c>BbMultiSelect</c>). Enums with <c>[Flags]</c>; their default control.</summary>
    MultiSelect,
    /// <summary>Free tags (<c>BbTagInput</c>), stored in the text separated by commas. Only <c>string</c>.</summary>
    Tags,
    /// <summary>Color picker (<c>BbColorPicker</c>); stores the color in hexadecimal (<c>#RRGGBB</c>). Only <c>string</c>.</summary>
    Color,
    /// <summary>Masked text (<c>BbMaskedInput</c>): <c>Mask("AA-9999")</c>, with 9 = digit, A = letter, * = either. Only <c>string</c>.</summary>
    Masked,
    /// <summary>Email address (<c>BbInput</c> of type email); shown in lists as a <c>mailto:</c> link. Only <c>string</c>.</summary>
    Email,
    /// <summary>Web address (<c>BbInput</c> of type URL); shown in lists as a link that opens in a new tab. Only <c>string</c>.</summary>
    Url,
    /// <summary>Phone number (<c>BbInput</c> of type tel); shown in lists as a <c>tel:</c> link. Only <c>string</c>.</summary>
    Phone,
    /// <summary>Password or other secret (<c>BbInput</c> of type password); the value is not shown in lists. Only <c>string</c>.</summary>
    Password,
    /// <summary>Rich text (<c>BbRichTextEditor</c>); stores sanitized HTML. Only <c>string</c>; takes the full width.</summary>
    RichText,
    /// <summary>Markdown with preview (<c>BbMarkdownEditor</c>). Only <c>string</c>; takes the full width.</summary>
    Markdown,
    /// <summary>File (<c>BbFileUpload</c>) stored in the column. Only <c>byte[]</c>.</summary>
    File,
    /// <summary>Image: uploaded with <c>BbFileUpload</c> and shown with <c>BbImage</c> if the field is <c>byte[]</c>; shown from its URL if it is <c>string</c>.</summary>
    Image,

    // ---- Read-only: displayed, never edited ----

    /// <summary>Badge (<c>BbBadge</c>) with the value's style (<see cref="FieldStyle"/>, <see cref="DotFoundry.Tables.StyleAttribute"/>). Enums, <c>bool</c> and text.</summary>
    Badge,
    /// <summary>Progress bar (<c>BbProgress</c>) up to <c>Range</c>'s maximum (100 without it). Numeric types.</summary>
    Progress,
    /// <summary>Barcode (<c>BbBarcode</c>, Code 128; <c>Format("Ean13")</c> picks another symbology). Only <c>string</c>.</summary>
    Barcode,
    /// <summary>QR code (<c>BbQrCode</c>) with the field's value. Only <c>string</c>.</summary>
    QrCode,

    /// <summary>
    /// File with viewer: on the card, the file of a <c>[Media]</c> field with its preview below (a PDF in the browser's
    /// viewer, an image with <c>BbImage</c>); in lists, the link. Only <c>[Media]</c> (DF0322).
    /// </summary>
    Preview,
}

/// <summary>
/// Visual style of a value. Set on an enum value (<see cref="DotFoundry.Tables.StyleAttribute"/>) or on a page field
/// (<c>Style(...)</c>); the UI maps it to a Blazor Blueprint badge variant.
/// </summary>
public enum FieldStyle
{
    /// <summary>No emphasis (secondary badge).</summary>
    Standard,
    /// <summary>With the primary color.</summary>
    StandardAccent,
    /// <summary>Emphasized.</summary>
    Strong,
    /// <summary>Favorable (green).</summary>
    Favorable,
    /// <summary>Unfavorable (red).</summary>
    Unfavorable,
    /// <summary>Attention (amber).</summary>
    Attention,
    /// <summary>Ambiguous or informational (blue).</summary>
    Ambiguous,
    /// <summary>Secondary, in the background (outline).</summary>
    Subordinate,
}

/// <summary>
/// Importance of a field on the card: additional fields are hidden under "Show more" within their group until the user
/// expands them.
/// </summary>
public enum Importance
{
    Standard,
    /// <summary>Hidden behind "Show more" on the card.</summary>
    Additional,
    /// <summary>Promoted: also shown in the collapsed group header (FastTabs).</summary>
    Promoted,
}

/// <summary>How a card's groups are laid out.</summary>
public enum CardLayout
{
    /// <summary>One card per group, stacked vertically.</summary>
    Cards,
    /// <summary>FastTabs: collapsible groups (<c>BbAccordion</c>), with promoted fields in the header.</summary>
    FastTabs,
    /// <summary>Tabs (<c>BbTabs</c>): one group per tab.</summary>
    Tabs,
}
