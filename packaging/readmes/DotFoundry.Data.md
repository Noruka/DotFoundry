# DotFoundry.Data

Capa de datos de [DotFoundry](https://github.com/Noruka/DotFoundry): EF Core sobre PostgreSQL con el modelo construido desde los metadatos, sincronización de esquema sin migraciones escritas a mano, ganchos de entidad, campos calculados y registro de cambios.

Las extensiones no lo referencian: solo usan `DotFoundry.Sdk`. Sale como paquete porque lo necesita el kit de pruebas `DotFoundry.Testing`, y siempre en la misma versión que el resto de paquetes de la plataforma.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
