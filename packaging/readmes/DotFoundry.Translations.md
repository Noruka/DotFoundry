# DotFoundry.Translations

`dotfoundry-translations` tool for [DotFoundry](https://github.com/Noruka/DotFoundry): generates and checks the translation files (`Translations/{name}.{language}.json`) of an extension.

```bash
dotnet tool install --global DotFoundry.Translations
dotfoundry-translations . --lang es          # creates or completes Translations/*.es.json
dotfoundry-translations . --lang es --check  # fails if any text is left untranslated
```

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
