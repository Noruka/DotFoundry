# Extension galleries (NuGet)

**English** · [Español](es/galleries.md)

Besides uploading a `.nupkg` by hand, an environment installs extensions from **NuGet galleries** (2026-12-03): the
public one (nuget.org) and private ones with credentials (Azure DevOps Artifacts, GitHub Packages, your own server). The
platform browses the gallery, shows the versions of each extension, says which ones it supports, installs the one chosen and notifies
when there is a newer version of something installed.

For a gallery, an extension is **a NuGet package that depends on `DotFoundry.Sdk`**. That is what the template produces
(`dotnet dotfoundry new`): its `.nupkg` carries the dependency on the SDK it was compiled with and the
`dotfoundry-extension` tag.

## The pieces

| What | Where |
| --- | --- |
| Galleries (`dotfoundry_control.package_feed`) | Control plane: `DotFoundry.ControlPlane/PackageFeed`, `PackageFeedService` |
| NuGet v3 protocol client | `DotFoundry.Runtime/Extensions/Gallery/NuGetFeedClient` |
| An environment's gallery, compatibility, installation and updates | `ExtensionGalleryService`, `GalleryCache`, `GalleryUpdateJob` |
| *Package feeds* page of the Admin center (`/admin/package-feeds`) | `DotFoundry.Runtime/Platform/PackageFeedPages` |
| *Extension gallery* pages (`extension-gallery`) and their versions, per environment | `DotFoundry.Runtime/Platform/ExtensionGalleryPages` |
| Options (`DotFoundry:PackageFeeds`) and errors `DF0370`–`DF0377` | `PackageFeedOptions`, `PackageFeedErrors` |

All screens are ordinary pages over virtual tables (`platform_package_feed`, `gallery_package`,
`gallery_package_version`), like the rest of the system screens.

## Configuring a gallery

In the Admin center, **Package feeds**:

| Field | What for |
| --- | --- |
| *Name* | Unique name (2 to 50 letters, digits, `.`, `-`, `_`). Installed packages remember it as their origin (*Source*) |
| *Address* | The NuGet v3 service index. nuget.org: `https://api.nuget.org/v3/index.json`. Azure DevOps: `https://pkgs.dev.azure.com/{organization}/{project}/_packaging/{feed}/nuget/v3/index.json` (without `{project}/` if the feed belongs to the organization). GitHub: `https://nuget.pkg.github.com/{owner}/index.json` |
| *Organization* | Empty, the gallery is **shared**: all environments see it (only platform staff create and change it). With an organization, only that organization's environments see it; its owner administers it |
| *Enabled* | When disabled, environments stop seeing it; what is installed stays installed |
| *User name*, *Password or token* | Only for a private gallery: basic authentication. With Azure DevOps, any user name and a personal access token with the *Packaging (Read)* permission; with GitHub, the user name and a token with `read:packages` |
| *Search* | What is searched to list extensions, with the NuGet search syntax. On nuget.org, `tags:dotfoundry-extension`. Empty, all packages in the feed: the usual choice for a private one |
| *Include prerelease* | Offer prerelease versions (`1.2.0-beta`) as a version to install and as an update |

- **Add nuget.org** adds the public gallery as a shared one, with the search by tag. It is not registered by default: it is a
  decision of the administrator of each installation.
- **Test connection** calls the gallery with its credentials (index and a search) and says what it answered.
- The password or token is stored **encrypted** with Data Protection (the keys in `DOTFOUNDRY_KEYS_PATH`, the same ones as
  the cookies) in `package_feed.protected_secret`. It never returns to the UI: the card only says *Has credentials*; to
  change it you enter a new one, and **Remove credentials** deletes it. If the keys are lost, the gallery responds
  `DF0377` until it is entered again.
- When the address is changed to another server without entering the password, the stored one is deleted: it is not sent to a site
  other than the one it was given for.

## The environment's gallery

`Ctrl+K` → **Extension gallery** (also from *Extensions* → *Navigate*). It is opened by those who administer the environment, like
*Extensions*: platform staff and the owners of its organization. Installing or updating from it is
for staff only (`DF0120`; see [security](security.md#extensions-trusted-code)).

- It lists the extensions of the galleries the environment sees, with their version, publisher, gallery, the SDK they require and their status:
  *Available*, *Installed*, *Update available* or *Incompatible*. The *Updates* and *Not installed* views filter.
- The card (`extension-gallery/{gallery}/{package}`) lists **all published versions**: date, SDK required, whether it is
  compatible, whether it is prerelease and which one is installed.
- **Install** downloads the newest compatible version (stable, unless the gallery includes prereleases or there is no
  other). **Install this version**, on the card, installs a specific one. **Update** is the same on an installed one.
- **Refresh gallery** reads the galleries again and says what each one answered (how many extensions, or the error). What is read
  is kept in memory for 10 minutes (`CacheLifetime`).

A gallery that fails (no network, expired token) does not prevent seeing the others: it contributes no rows and its error appears in *Refresh
gallery* and in the log.

### What is compatible

For each version, the dependency group closest to `net10.0` is examined (with `NuGet.Frameworks`) and, within it, the dependency
on `DotFoundry.Sdk`:

- Without that dependency in any version, the package **is not an extension** and is not listed.
- With it, the version is **compatible** if its range allows the platform's SDK version (`PlatformSdkVersion`, that
  of the loaded `DotFoundry.Sdk` assembly). `dotnet pack` writes `>= the version it was compiled with`, so an
  extension built with a newer SDK than the platform's is not offered, and one built with an older one is.
- Versions withdrawn from the gallery (*unlisted*) are not offered.

What is incompatible is not downloaded (`DF0374`, with the SDK it requires and the one available). It is a prior filter: the usual
validation still checks the whole package.

### Installing: the same cycle as an uploaded package

`ExtensionGalleryService.InstallAsync` downloads the `.nupkg` (up to 32 MB) and hands it to
`ExtensionPackageService.UploadAsync` with its origin (`extension_package.source`) and the `auto_install` flag. From
there it is [the usual cycle](sdk/install-upgrade.md#installing-a-package): it stays *Uploaded*, the job of the `validation` queue
validates it (format, id, dependencies, metadata, schema plan) and, **if it is valid, installs it with no further steps**
(`ExtensionValidationJob`); otherwise, it stays *Invalid*, *Needs consent* (installed once staff consent to its
libraries) or *Failed* with its report in *Extensions*, like any other. A
new version replaces the installed one and keeps its data; one older than the installed one is rejected.

Dependencies between extensions (`Dependencies = ["other>=1.0"]`) are not downloaded automatically: validation says which one
is missing, and it is installed first from the gallery.

### Updates

**Check for updates**, in *Extensions*, looks for a newer compatible version of each extension installed as a package:
in the gallery it came from or, if it was uploaded by hand, in any of the environment's galleries that has it. It records it in the
row (*Update available*, *Update from*, *Updates checked*; *Updates* view) and **Update** downloads and installs it. The daily
job `dotfoundry:extension-updates` (`UpdateCheckHourUtc`, 5:00 UTC) runs the same check in all
environments. Nothing updates on its own: installing the new version is always an action of whoever administers the environment.

## Protocol and security

`NuGetFeedClient` speaks NuGet v3 with `HttpClient`: service index (`SearchQueryService`, `RegistrationsBaseUrl`,
`PackageBaseAddress`), paginated search (up to `MaxSearchResults`), package registration (with the pages that are not
inlined in the index) and download of the `.nupkg`. From NuGet only `NuGet.Versioning` and `NuGet.Frameworks` are used.

- **Credentials only travel to the index server** (same scheme, host and port). The Azure DevOps download
  redirects to storage: .NET does not forward the authorization on the redirect.
- **SSRF**: the address is `https://` (`http://` only in development or with `AllowHttp`), with no credentials inside; a
  private, *loopback* or link-local address is rejected on save if it is literal and on connect if the name
  resolves to one (`ConnectCallback`, like webhooks). `AllowPrivateNetworks=true` allows it for a package server
  on the internal network, and is also the only way to use an outbound proxy (`HTTPS_PROXY`): without it the proxy
  variables are ignored, because through a proxy the check would judge the proxy instead of the destination.
- An environment only uses the shared galleries and those of its organization (`DF0375`).
- Installing from a public gallery means running third-party code on the server: the shared nuget.org gallery is
  enabled by platform staff, and the search by tag only decides what is listed, not what is trustworthy.
- **Package signatures are not checked.** A package is trusted because of the gallery it comes from: whoever can publish
  to that gallery (or take over its account or its server) can put code on the instance. Prefer galleries you control
  (a private Azure DevOps or GitHub Packages feed), keep the nuget.org gallery off unless you need it, protect the
  publishing accounts with two-step verification and review what an update brings before installing it.

## Publishing an extension

```bash
dotnet pack -c Release                                   # the template already sets PackageTags=dotfoundry-extension
dotnet nuget push bin/Release/contoso.sales.1.0.0.nupkg --source https://api.nuget.org/v3/index.json --api-key …
# or to an Azure DevOps feed:
dotnet nuget push bin/Release/contoso.sales.1.0.0.nupkg --source "https://pkgs.dev.azure.com/…/nuget/v3/index.json" --api-key az
```

The package id is the extension id and its version is the assembly's. On a public gallery the
`dotfoundry-extension` tag is needed for the default search to find it.

## Configuration (`DotFoundry:PackageFeeds`)

| Variable | Default | What for |
| --- | --- | --- |
| `DotFoundry__PackageFeeds__AllowPrivateNetworks` | `false` (`true` in development) | Allow galleries on private networks or on the machine itself |
| `DotFoundry__PackageFeeds__AllowHttp` | `false` (`true` in development) | Allow `http://` galleries |
| `DotFoundry__PackageFeeds__CacheLifetime` | `00:10:00` | How long what is read from a gallery is kept in memory |
| `DotFoundry__PackageFeeds__MaxSearchResults` | `300` | Search results examined per gallery |
| `DotFoundry__PackageFeeds__Timeout` | `00:00:30` | Wait for each response |
| `DotFoundry__PackageFeeds__UpdateCheckHourUtc` | `5` | UTC hour of the daily update check |

## Errors (`DF0370`–`DF0377`)

In [errors.md](errors.md#extension-galleries-df0370df0379).

## Tests

`ExtensionGalleryTests` with an in-memory gallery (`Support/FakeNuGetFeed`): the protocol (index, search, inline
and paginated registration, download, limits), that credentials do not leave the index server, compatibility by SDK
range and, with a database, per-organization galleries, installation with validation and automatic installation,
updates and a gallery that stops accepting the token. Walkthrough `tests/e2e/gallery.mjs` against `fake-feed.mjs`
(a minimal NuGet v3 gallery that serves the `.nupkg` files from a folder, with an optional password).

Against real services only nuget.org has been verified (index, registration with pages and download). Azure DevOps Artifacts and
GitHub Packages speak the same protocol with basic authentication, but they have not been tested against a real feed: the
first time, **Test connection** says whether the address and the token are valid.
