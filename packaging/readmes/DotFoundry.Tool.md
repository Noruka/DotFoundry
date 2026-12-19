# DotFoundry.Tool

Command-line tool for [DotFoundry](https://github.com/Noruka/DotFoundry).

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new      # wizard: creates an extension, asking for name, id, publisher, version…
dotnet dotfoundry check    # in the extension's folder: builds it and compiles its model like the platform does (all DF rules)
```

The extension template ships inside the tool, so the wizard and the template always have the same version.

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
