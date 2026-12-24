# User interface

**English** · [Español](es/ui.md)

The UI is Blazor Interactive Server (no prerender: `InteractiveServerRenderMode(prerender: false)`, so no list is
loaded twice) with **Blazor Blueprint 4.1** components. It lives in the Razor library `src/DotFoundry.UI`; the
`DotFoundry.Host.Web` host only provides `App.razor` and `Program.cs`. Nothing is written per entity: pages come from metadata.

## Interface rules

Decisions (2026-10-10), also in `CLAUDE.md`:

- **Only Blazor Blueprint components (`Bb*`)**, used as their documentation says (the Blueprint MCP is the source of
  truth). No custom HTML or CSS: text with `BbTypography*`, lists with `BbItem*`, bars with `BbButtonGroup`,
  icons in `BbAvatar`/`BbItemMedia`. The only bare elements allowed are layout containers
  (`<div class="flex …">`, `<main>`, `<footer>`) with Tailwind utilities.
- **Allowed stylesheets**: `wwwroot/css/theme.css` (theme variables, light in `:root` and dark in `.dark`,
  OKLCH, compatible with tweakcn; loaded before `blazorblueprint.css`) and `wwwroot/css/app.css` (compiled Tailwind
  utilities; loaded afterwards so the `utilities` layer wins over `bb-utilities`). The only accepted exception: the
  structural stylesheet of Z.Blazor.Diagrams (see [Diagrams](#diagrams)). The PDF preview of a report goes in an
  `iframe` (2026-10-19; see [Reports](#reports)). An extension icon (an SVG from its `Icons/` folder, sanitized when the
  model is compiled) is written by `Shared/AppIcon` as inline SVG, because Blueprint has no component for an arbitrary
  icon (2026-12-16; see [Icons](sdk/icons-personalization.md#icons)).
- `bb:` classes are internal to the library and are not used in the app markup. To change the look, change the theme
  variables, not the components.
- **Full screen width**: neither the shell nor the pages use `max-w-*`.
- No side menu: the **Command** palette (`Ctrl+K`) searches pages.
- **Small screens and accessibility** (2026-12-21, design review with a floor of objective checks):
  - Below the `lg` breakpoint (1024 px) the side panes (filters, left pane, FactBoxes, page inspection) stack under or
    above the content at full width instead of squeezing it (`flex-col lg:flex-row`); below `sm` (640 px) the action
    bar scrolls sideways instead of wrapping, the header shows the brand icon and a square search button, and the small
    text size is 16 px (a media block of variables at the end of `theme.css`; Blueprint's inputs already do it).
  - Touch targets are at least 44×44 px below `sm` (`max-sm:size-11` / `max-sm:h-11` on header buttons, breadcrumbs,
    the favorite star, fold buttons and the Admin center sidebar); the desktop keeps its density.
  - Contrast: text at least 4.5:1, field borders (`--input`), chart colors and icons at least 3:1, in both modes.
  - Icons drawn with `LucideIcon` are decorative and always carry `aria-hidden="true"` (the text or the button's
    `AriaLabel` names them); extension icons too. Card titles say their level with `As`: `h1` for the only title of an
    account or public page, `h2` for groups, FactBoxes and panes under the page's `h1`. `BbItemGroup` takes
    `role="group"`, because Blueprint's `list` role would require list items that `BbItem` does not render.
  - Spacing follows the 4/8/12/16/24/32/48 scale (`gap-6` between the content and its panes).

### Tailwind build

`tools/tailwind` (`npm install` once; `npm run build`) scans the `.razor` and `.cs` files of `DotFoundry.UI` and generates
`src/DotFoundry.UI/wwwroot/css/app.css`. `dotnet build` regenerates it only if the npm packages are installed. The
generated `app.css` **is committed to the repository** because the Docker image has no Node: after adding new utilities,
build it and commit it. Utilities are written without prefix (`class="flex gap-4"`).

### Theme and branding

The default theme is **Ember** (2026-11-25): ember (`--primary`, the orange of red-hot iron, `oklch(0.53 0.15 50)` in
light and `oklch(0.72 0.16 50)` in dark) over warm stone in light and anvil in dark, charts in ember, steel,
ochre, patina and plum, a 0.375 rem radius and tinted shadows. Everything is a `theme.css` variable, compatible with tweakcn:
anyone who wants another look changes the variables. The font is **Inter** (OFL license), served from
`wwwroot/fonts/` with `@font-face` in `theme.css` itself and first in `--font-sans`; the same one that reports
embed.

The header, the sign-in screen, the public pages and the tab title show the app branding
(`DotFoundry.Runtime.Branding.BrandingOptions`, section `DotFoundry:Branding`). Platform staff can override each value,
and the theme colors, from the Admin center (see [Branding from the Admin center](#branding-from-the-admin-center)):

| Key | Default | What it does |
| --- | --- | --- |
| `AppName` | `DotFoundry` | Name in the header and in the browser title (on public pages, if there is no company) |
| `Subtitle` | "Platform", translated | Small line under the name; if empty, it is not shown |
| `Icon` | `anvil` | Lucide icon (a `LucideIcon` name) over the primary color |
| `Favicon` | empty | Custom tab icon: address of a `.svg`, `.png` or `.ico` (in the host's `wwwroot`, with a leading slash, or a full URL). If empty, it is drawn from `Icon` |
| `AppleTouchIcon` | empty | 180×180 icon for the iOS home screen; if empty, the `Favicon` one or the DotFoundry one |
| `IconBackground` | `#ad4a00` | Background of the drawn icon and `theme-color` (browser bar on mobile): the Ember primary |
| `IconForeground` | `#fcfaf7` | Stroke of the drawn icon |

**Tab icon** (2026-11-25; `Branding/Favicon` and `Branding/FaviconLinks` in DotFoundry.UI). Without `Favicon`,
`/favicon.svg` draws the `Icon` icon in `IconForeground` over a rounded square of `IconBackground`, the same
drawing as the header, so changing the brand icon or colors also changes the tab. For browsers
that do not read SVG, `wwwroot/favicon/favicon.ico` (16, 32 and 48 px) and `apple-touch-icon.png` (180 px, not
rounded: iOS crops it) are prebuilt, only for the default icon (`EffectiveBranding.UsesDefaultIcon`): with another icon or colors they are not
announced, `/favicon.ico` points to the SVG and `/apple-touch-icon.png` does not exist unless `AppleTouchIcon` is configured. With
`Favicon`, only that file is used and the three addresses lead to it. `FaviconLinks` renders the `<link>` tags in the `<head>` of
`App.razor` with a leading slash (the `<base>` is the environment prefix), and the three addresses are anonymous. If the
default drawing changes, the files in `wwwroot/favicon` are regenerated (the `FaviconTests` test checks that the copied SVG
matches the drawn one).

#### Branding from the Admin center

*Branding* (`/admin/branding`, `PlatformBrandingCard` over the virtual table `PlatformBranding`; 2026-12-04) lets platform
staff (super administrators and technicians; owners do not see it) change the look of the whole instance without
redeploying. It is stored in the control plane (`dotfoundry_control.instance_branding`, a setup table) and every empty
field keeps the host configuration, which the card shows next to it:

| Field | What it does |
| --- | --- |
| App name, Subtitle, Hide subtitle | Replace `AppName` and `Subtitle`; *Hide subtitle* shows only the name |
| Icon | A Lucide icon name; it must exist (`DF0400`) |
| Icon background, Icon color | The colors of the drawn tab icon (`#rrggbb`). Empty: the primary color and white or near-black, whichever contrasts more |
| Tab icon file | Like `Favicon`: a file of the host (`/brand/icon.svg`) or an `https` address |
| Primary color, Primary color (dark mode) | `#rrggbb`. They set `--primary`, `--ring`, `--sidebar-primary`, `--sidebar-ring` and `--chart-1`, with `--primary-foreground` white or near-black by contrast. Without the dark one, the light one is used in both modes. Because the primary is also link and focus-ring color, one that does not reach 4.5:1 against the page is darkened (light mode) or lightened (dark mode) in 5 % steps until it does (`ThemeVariables.Readable`); the drawn icon keeps the color as chosen |
| Theme variables | Any other theme variable, pasted in the format of shadcn/ui theme generators (tweakcn): `:root { --name: value; }` and `.dark { … }` blocks. They go after the primary color. `--radius` has no effect: Blazor Blueprint's theme service writes it on `<html>` |

`InstanceBrandingService` (singleton) composes the branding in effect (`EffectiveBranding`): configuration, then the
Admin center settings. It caches it and reads it again every minute, so other replicas of the host pick up a change.
The layouts, the tab icon and the authenticator issuer read it from there. The theme travels in
`/branding/theme.css` (anonymous), linked by `Branding/ThemeLink` right after `theme.css` only when there are variables;
its rules are not in a CSS layer, so they win over the built-in theme. Its address and the drawn icon's carry the
branding version (`?v=`), so browsers fetch them again after a change. *Apply* reloads the page; other users see the
change when they open or reload a page. *Reset to defaults* empties every field.

Only custom properties with plain values are accepted (`ThemeVariables.Parse`): a name `--a-z0-9`, and a value made of
letters, digits, spaces and `# % . , ( ) / + * - ' "`, without `url(` (`DF0401`). Other selectors, rules or
declarations are rejected and `@theme` blocks are skipped, so the stylesheet can only change theme variables.

The footer of the three layouts says "Made with DotFoundry". In the application shell (`MainLayout`, signed-in users) it is
followed by the platform version (the `DotFoundry.Sdk` version, `DotFoundryVersion`, e.g. "Made with DotFoundry 0.7.0");
the sign-in and public layouts do not show it, so anonymous visitors do not learn the exact version.

## Animations and activity

Decisions (2026-12-24): whatever opens or closes over or beside the page is animated in both directions, and whatever
takes a while says so where it was started.

- **Side panels over the page** (Personalize, notifications, errors, attachments viewer) are `Shared/SidePanel`: a
  `BbDialog` placed on the right edge that slides in and out in 300 ms. A `BbSheet` is not used, because it leaves the page
  as soon as it closes. The caller keeps it rendered and changes `Open`, so that the exit can be seen.
- **Panes and groups**: `Shared/SidePane` animates its width and `Shared/FoldContent` the height of the card groups and
  FactBoxes. Both unmount their content when the animation ends.
- **Dialogs** opened with `DialogService.OpenAsync` add `.WithExit()` (`Shared/Motion`) to their options. The confirmation dialogs
  and the `Ctrl+K` palette close at once: Blueprint offers no exit animation for them.
- **Buttons** that wait draw their icon with `Shared/BusyIcon`, which changes it for a spinner while `Busy` (`data-busy`);
  `Shared/RefreshButton` turns its own icon (`data-refresh="running"`).
- **Loading**: `Shared/PageLoading` (`data-page-loading`) appears only after 200 ms, so a fast page does not flicker; the
  attachments and the change log draw skeletons.
- **Saving**: `Shared/SaveStateBadge` on cards and editable lists.
- Animations are Tailwind transitions with `motion-reduce:transition-none`, or Blueprint's own. An event handler that must
  show its state before a long wait calls `StateHasChanged` first when it is not the direct handler of the click.

## Shell

| Component | What it does |
| --- | --- |
| `Shell/MainLayout` | Shell of the environments: App Bar, company switcher (`data-session-switcher`, companies only, with "Manage companies" if it can be opened, refreshed on `EnvironmentRuntime.CompaniesChanged`), user menu on the avatar (platform and environment roles, the environments the user belongs to in `data-environment-switcher` with "Manage environments" if the user can enter the Admin center, "My settings", "Admin center", "Switch account", sign out), light/dark theme |
| `Shell/AdminCenterLayout` | Shell of the [Admin center](admin-center.md) (`/admin`, 2026-11-26): `BbSidebar` with the sections that can be opened (`data-admin-section`), "Open environment" with the environments of the signed-in user and their user menu with the level; at the top, `BbSidebarTrigger`, the search box and dark mode |
| `Shell/CommandPalette` | `Ctrl+K`: the pages with a usage category (`[Page(UsageCategory.Lists)]`…, or an extension's own one, `[Page<FleetCategory>]`) grouped by category (the built-in groups first, then the extension groups by caption), shown only once the user types (with an empty search: Home, "Favorites", "Recent" and a hint), only those the user can open (`TableService.CanOpen`: execute the page and, if its table has a source, the source grants access); pages without a category (cards) do not appear. At the top, the user's "Favorites" and "Recent" groups (`PageBookmarkService`, read when it opens; the `Shared/PageBookmark` star in `PageHeader` marks a favorite and records the recent one) There is no separate group for the system: extensions, companies, environments, users… appear under "Administration" like any other page |
| `Shell/PageInspector` | Page inspection (`Ctrl+Alt+F1` or "Inspect page" in the user menu, only with permission to read *Page Information*): a pane on the right of the page, in the same plane (a `Shared/SidePane` kept in view while the page scrolls, not a dialog over it), with the page, its table and extension, who extends it, the filters and the fields of the current record. It reads the state of `Services/PageInspection` (scoped) at every render: `PageHost` sets the page, `CardView` and the route's `ListView` provide their record and filters as functions and release them when unmounted; the home page clears it. `PageInspection.Updated` makes an open pane follow the page: selecting another row of a list shows that row's fields. See [Virtual and metadata tables](sdk/virtual-tables.md#metadata-and-page-inspection) |
| `Shell/NotificationBell` | The user's inbox ([Notifications](sdk/notifications.md#user-notifications-inotifications)), before the theme toggle: a `Ghost` icon button (`data-notifications`, `bell` or `bell-dot`) with a `BbBadge` of the unread count (`data-unread-count`), and a `Shared/SidePanel` on the right (`data-notification-inbox`) with the latest 50 as `BbItem`s (`data-notification`, `data-read`), "Open" (`data-notification-open`), "Mark as read" (`data-notification-read`) and "Mark all as read" (`data-mark-all-read`). `NotificationSignals` refreshes the count in every tab of the user when a message is committed or read in this process; the tab also looks again when it navigates and once a minute. A message from another company opens through the company switch (`SessionEndpoints.SelectUrl`). Not shown without a user code or in the Admin center |
| `Shared/NotificationBar` | Page notices ([Notifications](sdk/notifications.md#page-notices-notify)), above the page in `MainLayout`: a dismissible `BbAlert` per notice (`data-page-notification`) with its message, detail and buttons in a `BbButtonGroup` (`data-notification-action`, and "Don't show again", `data-notification-hide`, for a notice with an id). The bar sticks under the app bar while the page scrolls. It listens to `DialogPresenter.Notified`/`Recalled`, skips the ids the user hid and clears when the address changes. A button that runs a handler first has the card write its pending changes (`Services/PageRefresh.SaveAsync`) and uses `NotificationActionRunner`; when it works the notice goes away and `Services/PageRefresh` reloads the card or the list |
| New model notice | When an extension is installed or removed in the environment (`EnvironmentRuntime.ModelReplaced`), `MainLayout` renders a `BbAlert` with "Reload" (`data-model-replaced`): the open page keeps the previous model until it is reloaded (2026-12-03) |
| `Shell/AccountLayout` | Layout of the account pages (`/account/login`), with `[AllowAnonymous]` |
| `Routes.razor` | Sets the session (environment and company) from the address or the cookies and uses `AuthorizeRouteView`: every page requires a session; in the control plane the layout is `AdminCenterLayout` |
| `Pages/Home` | `/`: the Role Center of the user's profile; in the Admin center, it leads to `environments` |

## Addresses and navigation

Every page has its own readable address (2026-10-10; replaces the old `BbSheet` stack):

- All of them go under the environment prefix, `/{tenant}/{environment}/` (item 2, 2026-10-15; see `docs/environments.md`), which is the
  page's `<base href>`: that is why `PageRoutes` returns **relative** addresses (`customers/C0001`, without a leading
  slash) and the environment's home is `PageRoutes.Home` (`./`). A link with a leading slash would leave the environment.
- `PageRoutes` builds and resolves addresses: the list by its caption (`customers`), the card with the key in the
  route (`customers/C0001`), a new card (`customers/new`), filters in the query string with the filter syntax
  (`?Blocked=Yes&CreditLimit=..5000`). The extension goes first only if two captions collide. The old
  `/page/{tipo}` addresses and the addresses without prefix redirect to the remembered environment. A setup page (`SetupPage<T>`) has no key and no "new": `/crm-setup` is its
  only row, which `PageHost` creates with the default values the first time it is opened (if there is insert permission);
  its card has no "New" or "Delete" and in Ctrl+K it appears with the settings icon.
- The Admin center lives under `/admin/` (2026-11-26, [admin-center.md](admin-center.md)):
  `EnvironmentAddress` recognizes it as the control plane and its base is `/admin/`. An Admin center page requested inside
  an environment (`/default/production/environments`) leads to the same page under `/admin/` with a reload.
- The old addresses of the system screens (`/system/extensions`, `/system/users`, `platform-customers`,
  `platform-background-jobs`, `/my-settings`…) lead to the page that replaces them (`PageRoutes.MovedTo`, with `replace`). If a part has the same name as a list
  (the "Roles" of the user card), the address belongs to the list.
- `Pages/PageHost` is the catch-all route `/{*Path}`: it resolves the address and the key (`TableService.ListAsync` by the
  key fields), checks the execute permission and renders `ListView` (also journals), `CardView`, `WizardView`,
  `DiagramView`, `CalendarView`, `KanbanView` or `GanttView`. A calendar, a kanban, a Gantt, a journal or a wizard
  has a list address (`/booking-calendar`, `/time-journal?BatchName=DEFAULT`, `/set-up-crm`) and the first ones, with a
  key after it, open their card.
- When several lists share a card, `PageNavigation` keeps the record under the list of the current address (`PageRoutes.ListAt`);
  with no such list, `PageRoutes.ListFor` prefers one that does not open filtered.
- `Services/PageNavigation` navigates when opening a row, a related page, a widget or "New", so **the browser's back button
  works** and links can be shared. "Back" goes back through the history if the user came from the app and to the list if
  they entered through a direct link.
- `Services/ListStates` remembers the grid state of each list per circuit.
- Public pages (`[Page(Access = PageAccess.Public)]`): `Pages/Public/PublicPageHost` at `public/{caption}` with the
  `Shell/PublicLayout` layout (no app header, the company name and the environment). A card is a sign-up form
  built with the same `FieldEditor` components (no calculated, system, auto-increment or read-only fields) and
  a "Send" button that inserts the row and shows its key as a reference; a list is a paginated read-only `BbDataGrid`
  with the page's `SourceTableView`. See [Public pages](sdk/public-embedded-pages.md#public-pages).

## List (`ListView`)

- `BbDataGrid` with `ItemsProvider`: `GridRequests` translates the grid request into a `ListQuery` for `TableService`.
- **Always paginated** (2026-10-10), in pages of 10, 20, 50 or 100 or with virtualized infinite scrolling in
  batches of 50, according to `ListBuilder.Paging`. A full table is never loaded. With infinite scrolling the filters
  live in a separate state (`_filterState`) and are set from the pane, not from the header: virtualized Blueprint 4.1.0
  renders "No results" without requesting data if its state has any filter.
- Filters, sorting and selection in every grid; "select all" covers all rows that match the filters.
- **Click on a row** (2026-12-20): a click without a modifier key selects only that row (it becomes the current row
  that the panes, the FactBoxes and page inspection follow) and opens nothing; Shift+click selects the range from the
  anchor row and Ctrl+click (Cmd on macOS) adds or removes a row (Blueprint's `SelectionBehavior="Replace"`). The
  checkbox column appears only while two or more rows are selected: the grid does not drop a column that leaves its
  markup, so `BbDataGridSelectColumn` stays and is collapsed to no width with its content hidden. While the list is
  being edited, the click on an editable cell opens the cell and selects its row (`SelectOnly`).
- **Opening a row** (2026-12-20): only from the link (`data-row-link`) in the key column (the first key column shown,
  or the `OpensCard` key field) or, when that column is not visible, in the first visible column (`ListView.LinkField`).
  The link is only as wide as its text: the rest of the cell selects the row like any other;
  a drill-down always uses the first visible column. "Detail" on the bar opens the single selected row.
- **Read-only by default**; "Edit list" (pencil icon on the bar, with Modify permission) edits cell by cell
  (2026-10-11). The grid is drawn as a sheet: ruled cells of a fixed height (`SheetCell`, `SheetHeader`), the ones that
  cannot be edited shaded, and an outline on the editable cell (`data-edit-cell` with the column title) under the pointer
  and on the open one, whose editor has no box of its own, so the row does not change height. The accept and cancel buttons
  of the open cell are visible on touch screens and, with a mouse, only when they get the keyboard focus. The
  grid's own edit button in every cell is hidden with a cell class (`[&>button]:hidden`, which is why the cell
  content is always wrapped), so there is no pencil per cell (2026-12-20): `EditMode=Cell`, a draft with `TableEntity.Clone()`, Enter or another cell accept the value and
  `CommitCellAsync` copies it to the row, which stays in `_modified`; the row is written when leaving it (2026-10-17:
  `LeaveLinesAsync` from `EditCellAsync` towards another row, stop editing, reload, `BeforeRun` of the actions, New and
  `RegisterLocationChangingHandler`) checking `SystemModifiedAt` (`ModifyRowAsync`): the row is read again with its
  version, must still have the `SystemModifiedAt` the list loaded and is saved with that version, so a change by someone
  else is rejected with the standard error (`DF0382`); Escape discards. Deleting the selection also deletes the rows only
  if they still have the `SystemModifiedAt` the list loaded, and the card deletes its row only with the version it read. `ProvideAsync`
  keeps the in-memory instance of an unwritten row when changing page or sorting, and `NavigationLock` asks for
  confirmation when reloading or closing with unwritten rows. The same `Shared/SaveStateBadge` as on the card says next to
  the title, or in the action bar of a part, whether the rows are pending, being written, written or rejected
  (`data-rows-save-state`). In a part, `RecordHost` (cascaded from the card)
  writes the header before New, before opening a cell or a line and before an action. Key, calculated fields, variables, system fields and `ReadOnly` fields are not editable, nor are the cells
  blocked by `list.Editable`/the column's `Editable` (`RowEditable`).
- Page variables: columns without sorting or filtering; `ProvideAsync` computes them with `PageRecordsRunner` for the requested
  range and `CommitCellAsync` recomputes them for the changed row. A column with `Visible` leaves the cell empty in the
  rows that do not meet it.
- **Inline insertion** with `[Page(DelayedInsert = true)]`: "New" adds a line at the top of the grid that is inserted when
  leaving it. See [Pages: addresses, navigation and saving](sdk/pages.md#inline-insertion-delayedinsert).
- **Drill-down** (2026-12-03): with `list.DrillDown<TLista, T>().Link(…)`, the first column is the link and clicking it
  navigates to that list with the row's filters in the address (`PageNavigation.OpenList`); an empty value filters by `''`.
  This is what lists over a [query](queries.md) use, which have no card and no "New", "Edit list" or "Delete"
  (`TableService.Can` only grants reading).
- **Search** (2026-12-03, item 4.1 of the review): the magnifying glass on the bar (in the filters section, before "Filters" and without a
  separator, so that the bar fits in one row at 1280 px; there is none in parts, and with marked rows it only shows if it is already open) opens a `BbInputGroup` with `BbInputGroupInput` (`UpdateTiming.Debounced`, 300 ms); Escape or the "x" clear and
  close it. The text searches at once in the `SearchIn` fields or, without it, in the visible searchable columns
  (`FieldMetadata.IsSearchable`): contains in texts, the enum value whose display name contains it, and
  equality in numbers, dates and yes/no when the text parses as that type. It travels as one more filter
  (`ListFilter.Search`), so the count, "Filtered", "select all", delete, actions, Excel and totals
  respect it. It does not go in the address (accepted answer of the plan): `ListStates.KeepSearch` remembers it when coming back
  from a card in the same circuit. `list.Searchable(false)` removes the magnifying glass.
- **Drill-down links** (item 4.2): the value of a FlowField is a `Link` button
  (`Pages/DrillDownValue`, `data-drill-down`) in cells, the FastTab header, FactBoxes and the read-only
  card; clicking it opens the list of the source table filtered by the parts of its condition for that row
  (`FlowFields.DrillDownFilters`, `Services/DrillDowns`, `PageNavigation.OpenList`), with the filters in the address. The
  list is `[Table(DrillDownPage = …)]` or the first list of the table; without permission to open it or read the table, the value
  is rendered without a link.
- **Full lookup list** (item 4.3): next to the dropdown of a relation, a button (list icon,
  `data-full-list`, "Select from full list") opens `Pages/LookupDialog`: the list from `[Table(LookupPage = …)]` (or the
  drill-down one) in picking mode (`ListView.Picking`: no header, actions, FactBoxes or editing; a marked row,
  double click or "OK" pick it) with the filters of the active relation as fixed filters. The picked value goes in as if it had been
  chosen in the dropdown. "New" only appears if that list inserts inline (`DelayedInsert`). In a cell of the
  list being edited (`FieldEditor Compact`) the button is not shown: the dropdown needs the column's width.
- **Journal** (`WorksheetPage<T>`, 2026-12-03): `ListView` with `Page.Kind == Worksheet`. Always in edit mode (without the
  "Edit list" icon); the batch is the filter on its field in the address, which `ListView` sets apart from the pane's filters
  (`_gridFilters`) and adds to the fixed ones together with the user's (`WorksheetService.Filters`); without a batch, `OpenBatchAsync` goes to the
  user's last one or to the first one with `PageNavigation.Replace`. The batch selector is a `BbSelect` inside the
  "filters" section (`data-batch`); choosing another one writes the current lines and navigates to its address. "New" adds the line at the end
  (`_lines.Add`, after the database ones in `ProvideAsync`, moving to the last page) with `WorksheetService.Prepare`;
  once inserted it is no longer in memory only. The actions carry the batch in `ActionTarget.Batch`/`BatchKey`.
- **Column widths** (2026-12-04): Blueprint lays the table out with `table-fixed` and `w-full`, so a column without a
  width only got a share of the space left and its content was cut off with no horizontal scroll. Every column now has a
  width: the user's (personalization), else the page's (`list.Column(…).Width(px)`), else one computed by
  `Services/ColumnWidths` from the title and the kind of value (text by its `MaxLength`, dates, numbers, enums by their
  longest caption; between 80 and 360 px). When the widths fit, the table stretches them to fill the card; when they do not,
  the table is wider than the card and its container scrolls horizontally. Cells are `truncate` (an ellipsis when the value is
  longer than the column). Every list can be resized by dragging a header edge (`Resizable`, `MinColumnWidth` 80); the width is
  saved for the user unless the page is not personalizable or the list is picking. An editable cell's click area is the whole
  cell. Walkthrough: `tests/e2e/columns.mjs`.
- **Totals bar** (`Shared/ListTotals`, 2026-11-13): under the grid, inside the same card, a `BbItem` per column
  with `Total()` (and the count with `ShowCount()`), aligned to the right. `BbDataGrid` has no table footer (its
  `Aggregate` only works when grouping in memory), so the totals do not go under each column. `ListView` requests them from
  `TableService.TotalsAsync` in the background when it recounts (new filters, reload, row written) and, with marked
  rows, also those of the selection. See [Lists: filters, views, totals and search](sdk/lists.md#list-totals).

## Card (`CardView`)

- Field groups laid out as collapsible cards, FastTabs or tabs (`CardBuilder.Layout`); two columns, three from `2xl`.
  Both cards and parts collapse and expand (`Shared/FoldableCard`); the state is remembered per page
  during the circuit (`CardFolds`).
- `FieldEditor` renders the Blueprint control that fits each field (`FieldControl` by type or the one requested with
  `.Control(...)`) and validates on every change; a rejected value stays in the control next to its error while the row keeps the previous
  one, and the error goes away as soon as an accepted value is entered, also the previous one; `FieldValue` renders read-only (cells, FactBoxes, FastTab headers).
  A field with a tooltip (the page's `.ToolTip(…)` or the table's `[ToolTip]`) has its caption underlined with dots and
  wrapped in `BbTooltip` (`data-tooltip` with the field key); in a list the column header does the same, and a column
  without a tooltip shows its `.Help(…)` there. `[Page(AboutText = …)]` adds an *info* icon button next to the title
  (`PageHeader`, `data-action="about-page"`) whose tooltip is the text.
  Catalog in [components.md](components.md). The table's [field properties](data.md#field-properties)
  (`[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`) are checked on validation and their error appears under
  the field with `BbFieldError`, like those of the [validation rules](sdk/validations.md); the value is not accepted and the card stays "Not saved".
- **Autosave** (2026-10-10 and 2026-10-17): no Save button. The card logic (row, version, pending
  changes, per-field errors, insertion when the key is complete, saving and `Visible`/`Editable` rules) lives in
  `DotFoundry.Runtime/Pages/CardSession`, without UI, and it is the same one the [test kit](extension-testing.md) uses
  (2026-11-13); `CardView` adds navigation, notices and the exit lock on top. An accepted field stays in the
  record (`CardView.Validated` → `CardSession.ValidatedAsync` marks it pending and recomputes the variables); the record is written with `FlushAsync` when leaving
  (`RegisterLocationChangingHandler`, without changing the address inside the handler; it blocks leaving if it fails or if a
  new row has a half-filled key, and the second time it lets the user leave), before an action (`SaveBeforeActionAsync`), on
  reload (`ReloadAsync`) and when a part requests it (`RecordHost.EnsureSavedAsync`, cascaded to its `ListView` components).
  A new row is inserted when its key is complete (`AutosaveAsync`, one save at a time) except with `DelayedInsert`, and the
  address changes to its own with `PageNavigation.Replace` (it does not count as a history step, so "Back" knows whether there is
  somewhere to go back to) without unmounting the card; the parts are mounted with the address the card was opened with
  (`PageElementsView.RecordKey`), so they are not rebuilt on insert even when a virtual table's source gives the row another
  `SystemId`. With `DelayedInsert` and a complete key, the row actions are enabled and `SaveBeforeActionAsync` inserts the
  row before running one. Indicator `Shared/SaveStateBadge` (`data-save-state`: `pending`, `saving`, `saved`, `error`), drawn as saving before the write starts, also when leaving the page. `NavigationLock`
  (`ConfirmExternalNavigation`) warns before reloading or closing with unwritten changes.
- Relations with `FieldControl.Lookup` (`BbCombobox` with search and loading in batches of 50); a `[UserCode]` field uses the
  same lookup over the users (`IUserDirectory`, "CODE · Name") and, with no directory registered, a text box; calculated
  fields are always read-only. The dropdown uses the relation that applies to the row (`RelationChecks.RelationFor`:
  with conditional relations it changes table, and with none active the field is a text box) and filters with its `Where`; it
  reloads if the relation or the row values its `Where` reads change.
- Rename (2026-12-03): in a table with `AllowRename`, the key of a saved row is edited like any other field
  (`CardSession.CanRename`); when it is accepted, `CardView` confirms with `DialogService.ConfirmAsync` ("Do you want to rename the
  record?"), `CardSession.RenameAsync` first writes everything else pending with the saved key and calls
  `TableService.RenameAsync`, and the address changes to the new key with `PageNavigation.Replace`. On cancel, the key
  reverts to the saved one (`CancelRename`). A `FlushAsync` with the key changed also renames (the test kit).
- Dynamic pages: `VisibleGroups`/`Shown` apply the `Visible` of groups and fields to the row on screen; `Editable`
  looks at `_stored` (the saved row, refreshed on read and on save) and with the page locked an *Info* `BbAlert`
  (`data-read-only`) is rendered with the message from `card.Editable`. Variables are computed on read and after each save
  (`ApplyRecordAsync`). `PageActions` receives the row (`Record`) and disables or hides actions with `Enabled`/`Visible`.
  `FactBoxView` computes the FactBox variables on a copy of the row.

### Questions and triggers in the interface

- `MainLayout` hooks `BlazorDialogSurface` to the circuit's `DialogPresenter`: the questions from code
  (`Dialog.ConfirmAsync`, `StrMenuAsync`) appear with `Shared/QuestionDialog.razor` through `DialogService` (*Yes*/*No* buttons
  with `data-autofocus` on the default answer, or `BbRadioGroup` with *OK*/*Cancel*). When the circuit closes, the pending ones
  are canceled.
- `ListView` and `CardView` call `IOnOpenPage` in `OnInitializedAsync`, before reading rows (if it refuses, `BbEmpty` with the
  reason and *Back*); `ListView` adds its hidden filters to the fixed ones and puts the default ones in the columns. The new
  card (`CardSession.NewAsync`) and the new inline line call `IOnNewRecord`. In the `LocationChanging` handler,
  after writing what is pending and unless `PageNavigation.OpeningChild` says that a child page is being opened,
  `IOnQueryClosePage` is called.
- `FieldEditor` receives `Assist` on fields with `AssistEdit`: an *Outline* icon button (`ellipsis`) to the right of the
  control, in a flex `div` that, without it, is `contents`. Whatever the method leaves in the row goes through the field's normal change.
  Details in [dialogs-triggers.md](dialogs-triggers.md).
- Lookups from code (`LookupAsync`, `LookupManyAsync`) open `Pages/LookupDialog.razor`, the same dialog as "Select from
  full list", with the code's filters fixed; with several rows the list keeps its selection checkboxes (`ListView.PickMany`)
  and *OK* returns the marked rows. A modal card (`RunModalAsync`) opens `Pages/ModalCardDialog.razor`: the card's visible
  groups as `FieldEditor` grids over a `CardSession`, the key read-only, the changes pending until *OK* writes them
  (`data-modal-ok`, `data-modal-cancel`). The same dialog creates records: on a card with
  [`NewDialog`](sdk/pages.md#creating-in-a-dialog-newdialog), `PageNavigation.OpenNew` opens it with the fields of
  `CardSession.NewDialogGroups` and `DeferInsert`, *Create* calls `CardSession.CreateAsync`, and then the new card opens.
- A lookup over a temporary table opens the same `LookupDialog` with `TemporaryRows`: `ListView` lists, filters, sorts and
  totals those rows in memory (`TableService.ListInMemoryAsync`, `TotalsInMemoryAsync`) and offers no New, Edit list or
  Delete ([Temporary tables](sdk/temporary-tables.md)).
- A progress window from code (`OpenProgress`) is `Shared/ProgressWindow.razor`, opened by `BlazorDialogSurface` through
  `DialogService` only when the work is still running after 300 ms, without a close button and closed only by the code:
  `BbProgress` with "{0} of {1}" (a `BbSpinner` when there is no total), the step text and *Cancel*, which asks the code to
  stop and turns into "Cancelling…". It repaints at most every 150 ms (`data-progress-window`, `data-progress-count`,
  `data-progress-text`, `data-progress-cancel`; [Progress windows](sdk/progress-windows.md)).

## Action bar

`Shared/PageHeader` (breadcrumbs, title, badges) and, below it, `Shared/ActionBar` (2026-10-10): a
`BbButtonGroup` in a single row, with flat buttons (`Ghost`, `Small`) centered. Below `sm` the row does not wrap: it
scrolls sideways, so labels stay on one line and the page never overflows.

- Each section is a `Shared/ActionGroup` with `Position` (tens: filters 10, New 20, selection 30, page actions
  40/41, Back 50) and is hidden with `Visible="false"`, never with `@if`, so that `ActionBarSections` renders the separator
  only between visible sections.
- On the right (`Trailing`), only icons with a tooltip: details, edit list, Excel, personalize, reload and the panes
  (left and FactBoxes). What belongs to the list and not to the records goes here so that the bar fits in one row at
  1280 px also with selected rows (2026-12-03; the `actionbar.mjs` walkthrough checks it at that width).
- Reload and the FactBox pane are `Shared/RefreshButton` and `Shared/FactBoxToggle` on every page that has them.
- `Shared/PageActions` renders the page actions: the promoted ones as `BbButton`, the rest in a
  `BbDropdownMenu` per area with submenus per group; it handles confirmation, notifications and errors. The card saves before
  running and is read again afterwards; the list is reloaded. After an action, as with the reload button, the subpages are
  reloaded too, in the content and in the FactBox pane (`Services/PageRefresh.RequestAsync`); an action of a subpage only
  reloads that subpage.
- When an action fails with several errors, or with one that offers actions, `PageActions` also opens `Shared/ErrorsSheet`:
  a `Shared/SidePanel` with a `BbItem` per error (the record's table and key and the field's caption, the
  explanation and the buttons in a `BbButtonGroup`). "Show record" opens the record's card, an "open page" action
  navigates to the list or card with its filters, and a fix runs with `ErrorFixRunner`; a fix that worked shows a check
  and reloads the page, and one that failed shows its error under the item ([Errors and protected work](sdk/protected-work-errors.md)).
- Without permission there is no button: without insert there is no New, without delete there is no Delete, and areas without allowed actions are not rendered.
- Keyboard shortcuts (`[PageAction(ShortcutKey = "Ctrl+Shift+P")]`): `PageActions` with `Shortcuts` (every page view except
  an embedded list) pushes a layer on the scoped `Services/ActionShortcuts`, which registers each key once with Blueprint's
  `IKeyboardShortcutService` (also inside inputs); only the topmost layer handles a key, so a lookup or modal card over a
  page takes its keys and gives them back when it closes. A key runs only an action that is shown and enabled, as a click
  would, and first leaves the field being typed in (`wwwroot/js/shortcuts.js`), so that its value is saved before the action runs. The key is shown with `BbKbd` in the button's tooltip, with `BbDropdownMenuShortcut` in the menu, and in
  `aria-keyshortcuts` ([Actions](sdk/actions.md#keyboard-shortcuts)).

## Panes, parts and FactBoxes

- `FilterPane`: collapsible filter pane on the left, with the filter syntax (`Services/ListFilterSyntax`
  delegates to `FilterExpression`), which writes into the grid's `DataGridState.Filtering`. It shows only the fields with a filter
  and those added with "Add filter" (`_added`; "Remove" takes them out). An enum uses `BbMultiSelect` (`A|B`) and a field
  with `[TableRelation]` uses `Pages/FilterLookup` (`BbMultiSelect` with server-side search, batches of 50); the text
  box is left for the rest and for expressions that are not lists. No placeholder texts in the boxes. A compound expression goes into the
  grid as `FilterText` (an `Equals` condition with the filter text; the header editor tolerates it) and `GridRequests`
  passes it to `ListOperator.Matches`; `PageRoutes.FilterQuery` writes it as is in the address. At the top, the page's
  views (`PageLayout.Views`: an *All* button and one per view, the active one highlighted, navigate to their address) and, if the table
  has `[FlowFilterField]` fields, the *Filter totals by* section. `PageHost` resolves the filters again when only
  the query string changes (`LocationChanged`), because Blazor does not repeat route parameters that are equal.
- Column filter menu (2026-12-20): in a list with the filter pane, each filterable column header has a filter icon
  (highlighted while the column has a filter) with a menu instead of the grid's own filter popover: *Filter…* opens
  the pane with that column's box shown and focused (`FilterPane.Reveal`), *Filter by this value* sets the selected
  row's value in that column as its filter (`''` when empty) and shows it in the pane. A subpage has no pane and keeps
  the grid's own column filters.
- `FactBoxArea`/`FactBoxView`: right side panel, collapsible with the FactBoxes button, which follows the selected row.
  Before a row is selected each FactBox shows one muted line ("Select a row to see …") instead of an empty-state block.
  With `Attachments()` on the page it adds the *Attachments* card (`Pages/AttachmentsBox`): a `BbItem` per file with
  download and delete (confirmed with `DialogService`) and a multiple `BbFileUpload` to attach; the download buttons
  are links with `download` so that the Blazor router does not intercept them. The download is the `/files/{id}` endpoint
  (`DotFoundry.UI/FileEndpoints`, requires a session and takes the environment and company from the cookies, like `Routes.razor`).
- With `ChangeLog()` on the page, the *Change Log* card (`Pages/ChangeLogBox`, 2026-11-20): the last ten changes of
  the row as `BbItem` (icon per type, field caption, "old → new", who and when) and "Show all changes", which
  navigates to *Change Log Entries* filtered by the table and the `SystemId`. Before reading it flushes the change log queue, so what was
  just saved already shows; it is read again when the row changes and after each save (`SystemModifiedAt`). It is only rendered if
  the acting user can read `change_log_entry` (`ChangeLogFactBox.Allowed`); its personalization key is
  `FactBoxKeys.ChangeLog`.
- `[Media]` fields: `FieldEditor` uploads the file with `FileStorage.SaveAsync` and sets its id as the value (with *Remove* to
  clear it); `FieldValue` renders `BbImage` with `/files/{id}` (`Image` control) or a download link with the name (`File`).
- `ListPartPage<T>` parts placed with `Part<T>()` and linked with `.Link<TPart>(...)`: the link is a fixed filter
  (`ListView.FixedFilters`) that the new card inherits (`DotFoundry.Runtime/Pages/PartLinks`).
- Composite pages (2026-11-25): `Pages/PageElementsView` renders the content of a card or a list as the page's element
  tree (groups, parts, the table, rows of 12 columns with `Services/ElementSpans` and tabs with
  `BbTabs` inside a `BbCard`), in order; whoever uses it tells it how its groups are rendered (`GroupRun`: the card edits them,
  the list shows the selected row read-only with `BbItem`) and its table (`Repeater`). A part of the content goes
  in `Shared/FoldableCard`: a `ListPart` as an embedded `ListView` and a `FactBox` with `Pages/PartFactBox`. The left
  pane (`PaneSide.Start`, pane button to the left of the bar icons) is `FactBoxArea` with
  `Area = Start`, without the system FactBoxes. The rows chosen in the page's `ListPart` parts are stored in
  `Services/PartSelections` (per page), which notifies the parts with `FromPart` so that they follow that row.
- `Shared/SidePane` animates the width of the side panels with Tailwind transitions and unmounts the content when
  closed; `Services/PagePanes` (scoped) remembers whether each pane is open. Its `Width` (`w-72`, `w-80` or `w-96`)
  applies from `lg`; below it an open pane is full width in the stacked page and a closed one is not shown.

## Role Center

`Pages/RoleCenters/RoleCenterView`: Blueprint Dashboard Grid with 12 columns and 40 px rows, with an edit mode (move,
resize, remove and add widgets). Widgets: `CueWidgetView`, `ListWidgetView`, `ChartWidgetView`,
`LinksWidgetView`, inside `WidgetHost`. The data is computed by `WidgetDataService` in SQL; `Services/WidgetNavigation`
opens the filtered list when an indicator is clicked. See [Role Centers and widgets](sdk/role-centers.md).
Since 2026-11-13 `ChartWidgetView` also renders lines (`BbLineChart`), areas (`BbAreaChart`) and stacked bars, with
one series per value and a legend; each point is a `ChartPoint` with fixed properties `S0`…`S7`, because Blueprint reads the
data through reflection. `CueWidgetView` also renders value widgets and, if the indicator is compared with another period,
the variation in a `BbBadge` (`SoftSuccess` or `SoftDestructive` according to `Better`). The browser time zone is read by
`Routes.razor` when the circuit opens (`wwwroot/js/timezone.js`) and stored in `UserTimeZone`. The browser side of
passkeys is `wwwroot/js/passkeys.js` ([Passkeys](security.md#passkeys)).

## Wizards

`Pages/WizardView` (2026-12-03) renders a `WizardPage<T>`: `PageHeader`, and in a `BbCard` a `BbStepper` (horizontal, or
vertical with `WizardLayout.Vertical`) with the steps shown for the current state (`WizardRunner.Steps`), each one
with its paragraphs (`BbTypographyP`) and its fields (`FieldEditor`, like the card). `BbStepper` is not a form: the
Cancel, Back, Skip (`Optional` step), Next and Finish (or `FinishCaption`) buttons are our own and call `WizardRunner`; the
error of a step appears in a `BbAlert`. Next and Back move from the current step through the recomputed list (a change can
show or hide steps with `When`). With something entered, leaving within the app asks (`RegisterLocationChangingHandler` +
`DialogService.ConfirmAsync`) and reloading or closing warns (`NavigationLock`). What `FinishAsync` requests is delivered by
`Services/ActionOutcomes`, the same service that `Shared/PageActions` uses (messages, dialogs, pages, download and
address); with no pages to open, it goes back.

## Diagrams

`Pages/DiagramView` renders a `DiagramPage<T>` with **Z.Blazor.Diagrams** (MIT). The canvas is `DiagramCanvas` and the nodes and
labels are Blueprint components (`Pages/Diagrams/EntityNodeWidget` with `BbItem`, `LinkLabelWidget` with `BbBadge`);
`DiagramStyles` translates each `FieldStyle` into theme variables and Tailwind utilities. It is the accepted exception to "only
Blueprint": `App.razor` loads `_content/Z.Blazor.Diagrams/style.min.css` (the structural one; not `default.styles.css`),
`script.min.js` and the patch `wwwroot/js/diagrams.js`. See [Diagrams, calendar, kanban and Gantt](sdk/diagrams-planning.md#diagrams-diagrampaget).

## Calendar, kanban and Gantt

Three Blueprint views without third-party libraries (2026-10-15), with the same header, action bar (New, Open, page
actions, reload, FactBoxes) and error alert as the diagram, on top of `DotFoundry.Runtime/Planning/PlanningService`.
What the three share (current row, card, FactBoxes, reading and saving with the error on the page) is their base class,
`Pages/Planning/PlanningViewBase`:

- `Pages/CalendarView`: `BbScheduler` (day, week, work week, month; resources as lanes with their filter). Each appointment
  is a `Pages/Planning/PlanningEvent` (the `SchedulerEvent` with its row and its style). `OnEventChange` saves move,
  stretch, the editor (title, times, resource) and delete; if it fails, `Cancel`, and the Scheduler keeps its editor open with the
  rejected change. Creating in an empty slot navigates to the new card with the start and the resource as default values
  (`PlanningService.NewDefaults`). The `EditorContent` shows the appointment and "Open card". Times in UTC (`TimeZoneId="UTC"`).
- `Pages/KanbanView`: one `BbCard` per column with a `BbSortable<TableEntity>` connected through `Group`; `OnRemove` stores
  the card that leaves and `OnAdd` places it and calls `MoveCardAsync`; `OnUpdate` reorders (only with an order field). On
  error the board is read again. Click selects, double click opens the card.
- `Pages/GanttView`: `BbGantt<GanttTask>` with columns (title as a tree and the fields), dependencies, zoom, today and non-working
  days. `OnTaskChange` (move, stretch, progress) and `OnDependencyCreate` save or cancel; `OnDependencyClick`
  selects the arrow for **Delete dependency**.

Cards and appointments are `Pages/Planning/PlanningItem` (`BbItem`, or the minimal version inside an appointment) with the
color stripe from `PlanningStyles` over the theme variables. See
[Diagrams, calendar, kanban and Gantt](sdk/diagrams-planning.md#calendar-kanban-and-gantt).

## Excel in lists

`ListView` puts on the right of the bar (`Trailing`, 2026-12-03; it used to be the `excel` section in the center and split the
bar into two rows at 1280 px) a `BbDropdownMenu` whose trigger is a spreadsheet icon with `BbTooltip` (the
tooltip inside the menu trigger, as the Blueprint guide nests it in a dialog): *Export
to Excel* exports the view (`_view`, the grid's last query without range) or the selection and downloads with `ActionDownloads`;
if it exceeds the limit, it confirms and queues it to the inbox. *Import from Excel* reuses `ActionFileDialog` (the `.xlsx`) and
`ActionOptionsDialog` (virtual table `excel_import_options`: mode and *Validate only*); with errors, a confirmation
dialog offers the workbook with the *Error* column, and when finished the list is reloaded. Each entry only appears if the
page allows it, there is an engine and the user has permission. See [Excel and copy company](sdk/excel-copy-company.md#excel-from-lists).

## Reports

`Pages/ReportRequestPage` (`reports/{name}`, `PageRoutes.ForReport`) is the request page of a report: options with
`FieldEditor`, filters per level with the filter syntax, a background switch and *Preview*, *PDF* and *Excel* buttons; the
preview is an `iframe` with the PDF served `inline`. Ctrl+K mixes reports with pages in the group of their
category (printer icon) and `Shared/PageActions` puts the `[PageReport]` entries in the *Reports* area of the bar (or as a
button, if promoted): from a card they pass the row (`?record=`) and from a list the selection through a circuit
token (`Services/ReportLaunches`, `?records=`, up to 1,000 rows). The inbox is the ordinary *Report Inbox* page. See
[reports](reports.md).

## System screens

Since 2026-10-15 (decision: "normalize the system things… as screens in the search, not as something special")
there are no hand-made screens: extensions, companies, environments, users, roles, permissions, API clients, background
jobs and "My settings" are pages declared like those of an extension, with their list, their card, their actions and
`UsageCategory.Administration`. Their tables are virtual or have a source ([Virtual and metadata tables](sdk/virtual-tables.md#virtual-tables-and-sources)):

| Page | Address | Table and source | Who opens it |
| --- | --- | --- | --- |
| `ExtensionPackageList` (Runtime) | `extensions` | `extension_package` with `ExtensionPackageSource` | platform staff and owners of the environment's organization |
| `CompanyList` (Runtime) | `companies` | `company` with `CompanySource` | whoever has permission to read `company` |
| `PlatformEnvironmentList` / `PlatformCustomerList` (Runtime) | `/admin/environments`, `/admin/organizations` | virtual over the control plane | `IAdminCenterAccess` (platform staff and owners) |
| `JobQueueEntryList` / `JobQueueLogEntryList` / `JobQueueCategoryList` (Runtime) | `job-queue-entries` (and `background-jobs`, which leads there), `job-queue-log-entries`, `job-queue-categories` | `job_queue_entry`, `job_queue_log_entry`, `job_queue_category`: the environment's [job queue](job-queue.md) | whoever has permission to read those tables (`JOBQUEUE` set) |
| `PlatformBackgroundJobList` (Runtime) | `/admin/operations` | `platform_job_queue_entry`, virtual: environments, validations and other platform jobs | `IAdminCenterAccess` |
| `ApiSubscriptionList` (Runtime) | `api-subscriptions` | `api_subscription` with `ApiSubscriptionSource` (read and delete only: the client creates them through the API) | whoever has permission to read `api_subscription` |
| `PlatformUserList`, `PlatformRoleList`, `PlatformPermissionSetList` (Security) | `users`, `roles`, `permission-sets` | virtual over Identity and OpenIddict | platform staff and owners of the environment's organization |
| `PlatformApiClientList`, `OrganizationMemberList`, `CenterUserList` (Security) | `/admin/api-clients`, `/admin/members`, `/admin/platform-users` | virtual over OpenIddict, `customer_member` and Identity | `IAdminCenterAccess` (*Platform users*, staff only) |
| `UserSettingsCard` (Security) | `my-settings` | virtual, the user's row | anyone with a session (LOGIN set) |
| `TableInformationList`, `FieldInformationList`, `PageInformationList` (Runtime) | `table-information`, `fields`, `page-information` | virtual over the environment's model ([metadata](sdk/virtual-tables.md#metadata-and-page-inspection)) | `PAGE INSPECTION` or `SUPER` set |
| Hangfire dashboard | `/jobs` | — | `Administrator` and `Technician` |
| `Pages/Account/LoginPage` | `/account/login` | — | Anonymous |

The security pages belong to the `dotfoundry.security` system extension, which is loaded in every environment
(`PlatformOptions.SystemExtensions`). The account pages are the only custom Razor pages and the only ones without an environment prefix
(`[PlatformPage]`).

## Checking a UI change

After touching screens, run the matching Playwright walkthrough against the development host
([development.md](development.md#browser-walkthroughs)) and review the screenshots in light and dark.

## Languages

Every UI text goes through `@T("…")` with its translation in `DotFoundry.UI/Translations/ui-core.es.json` or
`ui-shell.es.json`; metadata captions arrive already translated, a page's layout is rendered with
`page.Text(…)` and Blueprint's internal texts come from `DotFoundryBbLocalizer` (`blueprint.es.json`). The user chooses
language and region in "My settings" (`my-settings`, avatar menu). Details in [Languages and regional formats](languages.md).

## File viewer

`Shared/FilePreview` (2026-11-13) shows a file from storage: a PDF in an `iframe` pointing to
`files/{id}?inline=1` (the approved exception), an image with `BbImage` and, for everything else, a `BbEmpty` with *Download*;
at the top, the name with *Open in a new tab* and *Download*. It is used by the `Preview` control of a `[Media]` field (`FieldEditor`
and `FieldValue`), the *Preview* FactBox of a list (`FactBoxArea`, which follows the row) and the attachments viewer
(`AttachmentsBox`, a `Shared/SidePanel` with previous and next).

## Personalization

`Shared/PersonalizeSheet` is the "Personalize" panel (2026-11-13): a `Shared/SidePanel` on the right with one section per list
(columns, groups, fields of each group, parts, FactBoxes), each one a `BbSortable` with a drag handle and a
`BbSwitch` to show (disabled for locked items). With permission to modify `dotfoundry.page_personalization`, a
`BbSelect` "Personalize for" (me or a profile) appears. `ListView`, `CardView` and `FactBoxArea` render from
`PersonalizedLayout` (DotFoundry.Runtime) on top of the personalization given by `PersonalizationService.LoadAsync` (profile with
user on top): the `BbDataGrid` columns carry `Visible`, `Order` and `Width`, with `Reorderable` and `Resizable`
(`OnColumnReorder`/`OnColumnResize` save for the user); the card uses `VisibleGroups` (order, collapsed state and visible
fields) and `Parts`. Column visibility goes in this panel and not in `BbDataGridColumnVisibility`, so that
cards, parts and FactBoxes are personalized the same way. Guide in [Icons, usage categories and personalization](sdk/icons-personalization.md#personalize-a-page).

## Embedded pages

`Pages/Embed/EmbeddedPageHost` (`/{tenant}/{environment}/embed/{page}`, `[AllowAnonymous]`) with `Shell/EmbeddedLayout` (no App
Bar, search or menus) redeems the signed link and renders the card read-only (groups with `FieldValue` and parts with
`ListView ReadOnly`, no action bar and no opening rows) or the diagram with `DiagramView ReadOnly` (no header or bar, the
nodes do not move and double click does not navigate). Details in [security](security.md#embedded-pages).

