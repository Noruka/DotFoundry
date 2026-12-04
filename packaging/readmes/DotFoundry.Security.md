# DotFoundry.Security

Seguridad de [DotFoundry](https://github.com/Noruka/DotFoundry): usuarios locales con ASP.NET Core Identity sobre PostgreSQL, servidor OpenID Connect con OpenIddict (web con código y PKCE, clientes M2M de la API), TOTP y permisos RBAC por conjuntos de permisos.

Las extensiones no lo referencian: solo usan `DotFoundry.Sdk`. Sale como paquete porque lo necesita el kit de pruebas `DotFoundry.Testing`, y siempre en la misma versión que el resto de paquetes de la plataforma.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
