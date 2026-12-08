# Debugging extensions

**English** · [Español](es/debugging.md)

What a developer needs to debug an extension against what runs in an environment: symbols in every assembly and a
**symbol feed** per environment that serves exactly the packages installed there (2026-12-08). The feed is the first
step of session-scoped debugging; the platform does not attach a debugger to a running environment.

## Symbols in packages

- A package can be debugged when each of its assemblies has a **portable PDB**, either embedded in the assembly or as a
  `.pdb` next to it in `lib/<framework>/`. The template sets `<DebugType>embedded</DebugType>`; the platform packages do
  the same (`Directory.Build.props`, with Source Link to the commit).
- `ExtensionPackageReader` reads the `.pdb` files of the package and keeps only those whose id matches the one recorded
  in the assembly (`PackageSymbols.Matches`): a PDB built from other sources would point at the wrong lines.
  `PackageContents.WithoutSymbols` lists the assemblies with neither.
- `ExtensionLoadContext` loads each assembly together with its separate PDB (`Symbols`), so stack traces of extension
  errors carry file and line. Embedded PDBs need nothing else.
- Validation adds a line to the report: `OK  Symbols (PDB) for every assembly` or
  `WARN No symbols (PDB) for …` (`DF0430`). A package without symbols is still valid and can be installed.

## The symbol feed of an environment

A read-only NuGet v3 feed at `/{organization}/{environment}/_feed/v3/index.json` (`SymbolFeedEndpoints`,
`SymbolFeed`). It serves:

| Package | Version | Where it comes from |
| --- | --- | --- |
| Every extension package installed in the environment | The installed one | The stored `.nupkg`, byte for byte, PDBs included |
| `DotFoundry.Sdk`, `DotFoundry.Testing` | The instance's (`PlatformSdkVersion`) | A redirect to `DotFoundry:SymbolFeed:PlatformPackagesAddress` (nuget.org's flat container by default) |

- Only the flat container (`PackageBaseAddress/3.0.0`) is offered: `index.json` of a package lists its versions and
  `{id}.{version}.nupkg` downloads it. That is all `dotnet restore` needs; searching the feed is not supported.
- `/_feed/manifest.json` lists the same packages with their kind and whether they have symbols, plus the instance
  version and the feed address. `dotnet dotfoundry symbols` reads it.
- Every request needs an **M2M API client**: its token (`Authorization: Bearer`) or, because NuGet only sends a user
  name and password, HTTP Basic with its client id and secret (`SecurityDefaults.ClientBasicScheme`, accepted only by
  the feed). The client's environment restrictions apply as in the API. Without credentials the feed answers 401 with a
  `Basic` challenge.
- The client must also be allowed to open the **Symbol packages** page in that environment (a page permission in one
  of its roles' permission sets); otherwise 403 with `DF0431`. Clients with the Administrator role can.
- Requests count toward the client's API rate limit (`DotFoundry:Api:RequestsPerMinute`).
- In Dynasoft Hub mode the feed only accepts the instance's own API clients, not Hub tokens.

### Symbol packages page

*Symbol packages* (Ctrl+K, Administration) lists what the feed serves: package, version, kind (Extension or Platform),
name and whether it has symbols. *Feed address* shows the feed URL of the environment (with the instance's public
address when `DotFoundry:PublicUrl` is set) and the command to connect a project to it.

### Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `DotFoundry:SymbolFeed:Enabled` | `true` | `false`: the feed answers 404 in every environment |
| `DotFoundry:SymbolFeed:PlatformPackagesAddress` | `https://api.nuget.org/v3-flatcontainer/` | Flat container the platform packages are downloaded from |

## Connecting a project: `dotnet dotfoundry symbols`

```bash
export DOTFOUNDRY_CLIENT_ID=<client id>
export DOTFOUNDRY_CLIENT_SECRET=<secret>
dotnet dotfoundry symbols https://erp.example.com/contoso/production
dotnet restore
```

The command (`tools/DotFoundry.Cli/SymbolsCommand.cs`):

1. Reads the environment's manifest with the client's credentials and prints each package with its version and
   whether it has symbols.
2. Adds the source `dotfoundry-<organization>-<environment>` (`--source-name` changes it) to the project's
   `nuget.config` (`--project`, the current folder by default), creating the file with nuget.org if there is none and
   replacing the source if it was already there. The credentials are the client id and
   `%DOTFOUNDRY_CLIENT_SECRET%`: NuGet reads the secret from the variable, it is never written to the file.
3. Warns when a project file references a `DotFoundry.Sdk` version other than the environment's.

Then the project can reference any installed extension (`<PackageReference Include="contoso.sales" Version="1.4.0" />`)
and restore the exact version and symbols that run in the environment. Errors are `DF0349`.
