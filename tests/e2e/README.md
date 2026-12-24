# Browser walkthroughs

Playwright scripts that sign in to the development host and click through what a person would see. They all sign in
as the development administrator (`signin.mjs`); `platform.mjs` holds the helpers that create permission sets, roles,
users and M2M clients from their cards; the home page (`/`) is the profile's Role Center. Every script fails on any
console error or 4xx/5xx response.

## Scripts

- `smoke.mjs`: new card, trigger validation, sorted list, filter from a column header menu, selection and delete, page palette (empty until the user types, then searched).
- `list-selection.mjs`: list rows. A plain click only selects one row (no checkboxes), also on the blank part of the
  key cell; Ctrl+click adds rows and the
  checkbox column appears from two; the key column's link opens the card; "Edit list" draws a sheet
  with no pencil per cell, and an open cell selects its row and keeps the row's height; the column menu's "Filter by this value" and "Filter…" open the filter pane on that column; the page
  inspector (Ctrl+Alt+F1) is a pane beside the list that follows the selected row. Seeds and removes LS01…LS04.
  `rows.mjs` holds the helpers the other scripts use to select a row (`selectRow`) and open it from its link (`openRow`).
- `new-dialog.mjs`: "New" on a card with `NewDialog` (companies, roles, users) asks in a dialog and inserts only on Create;
  a card without it opens empty and inserts when its key is complete. Creates and removes ND01 and ND-ROLE.
- `columns.mjs` (with Northwind CRM installed): list column widths. At 1280 px the accounts list scrolls horizontally
  instead of cutting columns and its last column is reachable; at 2560 px the Profiles columns stretch to fill the card and
  in a 640 px window they scroll; dragging a header edge widens a column, the width survives a reload and "Restore default"
  brings the computed one back. Screenshots `columns-*` in light and dark.
- `scroll.mjs`: infinite scrolling over 130 rows and filtering from the filter pane. Seeds its 130 customers
  S001…S130 with psql and deletes them at the end.
- `extensions.mjs` (with `PKG=` pointing at the package): lifecycle of an installable extension from the *Extensions*
  page (opened from Ctrl+K, no "System" group; `/system/extensions` redirects): upload the `.nupkg`, wait for the
  Hangfire validation, install, create a row in the newly loaded table, uninstall and reinstall keeping the data.
- `branding.mjs`: the Admin center *Branding* page. A Lucide icon that does not exist and theme variables outside
  `:root`/`.dark` are rejected when Apply saves; app name, icon, primary color (from the color picker) and a pasted
  variable reach the admin center, the environment header, the drawn tab icon (versioned address) and dark mode;
  *Reset to defaults* empties everything. Screenshots `branding-*`.
- `file-storage.mjs`: the Admin center *File storage* page (in the sidebar, Database store, *Test connection*), the
  *File stores* list, the *Private network* allow-list (an entry with link-local addresses is rejected, a valid one is
  saved, listed and deleted) and the *Files* group of the environment card. Screenshots `file-storage-*`.
- `theme.mjs`: light and dark theme on home, the Ctrl+K palette, list, card and extensions; also checks that the
  Command has an opaque background.
- `stack.mjs`: URL navigation. A row's card opens from its key link, a plain click on the row only selects it, and the card has a readable address (`/customers/C001`); browser back and "Back" return
  to the list; old addresses redirect; a new row inserts itself once the key is complete and its address switches to
  the row's without losing focus; later changes stay pending; a validation error keeps what was typed; reloading and
  leaving the page write pending changes. "Edit list" edits cell by cell: clicking a cell opens it with focus inside,
  Enter accepts it, the row is written when leaving it (not before) and Escape discards it.
- `actions.mjs`: page actions. In the list: block the selection with confirmation, a business error that rolls back
  and shows on the page, a page action from the "Reports" menu, a navigation action that stacks another list; on the
  card, a row action that saves pending changes first (creates and deletes its own rows AC01…AC03).
- `relations.mjs`: relations and FlowFields. An invoice picks its customer from a searchable dropdown, the customer
  name arrives as a FlowField, the customer list shows balance and invoice count and sorts by balance, and the foreign
  key prevents deleting a customer with invoices.
- `rolecenter.mjs`: Role Center home. Cues with figures; a cue and a chart segment open the filtered list as a layer;
  a row of the summary list opens its card; edit mode removes and adds widgets and saves the layout per user; the
  default is restored and the profile is switched.
- `profiles.mjs`: profiles. A profile whose Role Center is not installed (seeded with psql) is gone once home loads;
  the profile list and card show Role Centers by caption only; the profile card picks its Role Center from a dropdown
  of the installed Role Centers (Acme and Northwind included); the development administrator, platform staff and not a member, is on the Users page
  because they entered the environment; a profile chosen in "My settings" opens its Role Center at home and shows on the
  user card, which changes it back (leaves profiles and the administrator's profile as they were).
- `parts.mjs`: side panes and parts. Filter pane with its syntax, FactBoxes that follow the selected row and collapse,
  and the contacts ListPart on the customer card, from which a new contact inherits the customer number (creates and
  deletes its own data).
- `auth.mjs`: security. Sign-in; the security pages (permission set with its lines, role, user and M2M client created
  from their cards with the `platform.mjs` helpers; the secret is shown only on creation); M2M client with a JWT (an
  M2M client cannot call `/connect/authorize`; the web app signs in with code and PKCE S256); user code suggested from
  the email; and a read-only user who sees only what their role allows.
- `environments.mjs`: multi-company. Create a company and check each one has its own customers; switch company from
  the header (which no longer lists environments); switch environment from the avatar's user menu; on the admin
  center's *Organizations* and *Environments* pages (`/admin`) create an organization with a GUID as its code (typed in
  uppercase, stored in lowercase), a sandbox environment, copy production to another sandbox, open them (the new
  customer's sandbox lives at `/{guid}/{environment}/`) and delete them (unique names per run). It also copies the
  *Second* company with "Copy", waits for it to go from *Copying* to *Active*, opens the copy with its customers and
  deletes it.
- `company-picker.mjs`: the app bar's company picker follows company changes without a reload, in the tab that makes
  them and in another tab: a company created (only when its card is left), its display name changed and the company
  deleted; the tab whose company was deleted moves to another one and stays on the Companies page, also when it deletes
  its own company from the card (creates and deletes its own companies).
- `components.mjs`: declarative Blueprint controls. The customer card in FastTabs (collapsed groups with a summary of
  promoted fields, *Show more*, descriptions and help texts), the new editors (button group, radio, mask, time, tags,
  stars, slider, stepper, multi-select, checkbox, color, rich text, image), styled badges and links in the list, the
  barcode, QR code and progress bar in the FactBox, the tabbed card with Markdown, and an action tooltip (creates and
  deletes its own customer).
- `actionbar.mjs`: a single row with centered buttons, separators only between visible sections in list, card and
  ListPart, and a reader who sees no New, Delete or empty groups (creates and deletes its rows; leaves a test
  permission set, role and user; screenshots in light and dark).
- `extensibility.mjs` (with Fabrikam installed by `extensions.mjs`): the vehicle seeded by the per-company install, the
  column and filter field Fabrikam adds to the customer list, the group and fields added to the card with the table
  extension's `OnValidate` and the `OnAfterValidate` subscriber, sorting by the extension column, a subscriber that
  prevents deleting a customer with vehicles, an action with an injected service and the FLEET permission set declared
  in code (creates and deletes its own data).
- `diagrams.mjs`: one node per customer with subtitle, badge and status color band; a labeled, colored arrow per
  `customer_link` row; layered placement with the declared spacing; selection reaching the action bar and the FactBox;
  dragging a node saves its position across reloads; double-click navigates to the card and back returns; creating a
  link by dragging from the node handle and deleting it by selecting it; "Arrange"; a page action on the selected node;
  opening from "Navigate" in the customer list; redirect of the old address (creates and deletes customers
  NET1…NET8).
- `lines.mjs`: inline insert. "New" in a `DelayedInsert` list adds a line in the grid (no card) with no editor on the
  auto-increment cell; the line is inserted when leaving it (another new line), not cell by cell, and PostgreSQL
  assigns the next number; a line missing a value cannot be left and keeps what was typed; an untouched line is
  discarded; the key of a saved row does not open; a saved row is written when editing stops; on the customer card a
  pending header change is written when pressing "New" in the comments part, which creates the line with the linked
  customer and inserts it on Back; the CRM account card (`DelayedInsert` on a card) is inserted not when typing the
  name but when adding its first contact, which inherits the series number; a list without `DelayedInsert` still opens
  the card on "New".
- `samples.mjs` (with the samples installed by `install-samples.mjs`): the lists of the five apps with their demo data;
  the CRM account card with the parts Helpdesk and Subscriptions add; the ticket, project, subscription, resource and
  booking cards with their FactBoxes and parts; both diagrams; the sales forecast from "Reports"; the ADMIN agent
  linked to the administrator user with "Assign to me" and the *My tickets* view (`%me`); and each profile's Role
  Center (sets the ADMIN agent's user and assigns it ticket 2).
- `filters.mjs` (also on the samples): the task list views open the list with their filters in the URL and back
  removes them; expressions with OR, AND, wildcards and relative dates; an unparseable text explained under the field;
  "Filter totals by" on projects changes hours without removing rows; the "Overdue tasks" cue opens the list with
  `DueDate=<t` (creates no data).
- `dynamics.mjs`: the *Days to Close* variable on the opportunity list; an open opportunity's card (*Open Activities*
  variable, *Closed On* hidden, *Mark as won* enabled) and a closed one's (read-only notice, locked fields, *Mark as
  won* disabled). Creates and deletes its opportunity NW-1010-DYN with psql.
- `attachments.mjs`: the *Attachments* FactBox of ticket 1 uploads two files, downloads them via `/files/{id}`
  (without a session it goes to sign-in) and deletes them after confirming; the ticket list shows the selected row's
  files; the `[Media]` photo of agent EVA is uploaded, shown on the card and in the list, and removed (leaves the data
  as it was).
- `addresses.mjs` (with the samples): home and an unprefixed address redirect to `/default/production/…`; app links are
  relative to that base; old system page addresses (`/system/users`) redirect to the environment page;
  `?company=Main` sets the company and cleans the URL. The administrator grants the Anonymous role, from its card, the
  NW-HELPDESK-PUBLIC and NW-BOOKINGS-PUBLIC permission sets; an anonymous visitor submits the "Open a ticket" form (a
  non-existent account is rejected, a valid one creates the ticket) and sees the "Our services" catalog without the
  service that is not bookable online; the rest of the app asks for sign-in; once the permission sets are removed the
  page is no longer available (deletes its ticket and leaves the role with no permission sets).
- `planning.mjs` (with the samples): calendar, kanban and Gantt. On the task board a card moves to "In progress" ahead
  of another and state and order are saved; a blocked task cannot leave its column and the error explains why. On the
  project plan a bar moved three days changes start and due date. On the bookings calendar (day view) a booking dragged
  one hour later changes time, one dropped on another is rejected and the Scheduler editor is cancelled, and
  double-click offers "Open card" (seeds its "Planning e2e …" bookings with psql and leaves tasks and bookings as they
  were).
- `i18n.mjs`: the administrator picks Spanish and Spain on the "My settings" page and presses "Apply"; the app switches
  to Spanish (`lang` header, menu, customer list with "Clientes", "Límite de crédito", "Nuevo" and Spanish number
  formatting) without changing the `/customers` URL; an Acme validation error shows in Spanish; an amount with a
  decimal comma is saved correctly; switching back to the browser language returns everything to English (leaves the
  administrator with no language or region).
- `api.mjs`: OData APIs. Creates an M2M client with the Administrator role and another with a read-only role
  (NW-CRM-READ); no token returns 401; the service document, `$metadata` and companies; a query with `$filter`,
  `$orderby`, `$select`, `$count` and `$expand`; creates an opportunity; rejects a `PATCH` with a stale etag (412) and
  accepts the current one; runs `DotFoundry.markWon` and the app's card shows it won; the read-only client reads but
  gets 403 on write; a `$batch` creates an account and its contact with `$1/contacts` in an atomic group, and another
  group with an error leaves nothing. With a local HTTP receiver (the development host allows private networks and
  warns every 5 s) it creates a subscription to accounts after the handshake; a receiver that fails the handshake is
  rejected; the other client cannot see it; a city change on the app's card reaches the receiver with its
  `clientState`; the *API subscriptions* page shows it and the client deletes it with `If-Match` (leaves its clients,
  role, the opportunity and the batch account).
- `mcp.mjs`: the environment's MCP server over the Northwind CRM API pages, with an Administrator client and a read-only
  one (NW-CRM-READ). No token is 401, an unknown environment 404 and `GET` 405; `initialize` names the server;
  `tools/list` has the tools of every API page and action with their hints and schemas, and the address of one API
  route fewer; `companies_list`, a filtered and ordered list paged with `next`; creates an opportunity, rejects a stale
  etag (412), updates it with the current one and runs `markWon`; a validation error, a wrong id (`DF0621`) and an
  unknown company (`DF0623`) come back as tool errors and an unknown tool as a protocol error (`DF0620`); the read-only
  client lists no write tools and gets 403 if it calls one; creates and deletes an account; a list without `orderby`
  continues with `skiptoken` (leaves its clients and the opportunity).
- `jobs.mjs` (after `environments.mjs`): the admin center's *Operations* (`/admin/operations`) shows the jobs that
  create, copy and delete environments with the affected environment and opens from *Environments*; the environment's
  job queue (`background-jobs` leads to *Job Queue Entries*) does not show them and does not offer the Hangfire
  dashboard (creates no data).
- `personalization.mjs` (with the samples): on the CRM account list the *City* column is hidden (the key cannot be
  hidden) and stays hidden after reload; on the account card the *Notes* group is hidden and "Restore default" brings
  it back; the star puts *Accounts* in "Favorites" and "Recent" in Ctrl+K (leaves the page unpersonalized and not a
  favorite).
- `activity.mjs` (with the samples): animations and save status. The Personalize panel is still on the page while it slides
  out; with writes on the accounts table slowed down by a temporary trigger, the card says "Saving…" on *Back*, an edited
  list goes through "Unsaved changes", "Saving…" and "Saved" when leaving the row, a rejected write says "Not saved" and
  *Delete* shows a spinner (removes the trigger and restores the accounts).
- `embed.mjs` (with the samples and `http://localhost:8099` allowed in `appsettings.Development.json`): a read-only M2M
  client requests `embedLink` and `hierarchyLink` from the API; a web page on port 8099 opens the account card and the
  hierarchy in an iframe without a session and read-only; the token disappears from the URL; a tampered link opens
  nothing; the headers carry `frame-ancestors` and `no-referrer`; another origin (8098) cannot embed it (leaves its M2M
  client and role).
- `fieldrules.mjs`: on the customer card, name and email carry the `maxlength` from their `[MaxLength]`; a 101-character
  name that reaches the server is rejected with the rule's message under the field, which disappears when corrected,
  also by going back to the saved name;
  the credit limit is saved rounded to two decimals (creates and deletes its own customer; screenshots in light and
  dark).
- `lifecycle.mjs`: metadata and page inspection. *Table Information* lists the environment's tables, *Page
  Information* the pages, *Page Actions* their actions; *Enum Information* opens `CustomerStatus` with its values,
  *Extension Information* lists the platform and Acme, the *PAGE INSPECTION* card lists its permissions and *Report
  Information* and *Query Information* open; Ctrl+Alt+F1 on the customer list opens the pane with the page, its table and its extension;
  "Inspect page" from the user menu on C001's card shows its fields with values (needs customer C001).
- `reports.mjs` (with the samples): Ctrl+K finds *Sales Pipeline* under "Reports and analysis"; the request page
  renders its options and filters; *Preview* shows the PDF in the `iframe`; a mistyped filter is flagged; *PDF* and
  *Excel* download their files; *Account List* in the background goes to the *Report Inbox* and finishes with its file;
  a subscription invoice's card prints it with its row (skipped when there are no invoices: the samples include none;
  seed one in `northwind_subscriptions.subscription_invoice`); two selected accounts open the pipeline with those rows
  (leaves its inbox entries).
- `enums.mjs` (with Fabrikam installed by `extensions.mjs`): extensible enums. The customer card offers the "Fleet
  review" status that Fabrikam adds and saves it as ordinal 50000; the list renders it as a badge with its style and
  filters it by name in the URL (`?Status=FleetReview`); the filter pane's multi-select offers it (creates and deletes
  its customers EN…/EA…; screenshots in light and dark).
- `changelog.mjs` (with the samples): on account NW-1010's card the city is changed; the *Change Log* FactBox shows the
  old and new values; "Show all changes" opens *Change Log Entries* filtered by the account; an entry's card is
  read-only and "Open record" returns to the account; *Change Log Setup* shows the retention (restores the city with
  psql; its entries remain).
- `excel.mjs`: Excel from lists. The customer list filtered with `?No=XL*` exports only those rows with the hidden
  `_dotfoundry` sheet; a workbook with a name that is too long imports nothing and offers the workbook with an *Error*
  column; "Only check, do not import" writes nothing; the corrected workbook adds XL4 and changes XL2 (seeds XL1…XL3
  with psql and deletes them; reads and edits the workbooks with Python and openpyxl).
- `elements.mjs` (with the samples): composite pages. Below the opportunity table, a row with the selected
  opportunity's activities and a summary side by side; its account statistics in the left pane (which collapses); on
  account NW-1010's card the *Support* group after *General* and tickets before contacts (helpdesk anchors); and the
  *Selected contact* FactBox following the contact selected in its part (creates no data).
- `admincenter.mjs` (does not need the samples): `/admin` opens *Environments* with the sidebar and all its sections;
  the environment's old addresses (`environments`, `platform-customers`) lead to it; the environment's user menu links
  to it; the *default* organization's card shows its environments and members; a new owner is added from *Members*
  (creating their user) and, signed in as that owner, has the *Superuser* role in `default/production`, sees only their
  organization, and has no "New" or *Platform users* (leaves the user).
- `quotas.mjs` (with the host started with `DotFoundry__Quotas__Enabled=true`, does not need the samples): the *Plans*
  and *Environment tiers* sections appear; tier `e2e-small` and plan `e2e-plan` are created from their cards; after
  *Measure usage now* the *default* organization gets the plan and shows its storage used; the environment card offers
  the tier in its *Size* group and has no *Hosting* group without a container provider (leaves the tier, the plan and
  the assignment).
- `oidc.mjs` (with the host started in Oidc mode against the fake provider `oidc-provider.mjs`, which the script starts
  on port 5599; the variables are in its header): Oidc identity mode. Without a session the app goes straight to the
  provider with PKCE S256; the development administrator is linked by verified email; the *Platform users* card shows
  no password and offers "Unlink sign-in"; sign-out goes through the provider's `end_session`; a person without a user
  cannot sign in (DF0362), nor can another identity with the same email (DF0363) (leaves the administrator linked).
- `queries.mjs` (with Acme installed by `install-samples.mjs`): declarative queries. The *Customer Sales* list sums
  each customer's invoices per year, filters by year in the URL, sorts by amount, offers no New, Edit list or Delete; a
  row drills down to the customer's invoices; the sales manager's Role Center renders *Sales by year* over the query
  (creates and deletes its customers QA…/QB… and their invoices; screenshots in light and dark).
- `active-sessions.mjs`: closing browser tabs. Two tabs are listed with the page each is on; one's own is refused
  (`DF0661`); the closed one shows a notice and starts again without signing in; *Close all sessions of this user* closes
  the other tab and keeps the one in use. Screenshots `active-sessions-*` in light and dark.
- `debugging.mjs` (with Acme Customers installed): debug sessions. Debug Setup turns on debug mode for the production
  environment; a session with *Live (sandbox)* is refused there (`DF0450`); *Debug my next session* opens a session; the next tab shows the *being debugged* warning while it creates
  a customer (deleted at the end); Active sessions lists it; closing the tab closes the session, the owner downloads the
  `.dfsnap` and `dotnet dotfoundry debug` reads recorded lines from it; debug mode is turned off. Screenshots
  `debugging-*`.
- `publish.mjs`: publishing from the developer's machine. Creates a sandbox, a project with `dotnet dotfoundry new`
  pointing at it, and runs `dotnet dotfoundry publish`: the first time it signs in through the approval screen
  (*Allow*), checks, uploads and installs; again with the saved token; `--debug` opens a live session and writes its file;
  production is refused on the approval screen (`DF0520`), a wrong token too (`DF0521`), and a token deleted on
  *Developer tokens* signs in again. Deletes the sandbox. Screenshots `publish-*`.
- `symbols.mjs` (with Acme Customers installed): the Symbol packages page and *Feed address*; the environment's symbol
  feed asks for Basic without credentials, refuses a wrong secret and a client whose roles cannot open the page
  (`DF0431`), serves the service index, versions and the installed `.nupkg` and redirects `DotFoundry.Sdk` to nuget.org;
  `dotnet dotfoundry symbols` writes `nuget.config` without the secret and a real `dotnet restore` gets
  `acme.customers` from the feed (the development certificate is trusted only for that restore). Screenshot
  `symbols-page`.
- `gallery.mjs` (without the samples and with `fake-feed.mjs` serving a folder with `acme.customers.1.0.0.nupkg` on
  port 8098 with `FEED_PASSWORD=feed-secret`; the variables are in its header): extension galleries. On
  `/admin/package-feeds` a private gallery is registered with a wrong token, "Test connection" explains it (DF0372)
  and accepts the right one without showing it; the environment's *Extension gallery* lists the extension and its card
  the versions; "Install" downloads it and it installs itself after validation, with its source; after publishing
  1.1.0, "Check for updates" finds it and "Update" installs it over the previous one (leaves the `e2e-feed` gallery and
  acme.customers installed).
- `emails.mjs` (with the CRM installed by `install-samples.mjs`; starts a fake SMTP server in-process): outgoing email.
  Registers with psql a default email account pointing at it; *Email Accounts* and its card show it (without the Graph
  group); "Send test email" sends to the administrator right away and records the result; "Send welcome email" on
  account NW-1010 queues it and the outbox sends it in the background (*Sent* in *Email Outbox*); with the server
  rejecting recipients the next one is *Failed* with `DF0247` (`?Status=Failed`); "Retry" on its card sends it; the
  administrator's home has the *Failed emails* cue (leaves the `E2E-SMTP` account disabled and its emails).
- `instance-email.mjs` (starts a fake SMTP server in-process): the instance's own email. Points the `SYSTEM` account
  of the control plane at it with psql; the Admin center *Instance Email* card shows it and "Send test email" sends at
  once; a change to the English *Password reset* template (written on leaving the card) is used by the next reset
  email; a user created without a password gets a welcome link, chooses a password and signs in; "Forgot your
  password?" sends a reset link that sets a new password once and then shows `DF0552`. Leaves the account disabled and
  the templates restored. Screenshots `instance-email-*`.
- `passkeys.mjs` (Chromium's virtual WebAuthn authenticator): *My settings* → "My passkeys" → "Add a passkey" creates
  a named passkey that the list shows; after signing out, "Sign in with a passkey" signs in without email or password;
  deleting it from the list makes the authenticator's passkey fail with `DF0554`. Screenshots `passkeys-*`.
- `api-credentials.mjs`: several credentials per API client. A new client has an *Initial* credential that gets a token;
  "New credential" asks how long it lasts and shows the new secret once; both secrets get tokens; "Revoke" in the
  *Credentials* part stops the old secret at once and its token within 30 seconds (403), while the new one keeps
  working. Screenshots `api-credentials-*`.
- `sign-in-settings.mjs`: *Sign-in Settings* in the Admin center. With *Allow Passkeys* off the sign-in screen does
  not offer "Sign in with a passkey"; with *Require Two-Step Verification for Staff* on, the administrator signs in,
  scans the QR code (the script computes the code from the key), sees the recovery codes and goes on. It puts the
  settings back and turns two-step verification off again for the development user. Screenshots `sign-in-settings-*`.
- `job-queue.mjs` (with Acme and Fabrikam installed by `install-samples.mjs`): *Job Queue Entries* shows the "Add
  daily mileage" entry the install seeded for Main; `background-jobs` leads to it; on its card the `km` parameter is
  filled in the parameters part (*Edit list*); "Run Once Now" runs it in the background and *Job Queue Log Entries* has
  its *Success* line; "Set On Hold" and "Set Status to Ready" change the status; *Job Queue Categories* opens (leaves
  the entry ready and the parameter empty; list and card screenshots also in dark).
- `triggers.mjs` (with the CRM installed by `install-samples.mjs`): dialogs and page triggers. A new opportunity gets
  the user who creates it as owner and closes in 30 days (`IOnNewRecord`); the title's "…" suggests one from a menu
  (`AssistEdit` with `StrMenuAsync`) that stays pending like typed input; leaving with *Back* with no amount asks and
  "No" stays on the card (`IOnQueryClosePage`); "Move to stage" picks the stage from a menu mid-action; "Compact view"
  is page state (hides *Open Activities* and swaps the action for "Full view"); *My Opportunities* opens filtered by
  the current user (hidden filter) and by open; "Mark as won" with no amount asks: "No" does not close it and "Yes"
  does; a closed one leaves without asking (creates and deletes its opportunity).
- `progress-shortcuts.mjs` (with the CRM installed by `install-samples.mjs`): progress window and keyboard shortcuts of page
  actions. On *Opportunities*, F9 ("Reset probabilities") opens the progress window: the count grows, Escape does not
  close it, *Cancel* stops the work with `DF0644` and undoes it, and F9 pressed twice runs once to the end; the key shows
  in the menu entry and in the tooltip of a promoted button; F8 does nothing without a selected row and advances the
  selected one. On the card, F9 first saves the amount still being typed and marks the opportunity as won, a question on
  screen keeps the keys from the page behind, and a closed opportunity or another page ignores them (seeds 3,000
  opportunities PSC-… with psql, deletes them and restores the probabilities of the samples).
- `search.mjs` (with Acme installed by `install-samples.mjs`): search, drill-down and lookup. The search box on
  *Customers* leaves two rows for "magnifier" with their count and "Filtered"; "4321" finds the credit limit; the search
  persists when returning from a card and Escape clears it; a customer's balance opens their invoices with the filter
  in the URL, as does the invoice count on the card; "Select from full list" on a new invoice searches and picks a
  customer in the dialog and saves on leave; the same in dark (seeds SRCH1…SRCH3 and their invoices with psql and
  deletes them).
- `wizard.mjs` (with the CRM installed by `install-samples.mjs`): *Set up CRM* opens with the setup's values, advances
  with Next, the email step only appears when "Send email from the CRM" is checked (`When`), Back goes back, leaving
  with changes asks, and "Save setup" writes the setup and opens its page (leaves the setup as it was).
- `worksheet.mjs` (with Projects 1.2): journals. Without a batch in the URL it opens the user's last batch or the first
  one (DEFAULT, created if none exists); "New" adds a line at the end with today's date, inserted on leave; the total
  sums the batch; "Post" first writes the current line, creates one timesheet entry per line and empties the batch;
  with lines without hours it posts nothing and lists every error in a side sheet, whose "Delete line" fix deletes that
  line and reloads the journal; picking another batch changes the URL and is remembered (creates the WALK batch and its entries and deletes them).
- `lookups.mjs` (with Projects 1.2): field help, lookups and modal cards. The project card's info button next to the
  title shows its about text and the *Project Manager* caption shows the field tooltip; the project list shows the
  *Budget (h)* tooltip on its column header; "Copy tasks from…" opens the project list in a dialog without the current
  project and picking *Website relaunch* copies its tasks, which the *Tasks* part shows without a reload; "Project details" on a task card opens its project on a card
  in a dialog, where Cancel discards a change and OK saves it (creates project LKW-DST and deletes it).
- `notifications.mjs` (with Projects and Helpdesk): page notices and the inbox. On a task card, an estimate that takes
  the project over its budget shows a notice that updates as the estimate changes; "Raise the budget" writes the typed
  estimate and raises the budget; "Don't show again" hides the notice, "My settings" lists it and "Show again" brings it
  back. The bell counts the unread inbox messages (inserted for ADMIN, one from another company), "Open" opens the
  record and marks it read and "Mark all as read" empties the count (creates project NTW-BUD and inbox rows and deletes
  them).

Most scripts save screenshots named after the script (`<script>-*.png`).

## Running

```bash
# 1. Development host with a local PostgreSQL ("dotfoundry" database for the control plane; the host creates
# dotfoundry_env_default_production)
cd src/DotFoundry.Host.Web && ASPNETCORE_ENVIRONMENT=Development dotnet run

# 2. In another terminal. The host ships no sample extensions: install-samples.mjs packs Acme, Fabrikam and the five
# Northwind extensions and installs them from the Extensions page (skipping those already installed). Almost every
# script needs them.
cd tests/e2e && npm install && npm run install-samples && OUT=out npm run smoke
# Demo data seeded with psql goes into the default environment's database, with the company:
# psql -d dotfoundry_env_default_production ... company_name = 'Main'. Scripts reach PostgreSQL only through db.mjs
# (psql without a shell; PGHOST, PGPASSWORD and DOTFOUNDRY_E2E_DB override the defaults).
# For scroll.mjs, first: 130 rows S001…S130 "Scroll customer N" in acme_customers.customer (company_name 'Main').
dotnet build -c Release tests/Fixtures/Fabrikam.Vehicles && dotnet pack -c Release --no-build tests/Fixtures/Fabrikam.Vehicles -o /tmp/nupkgs && PKG=/tmp/nupkgs/fabrikam.vehicles.1.0.0.nupkg npm run extensions
# extensions.mjs starts from a tenant without Fabrikam: first run
# `delete from dotfoundry.extension_package` and `drop schema fabrikam_vehicles cascade`.
npm run theme   # after smoke.mjs, which leaves customers; screenshots theme-*-light.png and theme-*-dark.png
npm run stack   # after smoke.mjs; screenshots stack-card-light.png and stack-card-dark.png
npm run actions # page actions; screenshots actions-*.png
npm run relations   # with the two customers R100 and R101 from the script's insert; leaves invoice INV-R1 (delete it before rerunning)
npm run rolecenter   # with few customers (fewer than 10 blocked: the list pages by 10)
npm run parts   # creates and deletes its own data
npm run components   # creates and deletes its own customer
npm run actionbar   # action bar in list, card, ListPart and as a reader
npm run auth    # leaves a test permission set, role, user and client
npm run environments   # multi-company and environment pages; screenshots admin-*.png, companies-*.png
npm run company-picker   # company picker of two tabs; creates and deletes its own company
npm run admincenter   # admin center: super administrator and owner; leaves an owner-… user
npm run jobs   # after environments.mjs: platform jobs outside the environment
npm run extensibility   # after extensions.mjs (Fabrikam installed); screenshots 7*-*.png
npm run diagrams   # customer network as a diagram; creates and deletes customers NET1…NET8
npm run planning   # calendar, kanban and Gantt on the samples; seeds and deletes its bookings
npm run samples   # Northwind sample extensions with their demo data
npm run progress-shortcuts   # progress window with Cancel and action shortcuts; seeds and deletes 3,000 opportunities
npm run lines   # inline insert and auto-increment; creates and deletes customers LN01 and LN02
npm run fieldrules   # table field properties; creates and deletes its customer
npm run reports   # sample reports: Ctrl+K, request page, preview, PDF and Excel, inbox
npm run excel     # Excel export and import from the customer list; needs python3 with openpyxl
npm run enums   # extensible enums (with Fabrikam installed): "Fleet review" on card, list and filters
npm run lifecycle   # metadata pages and page inspection (Ctrl+Alt+F1); needs customer C001
npm run addresses   # tenant and environment in the URL, and public pages (with the samples)
npm run columns   # list column widths, scroll and resize (with Northwind CRM); leaves the accounts list unpersonalized
npm run quotas   # with DotFoundry__Quotas__Enabled=true: plans, tiers and organization usage; leaves e2e-plan and e2e-small
```

Screenshots go to `OUT` (default `out/`, ignored by git).
