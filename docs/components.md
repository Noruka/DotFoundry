# Blazor Blueprint controls and layouts in pages

**English** · [Español](es/components.md)

A page declares **which** field is shown and the platform chooses **which** Blazor Blueprint component renders it
(2026-10-10). An extension developer does not write Razor: they pick a control with `.Control(FieldControl.X)`
when the one implied by the .NET type does not fit, and give it options with `.Range(...)`, `.Mask(...)`, `.Help(...)`,
`.Placeholder(...)`, `.Importance(...)`, `.FullWidth()` or `.Style(...)`. Everything is validated when the metadata is compiled:
a control that does not fit the field type is `DF0040`; inconsistent options are `DF0041`.

This document is the inventory of the library (Blazor Blueprint 4.1.0, checked with its MCP) against what the
platform renders: what was already used, what was added on 2026-10-10 and what is left out, and why.

## Default control

Without `Control(...)`, the .NET type of the field decides (`FieldControls.Default`):

| .NET type | Control | Component |
|---|---|---|
| `string` | `Text` | `BbInput` |
| `bool` | `Switch` | `BbSwitch` |
| enum | `Select` | `BbSelect` |
| `[Flags]` enum | `MultiSelect` | `BbMultiSelect` (one bit per option) |
| `int`, `long`, `short`, `decimal`, `double`, `float` | `Number` | `BbNumericInput` (or numeric `BbInput` if it allows blank) |
| `DateOnly` | `Date` | `BbDateInput` |
| `DateTime`, `DateTimeOffset` | `Date` | `BbDateTimePicker` |
| `TimeOnly` | `Time` | `BbTimeInput` (24 h) |
| `byte[]` | `File` | `BbFileUpload` |
| `Guid?` with `[Media]` | `File` | `BbFileUpload` that uploads to the environment's storage |
| field with `[TableRelation]` | `Lookup` | `BbCombobox` with paged search |
| field with `.Style(...)` | `Badge` | read-only `BbBadge` |

An enum whose members carry `[Style(FieldStyle.X)]` is shown as a badge in lists and FactBoxes without asking for it
(on the card it is still editable with the matching control). The same goes for an [extensible enum](extensions.md#extensible-enums):
the options of `Select`, `Radio` and `ToggleGroup` are the environment's values (including those added by other extensions),
without the obsolete ones, and a stored value that can no longer be chosen is shown as one more option.

## Controls

Each `FieldControl` and the types it accepts. In a **list** or a **FactBox** the value is rendered read-only with
`FieldValue` (badge, stars, link, bar...); on the **card**, with the editor.

| `FieldControl` | Types | Card | List / FactBox | Notes |
|---|---|---|---|---|
| `Text` | any | `BbInput` (with `maxlength` from `[MaxLength]`) | text | |
| `Textarea` | `string` | `BbTextarea` with a counter if there is `[MaxLength]` | first line | takes the full width |
| `Number` | numeric | `BbNumericInput` with `Min`/`Max` from `[MinValue]`/`[MaxValue]` | right-aligned text | `Format("N2")`; without it, the one from `[DecimalPlaces]` |
| `Currency` | numeric | `BbCurrencyInput` | text | |
| `Stepper` | integers, `decimal`, `double` | `BbNumericInput` with ± buttons | text | `Range(min, max, step)` |
| `Slider` | numeric | `BbSlider` with the value beside it | text | `Range(min, max, step)`; keyboard: arrows, PageUp/Down |
| `Rating` | integers, `double`, `decimal` | `BbRating` | read-only `BbRating` | `Range(0, max)` gives the number of stars (5 by default) |
| `Progress` | numeric | `BbProgress` (not editable) | `BbProgress` | `Range(0, max)` gives the maximum (100 by default) |
| `Date` | dates | `BbDateInput` / `BbDateTimePicker` | text | |
| `Time` | `TimeOnly` | `BbTimeInput` | text | |
| `Switch` | `bool` | `BbSwitch` | Yes / No | |
| `Checkbox` | `bool` | `BbCheckbox` | disabled `BbCheckbox` | |
| `Select` | enum | `BbSelect` | caption of the value | `[Caption]` on the enum members |
| `Radio` | enum | `BbRadioGroup` | caption | for few options |
| `ToggleGroup` | enum | `BbToggleGroup` (one option) | caption | status buttons |
| `MultiSelect` | `[Flags]` enum | `BbMultiSelect` | one badge per bit | stored as an integer |
| `Tags` | `string` | `BbTagInput` | one badge per tag | stored comma-separated |
| `Lookup` | with `[TableRelation]` | `BbCombobox` | text | |
| `Color` | `string` | `BbColorPicker` | text (`#RRGGBB`) | an optional field without a color says "Not set", and *Clear* empties it |
| `Masked` | `string` | `BbMaskedInput` | text | requires `Mask("999 999 999")`: `9` digit, `A` letter, `*` any |
| `Email` | `string` | email-type `BbInput` | `BbLink` `mailto:` | |
| `Url` | `string` | URL-type `BbInput` | `BbLink` in a new tab | |
| `Phone` | `string` | phone-type `BbInput` | `BbLink` `tel:` | |
| `Password` | `string` | password-type `BbInput` | dots | |
| `RichText` | `string` | `BbRichTextEditor` (sanitized HTML) | text without tags | full width |
| `Markdown` | `string` | `BbMarkdownEditor` | first line | full width |
| `File` | `byte[]` or `[Media]` | `BbFileUpload` (one file; the value is its bytes, or with `[Media]` the id of the stored file) + *Remove* | size, or download link with the name | 10 MB for `byte[]`; for `[Media]`, `Storage:MaxFileSize` (50 MB) |
| `Image` | `byte[]`, `string` (URL) or `[Media]` | `BbFileUpload` with a `BbImage` preview, or a URL box | `BbImage` thumbnail (for `[Media]`, served by `/files/{id}`) | |
| `Preview` | `[Media]` | `BbFileUpload` + *Remove* and, below, the file viewer (`Shared/FilePreview`: PDF in the browser viewer, image with `BbImage`) | download link in a cell; the viewer in a FactBox | 2026-11-13; on another type it is `DF0322` |
| `Badge` | any | `BbBadge` (not editable) | `BbBadge` | style from `.Style(...)` or from the member's `[Style]` |
| `Barcode` | `string` | `BbBarcode` (not editable) | small `BbBarcode` | `Format("Ean13")` chooses the symbology; Code 128 by default |
| `QrCode` | `string` | `BbQrCode` (not editable) | small `BbQrCode` | |

The non-editable controls (`Badge`, `Progress`, `Barcode`, `QrCode`) are meant for calculated fields, keys or
any value you want to show without letting it be changed.

### Styles (`FieldStyle`)

Styles: `Standard`, `StandardAccent`, `Strong`, `Favorable`, `Unfavorable`, `Attention`,
`Ambiguous`, `Subordinate`, each with its own `BbBadge` variant. Three ways to set it:

```csharp
public enum CustomerKind { [Style(FieldStyle.Favorable)] Company, [Style(FieldStyle.Ambiguous)] Person }   // a C# enum
[Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);                       // a value of an ExtensibleEnum

list.Column(c => c.Status).Control(FieldControl.Badge);                       // the [Style] of each value
g.Field(c => c.Balance).Style(FieldStyle.Strong);                             // fixed
list.Column(c => c.Balance).Style<Customer>(c => c.Balance > c.CreditLimit ? FieldStyle.Unfavorable : FieldStyle.Standard); // calculated
```

### Other field options

The table's [field properties](data.md#field-properties) reach the controls on their own: `[MaxLength]` goes as the
`maxlength` attribute of the `<input>` of `BbInput` (through its `AdditionalAttributes`, documented as "additional HTML
attributes to apply to the input element": Blueprint 4.1.0 has no dedicated parameter) and as `MaxLength` of
`BbTextarea`; `[MinValue]`/`[MaxValue]` as `Min`/`Max` of `BbNumericInput` (and of the stepper, if the page does not give
`Range`; with a minimum of 0 or more it does not accept negatives); `[DecimalPlaces]` gives the numeric format (`0.00###`) and that of
`FieldValue` (`#,##0.00###`) when the page does not set `Format`; `[BlankZero]` renders 0 as blank in `FieldValue`. Whatever the
control does not prevent is rejected by the server and the error appears under the field.

- `.Help("...")`: text under the control (`BbFieldDescription`).
- `.Placeholder("...")`: text of the empty control.
- `.Importance(Importance.Promoted)`: on a card with FastTabs, the value is summarized in the header of the collapsed group.
  `Importance.Additional`: the field goes under *Show more* (`BbCollapsible`).
- `.Visible((T r) => ...)` and `.Editable((T r) => ...)`: the field depends on the row; and
  `Variable(() => X)` renders a read-only page variable. See
  [extensions.md, "Dynamic pages"](extensions.md#dynamic-pages-visible-editable-and-per-row-variables).
- `.FullWidth()`: the field takes both columns of the group.
- `[PageAction(..., Tooltip = "...")]`: the action's button gets a `BbTooltip`.

## Card layouts

`card.Layout(CardLayout.X)` decides how the groups are laid out:

- **`Cards`** (default): one card per group, stacked. Each one collapses and expands by clicking its title or the chevron
  on the right (`Shared/FoldableCard`, built on `BbCollapsible`), just like a FastTab; the rest of the header does not
  toggle. When collapsed, its fields are not mounted.
- **`FastTabs`**: one `BbCollapsible` per group inside a single card. Each group collapses and expands by clicking its
  caption or the chevron (not the rest of the header); when collapsed, its
  header summarizes the `Promoted` fields. A group declared `.Collapsed()` starts collapsed and does not mount its editors until opened.
- **`Tabs`**: `BbTabs` with one tab per group (responsive: they turn into a dropdown if they do not fit).

Group options: `.Description("...")` (text under the title), `.Columns(1)` (a single
column) and `.Collapsed()` (starts collapsed, in `Cards` and in `FastTabs`).

The collapsed state of each group and each part is remembered per page for the lifetime of the circuit (`Services/CardFolds`):
when you return to the card from within the application it stays as you left it. It is not saved in the database: reloading the page
brings back the initial state.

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

The `Acme.Customers` sample uses all of this: `CustomerCard` (FastTabs), `CustomerTabsCard` (tabs, with Markdown),
`CustomerList` (badges, stars, links) and `CustomerDetailsFactBox` (progress, barcode, QR).

## Library inventory

What Blazor Blueprint 4.1.0 offers (201 components) against what the platform uses.

### Already used before 2026-10-10

Shell and navigation: `BbCommand` (Ctrl+K), `BbBreadcrumb`, `BbDropdownMenu`, `BbButtonGroup`,
`BbButton`, `BbAvatar`, `BbToast`, `BbDialog`/`BbAlertDialog`, `BbCollapsible` (panels), `BbTheme`. Data: `BbDataGrid`
(paged and virtualized, filters, selection), `BbDashboardGrid` (Role Centers), `BbChart`, `BbItemGroup`/`BbItem` (FactBoxes
and widgets), `BbEmpty`, `BbSpinner`, `BbSkeleton`, `BbBadge`, `BbCard`, `BbAlert`, `BbTypography*`. Forms: `BbField*`,
`BbInput`, `BbTextarea`, `BbNumericInput`, `BbCurrencyInput`, `BbSelect`, `BbCombobox`, `BbSwitch`, `BbDateInput`,
`BbDateTimePicker`.

### Added on 2026-10-10

`BbTimeInput`, `BbNumericInput` with buttons, `BbSlider`, `BbRating`, `BbCheckbox`, `BbRadioGroup`, `BbToggleGroup`,
`BbMultiSelect`, `BbTagInput`, `BbColorPicker`, `BbMaskedInput`, email / URL / phone / password `BbInput`,
`BbRichTextEditor`, `BbMarkdownEditor`, `BbFileUpload`, `BbImage`, `BbBadge` with styles, `BbProgress`, `BbBarcode`,
`BbQrCode`, `BbLink`, `BbTabs`, `BbCollapsible` (*Show more*, FastTabs, and the collapsible groups and parts), `BbCardDescription`,
`BbFieldDescription` (help), `BbTooltip` (actions).

### Added on 2026-12-03

`BbStepper`/`BbStep` in wizards (`Pages/WizardView`, controlled with `ActiveStep`/`ActiveStepChanged`, vertical
with six steps or more) and `BbSelect` as the journal batch selector in the action bar. `BbWizard` is not used: the
wizard state is a virtual table row edited with `FieldEditor`, not a Blueprint form.

### Left out, and why

| Component | Reason |
|---|---|
| `BbDateRangePicker`, `BbRangeSlider` | A range is two table fields. It can be added as a control over a pair of properties when needed. |
| `BbCascader`, `BbTreeSelect`, `BbTreeView` | They need hierarchical data that tables do not declare yet (a parent-child relation). |
| `BbInputOTP`, `BbSignature`, `BbPinInput` | Flow cases (sign-in, signature), not table field cases. |
| `BbCheckboxGroup` | Covered by `MultiSelect` over a `[Flags]`; with many options the multi-select is more compact. |
| `BbQuantityStepper` | It is a stepper with a minimum of 1 for shopping carts; `Stepper` with `Range` covers it. |
| `BbAutocomplete` | The `Lookup` over `[TableRelation]` already searches on the server; free-text autocomplete waits until there is a declarable source of suggestions. |
| `BbCalendar`, `BbTimeline`, `BbKanban`, `BbGantt`, `BbScheduler`, `BbMap` | They are page views, not field controls; they would come as new page types (like `ListPage`). The first of those types is `DiagramPage<T>` (2026-10-10): Blueprint has no diagram, so the canvas is Z.Blazor.Diagrams and the nodes are `BbItem`; see `extensions.md`, "Diagrams". |
| `BbChart` in fields, `BbSparkline` | A chart per cell needs series, not a value. Charts live in the Role Center widgets. |
| `BbCarousel`, `BbGallery`, `BbVideo`, `BbAudio` | Several files per record: needs an attachments table (1-N relation), out of this scope. |
| Code `BbEditor`, `BbJsonViewer` | No use case in an ERP for now; `RichText`/`Markdown` cover long text. |
| `BbWizard`, `BbDrawer`, `BbPopover`, `BbHoverCard`, `BbContextMenu` | Page interaction patterns; they will be used from actions and wizards, not from field declarations. |
| `BbNotificationBadge`, `BbKbd`, `BbMarquee`, `BbAspectRatio`, `BbResizable`, `BbScrollArea` ... | Decoration or layout utilities with no declarative equivalent. |

The full list is in the Blueprint MCP (`list_components`); any component that is added comes in the
same way: a value in `FieldControl`, the types it accepts in `FieldControls.Accepts`, its editor in
`FieldEditor.razor`, its read-only version in `FieldValue.razor`, a row in this table and a field in the sample.
