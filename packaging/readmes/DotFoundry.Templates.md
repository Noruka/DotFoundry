# DotFoundry.Templates

Plantilla de proyecto `dotfoundry-extension` de [DotFoundry](https://github.com/Noruka/DotFoundry): una extensión con dos tablas relacionadas, sus listas y sus fichas, y su proyecto de pruebas sobre `DotFoundry.Testing`.

```bash
dotnet new install DotFoundry.Templates
dotnet new dotfoundry-extension -n Acme.Sales --publisher "Acme"
cd Acme.Sales && dotnet pack
```

`--sample false` empieza vacía y `--tests false` quita las pruebas. El asistente `dotnet dotfoundry new` (paquete `DotFoundry.Tool`) pregunta lo mismo paso a paso.

El código que genera la plantilla es tuyo: la plantilla se distribuye con licencia MIT-0, sin condiciones.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
