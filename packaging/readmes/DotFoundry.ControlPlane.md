# DotFoundry.ControlPlane

Plano de control de [DotFoundry](https://github.com/Noruka/DotFoundry): organizaciones, entornos (*Production* o *Sandbox*), sus miembros y licencias. Vive en la base de datos de control, no en la de cada entorno.

Las extensiones no lo referencian: solo usan `DotFoundry.Sdk`. Sale como paquete porque lo necesita el kit de pruebas `DotFoundry.Testing`, y siempre en la misma versión que el resto de paquetes de la plataforma.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
