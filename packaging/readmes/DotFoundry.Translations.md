# DotFoundry.Translations

Herramienta `dotfoundry-translations` de [DotFoundry](https://github.com/Noruka/DotFoundry): genera y comprueba los ficheros de traducción (`Translations/{nombre}.{idioma}.json`) de una extensión.

```bash
dotnet tool install --global DotFoundry.Translations
dotfoundry-translations . --lang es          # crea o completa Translations/*.es.json
dotfoundry-translations . --lang es --check  # falla si queda algún texto sin traducir
```

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
