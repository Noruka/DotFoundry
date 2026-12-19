# Icons, usage categories and personalization

**English** · [Español](../es/sdk/icons-personalization.md)

How pages are found and how they look for each user: the icons of actions and widgets, the usage categories that
group pages in the search (`Ctrl+K`), and what each user can change on a page without touching the code.

## Icons

Every place that shows an icon (an action, a report button, a widget and its links, a diagram node, a wizard step)
takes the icon as a **constant**, never as free text:

```csharp
[PageAction("Post", Icon = Icon.Send, Promoted = true)]
public void Post(Invoice invoice) { … }

protected override void Build(CueBuilder<Customer> cue) => cue.Count().Icon(Icon.Users);
```

- **Built-in icons**: `DotFoundry.Pages.Icon` has one constant per [Lucide](https://lucide.dev/icons/) icon the UI
  ships (about 1,700): `Icon.ShoppingCart` is `"shopping-cart"`, `Icon.Building2` is `"building-2"`. The editor
  completes them, and `IconTests` keeps the class equal to the icons of the Blazor Blueprint version in use.
- **Checked when building**: the SDK analyzer checks every value given to an icon (the parameters and properties marked
  `[IconName]`). A name that is neither a built-in icon nor an icon of the extension or of one it references is an
  error (`DF0480`); a valid icon written as text (`Icon = "check"`) is a warning (`DF0481`) with a fix that writes the
  constant. When the model is compiled the platform checks the same again (`DF0480`), which also covers names built at
  run time.
- In a class that has a member named `Icon` of its own, the name resolves to that member: write `Pages.Icon.Check` (or
  `DotFoundry.Pages.Icon.Check`) there.

### Icons of an extension

An extension adds its own icons as SVG files in its `Icons/` folder, named in lowercase words joined by hyphens
(`Icons/loyalty-card.svg`). The SDK embeds them in the assembly and generates the `ExtensionIcons` class in the project's
root namespace, with one constant per file whose value is `{extension id}:{file name}`:

```csharp
[PageAction("Loyalty", Icon = ExtensionIcons.LoyaltyCard)]   // "contoso.sales:loyalty-card"
```

The constants are public, so an extension that depends on this one can use them too (`Contoso.Sales.ExtensionIcons.LoyaltyCard`).

- **Drawing**: draw them like Lucide, on a 24×24 `viewBox` with `stroke="currentColor"` and `fill="none"` on the root, so
  they take the text color and follow the theme (light, dark, destructive actions). An icon without colors on its root
  gets `fill="currentColor"`.
- **Sanitized when the model is compiled** (when a package is validated and installed, and at startup): only the
  drawing elements `g`, `path`, `circle`, `ellipse`, `line`, `polyline`, `polygon` and `rect` are kept, with their
  geometry and presentation attributes (`d`, `points`, `fill`, `stroke`, `stroke-width`, `transform`, `opacity`…); scripts,
  event handlers, styles, links, `use`, images, `foreignObject` and any value that is not a number, a color or path data
  are dropped. A file that is not XML, has a DTD, is not an `<svg>`, is larger than 64 KB, has an invalid name or has
  nothing left to draw is `DF0482`, and the package does not install.
- **Where they can go**: everywhere an icon goes except a wizard step, whose step indicator only draws built-in icons
  (`DF0480`).
- The instance icon of the Admin center (branding) is always a built-in icon.

## Usage categories

Besides the built-in categories, an extension can declare its own search groups. A category is a sealed class derived from
`UsageCategoryDefinition`; its caption is its `[Caption]` (translated in `Translations/*.es.json` like any other
caption) or, without it, the class name split into words. Pages and reports pass its type instead of a `UsageCategory`:

```csharp
[Caption("Fleet")]
public sealed class FleetCategory : UsageCategoryDefinition;

[Page<FleetCategory>, Caption("Vehicles")]
public class VehicleList : ListPage<Vehicle> { … }

[Report<FleetCategory>("vehicle-usage"), Caption("Vehicle usage")]
public class VehicleUsageReport : ReportDefinition { … }
```

- `Ctrl+K` shows the built-in groups first, in their usual order, and then the extension groups that have at least one
  page or report the user can open, by caption. Typing the category's caption finds all its pages.
- The identity of a category is its full type name: an extension that depends on another one can place its pages and
  reports in the other's groups by using its type. Two different classes are two different groups, even with the same caption.
- One class per file, in `UsageCategories/` (`UsageCategories/FleetCategory.UsageCategory.cs`).
- A type that does not derive from `UsageCategoryDefinition`, is abstract or is not in an installed extension is `DF0460`.
- *Page Information* shows the caption of the category, built-in or the extension's own.

## Personalize a page

With *Personalize*, the user changes a page's layout without touching the code.
The *Personalize* button (sliders icon, on the right of the action bar) opens a side panel with what the
page declares:

- In a list, the columns: drag to reorder and a switch to show or hide. In the list itself you can also
  drag the header to move it and its edge to widen it; it is saved on drop.
- On a card, the groups and the fields of each group, and the parts (`Part<T>()`).
- In both, the FactBoxes, including the system ones (attachments and viewer).

A column takes the width the page gives it (`list.Column(c => c.Name).Width(240)`, in pixels) or, without one, a width
computed from its title and the kind of value. When the columns do not fit, the list scrolls horizontally; when there is
room, they stretch to fill it. A value longer than its column ends in an ellipsis.

Only what the page declares is shown: table fields the code did not include are not added. What
the code marks `Hidden()` starts hidden and the user can show it; the key, `[Required]` fields and anything marked
`Locked()` are never hidden:

```csharp
list.Column(c => c.Notes).Hidden();     // hidden by default; "Personalize" shows it
list.Column(c => c.Balance).Locked();   // always visible
```

There are two levels: the **profile** level (the base for all its users) and the **user** level on top. In each list
(columns, groups, fields of a group, parts, FactBoxes) the user's one wins if there is one; if not, the profile's. Whoever
can modify `dotfoundry.page_personalization` (an administrator) chooses a profile in the "Personalize for" panel and saves
for it. "Restore default" clears that level.

What is saved uses stable keys (`FieldMetadata.Key` for each field, the code caption for each group, the page
name for each part or FactBox, `attachments` and `preview` for the system ones): a key the code removed is ignored
and an element the code adds later appears after the one that precedes it in the code, so updating an extension
never breaks a personalization. `[Page(Personalizable = false)]` turns it off on a page. `Hidden()` together with `Locked()`, or
`Hidden()` on the key or on a `[Required]` field, is `DF0321`.

## Favorites and recent pages

The star next to the title of a page that shows up in the search (with a usage category) marks it as a favorite; opening it
records it as recent. When `Ctrl+K` opens, with the search still empty, it shows only Home and the user's "Favorites"
and "Recent" groups (the last 10), with the pages the user can still open, plus a hint to type; the full list of pages
grouped by category appears once the user types.
