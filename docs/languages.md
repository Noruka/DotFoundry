# Languages and regional formats

**English** · [Español](es/languages.md)

Item 17 of the SaaS plan (2026-10-15): the UI, extension captions and messages appear in each user's
language, and dates, numbers and amounts use the format of their region, set from *My settings*.
Platform languages: English (the language of the code) and Spanish. Data (descriptions, names the
user types, starter data) is not translated.

## How the language is chosen

- Each user stores a **language** and a **region** in "My settings" (avatar menu or Ctrl+K; the `UserSettingsCard` page
  of the `dotfoundry.security` system extension, address `my-settings`, saved as each value is chosen): columns
  `Language` and `Region` of `dotfoundry_security.user` (`AppUser.Language`, `AppUser.Region`; null = whatever the
  browser says). `UserService.SetCultureAsync` validates against `UserCultures.Languages` (`en`, `es`) and `UserCultures.Regions`.
- They travel in the ASP.NET Core culture cookie (`.AspNetCore.Culture`, `c=es-ES|uic=es`). It is written by
  `UserCultures.Apply` on sign-in (`/account/signin`) and by the "Apply" action of "My settings" (full reload
  through `/account/culture`, because a circuit cannot write cookies; it returns to `returnUrl` or, without it, to the
  page that linked there, so "Apply" stays on "My settings"). Without preferences the cookie is deleted.
- `app.UseDotFoundryLocalization()` (before routing) applies, in order: the cookie, the browser's `Accept-Language`
  and, finally, `DotFoundry:Culture` (default `en-US`; in a deployment `DotFoundry__Culture`). The Blazor circuit takes
  the culture of the request that opens it: `CultureInfo.CurrentUICulture` is the language and `CurrentCulture` the region.
- Browser language (2026-10-17: "the default language will try to take the browser's, and if we do not support it
  it falls back to en-US"). `UserCultures.FromBrowser` walks **all** the `Accept-Language` values
  by quality (the ASP.NET Core provider only looked at the first three) and the first one whose language has a
  translation wins, also through its neutral culture (`es-AR` → `es`). The region is the browser's if it is in
  `UserCultures.Regions` and, if not, the language's (`es-PE` → `es-ES`, `en` → `en-US`). A language without a translation does not
  count even if its region is offered: a French-only browser gets `en-US` entirely, not an English UI with
  French formats.

  | `Accept-Language` | Region | Language |
  | --- | --- | --- |
  | `es-MX` | `es-MX` | `es` |
  | `es-PE` | `es-ES` | `es` |
  | `en-GB,en;q=0.9` | `en-GB` | `en` |
  | `fr-FR,fr;q=0.9,de;q=0.8,it;q=0.7,es;q=0.6` | `es-ES` | `es` |
  | `fr-FR,fr;q=0.9` | `DotFoundry:Culture` (`en-US`) | `en` |
- What the user chooses in "My settings" takes precedence over the browser; if both values are left empty, the browser
  takes over again.
- The region only changes formats; with no region chosen, the language's is used (`UserCultures.RegionFor`: `es` → `es-ES`).
- Deviation from the plan: there is no default language per environment; the default is per installation (`DotFoundry:Culture`).

## Translation catalogs

`DotFoundry.Globalization.Translations` (in `DotFoundry.Sdk`, so any extension uses it) is the whole system:

- The **key is the English text** from the code: a `[Caption("Credit Limit")]`, a builder `.Caption("General")`,
  a help text, a message. There are no separate identifiers.
- Each assembly ships its translations as embedded resources `Translations/{name}.{language}.json`, a flat object
  `{ "Credit Limit": "Límite de crédito" }`. The `build/DotFoundry.Sdk.targets` file (in the
  `DotFoundry.Sdk` package, as `build`/`buildTransitive`; in the repository it is imported by `Directory.Build.targets`) embeds
  all `Translations/**/*.json` with that logical name and `WithCulture="false"` (without it, MSBuild sees `.es.` in the name and
  sends it to a satellite assembly). The language is the two letters before `.json`; an assembly can have several
  files per language (DotFoundry.UI has `ui-core`, `ui-shell` and `blueprint`).
- Lookup: first the catalog of the assembly that declares the text and then everything loaded (a page extension or
  a common text). The catalogs of an installed package only count for the packages of its own environment; the host's
  count for all. Whatever is not translated, or has an empty value, appears in English. `MetadataCompiler.Compile` loads the
  catalogs of each extension; the others are loaded the first time they are looked up.
- `T("The account {0} is blocked.", No)` translates with the catalog of the calling assembly and formats the arguments with the
  region's format (`{1:N2}` comes out as `1.234,50` in `es-ES`). `Of(assembly, text)` translates a dynamic text.
  `Translations.Neutral()` sets the invariant culture while it lasts (addresses).

## What is translated automatically

- **Metadata**: `Caption` of tables, fields, pages, actions, widgets, Role Centers and jobs returns the user's
  language; `SourceCaption` is the one from the code. Actions: `ConfirmText`, `TooltipText`, `GroupText`.
- **Enums**: `FieldDisplay.MemberCaption` and `FilterExpression.EnumText`; the filter panel accepts both the English
  and the translated caption. A value of an extensible enum is translated with the catalog of the assembly that declares it
  (`EnumValueMetadata.Caption`): "Fleet review", which Fabrikam adds to the Acme status, goes in Fabrikam's catalog, and
  `dotfoundry-translations` collects it from the `[ExtendsEnum]` classes.
- **Page layout** (captions of groups, parts, views and overridden fields, help texts, placeholders, read-only
  message; in a wizard, the title, description and texts of each step and the caption of "Finish"): the UI renders them with
  `page.Text(...)`/`page.TextOrNull(...)` (`DotFoundry.UI.PageTexts`), and `dotfoundry-translations` also collects
  `Text(...)` and `FinishCaption(...)`.
- **Platform UI**: the `.razor` files use `@T("...")` (`@using static DotFoundry.Globalization.Translations` in
  `_Imports.razor`). The circuit reconnection notice (`Shell/ReconnectNotice.razor`, rendered by the host page because a
  dropped circuit cannot render) is translated when the page is requested, in the language of that request.
- **Blazor Blueprint**: `DotFoundryBbLocalizer` (registered as scoped before `AddBlazorBlueprintComponents`, as its
  guide requires) looks up the library's keys (`DataGrid.Loading`) in `DotFoundry.UI/Translations/blueprint.{language}.json` and, if
  they are not there, uses the English texts of `DefaultBbLocalizer`.
- **Amounts**: `BbCurrencyInput` formats with the culture of its currency, not the circuit's, so `FieldEditor`
  passes it `FieldDisplay.InputCurrency` (the currency whose format is that of the user's region; otherwise, that of their country).
- **Addresses**: the slug comes from `SourceCaption` (`/customers` for everyone) and the query filters are written and
  read with the invariant culture (`PageRoutes.FilterQuery`/`FiltersFrom`), so a link works for any user.
- What is stored in the database uses the text from the code (the caption of a new profile is the `SourceCaption`).

## In an extension

1. Captions are written in English in the code, as always.
2. Messages to the user (exceptions that inherit from `PlatformException`, such as `FieldValidationException`, and the
   texts of `ActionContext.Message`) go through `T`:

   ```csharp
   using static DotFoundry.Globalization.Translations;

   throw new FieldValidationException(nameof(Status), T("The task cannot start after its due date."));
   context.Message(T("{0} open opportunities: {1:N0} in total.", count, total));
   ```

   The analyzer warns with `DF0092` about a message written as is (literal, interpolated or concatenated). The first
   string of `T` is a literal: that is how the tool finds it.
3. The SDK tool `dotfoundry-translations` (`tools/DotFoundry.Translations`, packaged as a `dotnet tool`) gathers the
   texts: it compiles the metadata of the already built assembly (captions of tables, fields, enums, pages, actions,
   widgets, Role Centers, jobs and the layout strings, including what one page extension adds to another) and
   looks for the `T("...")` calls in `.cs` and `.razor` files. It writes `Translations/{Assembly}.{language}.json` with the missing ones
   empty and keeps what is already translated:

   ```bash
   dotnet build
   dotnet run --project tools/DotFoundry.Translations -- tests/Fixtures/Northwind.Crm --lang es
   dotnet run --project tools/DotFoundry.Translations -- tests/Fixtures/Northwind.Crm --lang es --check   # fails if anything is missing
   ```

   `--prune` removes texts that are no longer used; `--assembly` points to the `.dll` if it is not in `bin/`.
4. Fill in the values and build: the file is embedded without declaring anything.

The five Northwind samples, Acme.Customers, Fabrikam.Vehicles and the `dotnet new dotfoundry-extension` template ship their
Spanish translation; the tests check that none of their captions is missing.

The platform itself is checked the same way: `PlatformTranslationsTests` collects every text of the system extensions
(captions, enum values, actions, layout texts and help texts) and every literal message passed to `T` under `src/`, and
fails if any of them has no Spanish translation in a `Translations/*.es.json` of `src/`. A message must reach `T` as a
literal for the check (and the tool) to find it: pass `count => T("{0} entries.", count)`, not the text in a variable.
The tool and the test share the collection (`DotFoundry.Metadata.TranslatableTexts`).

## Out of scope

Data texts (per-record translations), right-to-left languages, reports
per language and XLIFF (the format is JSON; a converter would be a separate tool).
