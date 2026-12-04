# DotFoundry.Templates

`dotfoundry-extension` project template for [DotFoundry](https://github.com/Noruka/DotFoundry): an extension with two related tables, their lists and cards, and a test project on `DotFoundry.Testing`.

```bash
dotnet new install DotFoundry.Templates
dotnet new dotfoundry-extension -n Acme.Sales --publisher "Acme"
cd Acme.Sales && dotnet pack
```

`--sample false` starts empty and `--tests false` removes the tests. The `dotnet dotfoundry new` wizard (`DotFoundry.Tool` package) asks the same questions step by step.

The code the template generates is yours: the template is distributed under the MIT-0 license, with no conditions.

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
