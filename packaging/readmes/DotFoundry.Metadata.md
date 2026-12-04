# DotFoundry.Metadata

Metadata compiler of [DotFoundry](https://github.com/Noruka/DotFoundry): reads the attributes of extension assemblies and produces an immutable `MetadataModel`, validating tables, fields, pages and actions (codes `DF0001`…).

Extensions do not reference it: they only use `DotFoundry.Sdk`. It ships as a package because the `DotFoundry.Testing` test kit needs it, always at the same version as the rest of the platform packages.

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
