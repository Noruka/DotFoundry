# DotFoundry.Tool

Herramienta de línea de órdenes de [DotFoundry](https://github.com/Noruka/DotFoundry).

```bash
dotnet tool install --global DotFoundry.Tool
dotnet dotfoundry new      # asistente: crea una extensión preguntando nombre, id, editor, versión…
dotnet dotfoundry check bin/Debug/net10.0/Acme.Sales.dll   # compila su modelo como la plataforma (todos los DF)
```

La plantilla de extensión va dentro de la herramienta, así que asistente y plantilla son siempre de la misma versión.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
