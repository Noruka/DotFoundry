# Changelog

Notable changes to the DotFoundry packages and host. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow [Semantic Versioning](https://semver.org/).
Until 1.0, a minor version may contain breaking SDK changes; they are always listed under **Changed** or **Removed** with
what an extension has to do. The full list of merged pull requests is in each
[GitHub release](https://github.com/Noruka/DotFoundry/releases).

## [Unreleased]

### Added

- `TableRelation(ShowKey = false)` shows only the display field in the dropdown and in read-only values, for relations
  whose key is a technical identifier.
- A test fails when a platform UI text has no Spanish translation.

### Changed

- The `dotfoundry-extension` template (and `dotnet dotfoundry new`) lays the project out with one object per file in a
  folder per object type (`Tables/Item.Table.cs`, `Pages/ItemCard.Page.cs`…), the convention documented in
  "Project structure" of the extensions guide. Existing extensions do not need to change.
- The profile card picks its Role Center from a dropdown of the installed Role Centers, extensions included; the
  dropdown and the profile list show the Role Center's caption, not its type name.
- Profiles whose Role Center is no longer installed are deleted (users who had chosen one go back to the default
  profile). Instances that once had the sample extensions lose their leftover sample profiles.
- Users can change their profile in "My settings" as well as on the home page; administrators still set it on the user
  card.
- Everyone who enters an environment, platform staff included, now appears on its Users page (new system table
  `dotfoundry.environment_user`, with a *Member* column). It grants no access or permissions.
- Collapsible card groups, FastTabs and subpages fold and unfold only from their title or chevron; clicking elsewhere
  in the header no longer toggles them.
- The page search (`Ctrl+K`) no longer lists every page when it opens: with an empty search it shows Home, the user's
  favorites and recent pages and a hint; the pages grouped by category appear once the user types.
- The footer of the application shell shows the platform version next to "Made with DotFoundry".

### Fixed

- "Apply" in "My settings" reloads "My settings" itself instead of going home, and an action that reloads the page
  after saving pending changes no longer makes the browser ask whether to leave the page.
- The circuit reconnection notice ("Reconnecting", "Could not reconnect"...) appeared in English with the UI in
  Spanish.
- The Platform Administrator home page hid the *Failed emails* and *Job queue errors* cues behind the latest packages
  list and the packages chart. The six cues now sit in two rows of three above them, and a role center widget
  that would cover one placed before it moves down instead of overlapping it.
- The job queue pages showed their help texts and action messages in English with the UI in Spanish.
- The company picker in the app bar refreshes as soon as a company is created, copied, renamed or deleted, in every open
  tab of the environment; a tab whose company is deleted moves to another company.
- List columns are no longer cut off when they do not fit: every column gets a width (the user's, the page's or one
  computed from the field), the table scrolls horizontally when it is wider than the screen and stretches the columns
  when there is room. Long values end in an ellipsis. Every list's columns can be resized by dragging the header edge.

## [0.1.1] - 2026-12-04

### Added

- Continuous integration: build, tests against PostgreSQL 18 and packing on every pull request and push to `master`.
- Signed build provenance for the published packages (`gh attestation verify <package> --repo Noruka/DotFoundry`).
- Code of conduct, issue and pull request templates, Dependabot version updates and OpenSSF Scorecard.

### Changed

- The technical documentation is now in English in `docs/`, with a Spanish translation in `docs/es/`. The files have
  English names (for example `docs/errores.md` is now `docs/errors.md`); links to the old names no longer work.
- The local development launcher (`DotFoundry.Host.AppHost`) moves to Aspire 17: the Aspire 13.6 packages had high
  and critical advisories. It references the web host by path with `AddDotnetProject`.
- SMTP sending uses MailKit 5.0 (with MimeKit.Core 5.0; BouncyCastle is no longer a dependency). An SMTP server that
  answers `530` (authentication or `STARTTLS` required) and an internationalized address the server cannot take now fail
  the email at once instead of retrying it.
- Dependency updates: Hangfire, NuGet client libraries, HtmlSanitizer, Microsoft.Extensions, OpenTelemetry, Cronos,
  ClosedXML, AWSSDK.S3, Z.Blazor.Diagrams and Blazor Blueprint 4.2.
- Error, log and analyzer messages, comments and package descriptions are in English.

### Security

- OpenIddict 7.10.1: a replayed refresh or authorization token now revokes the whole authorization, so the token
  issued to whoever replayed it stops working too.
- The environment address redirects (admin center without trailing slash, `?company=`, addresses without the
  environment prefix) only ever lead to a local path on the same host.
- The page error boundary strips line breaks from the logged address, so a crafted URL cannot forge log entries.

## [0.1.0] - 2026-12-04

First public release: the framework, the host, the extension SDK with its analyzer, the test kit, the `dotnet new`
template, the `dotnet dotfoundry` tool and the translations tool, published on nuget.org.

[Unreleased]: https://github.com/Noruka/DotFoundry/compare/v0.1.1...HEAD
[0.1.1]: https://github.com/Noruka/DotFoundry/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/Noruka/DotFoundry/releases/tag/v0.1.0
