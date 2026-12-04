# DotFoundry.Security

Security of [DotFoundry](https://github.com/Noruka/DotFoundry): local users with ASP.NET Core Identity on PostgreSQL, OpenID Connect server with OpenIddict (web with authorization code and PKCE, M2M API clients), TOTP and RBAC through permission sets.

Extensions do not reference it: they only use `DotFoundry.Sdk`. It ships as a package because the `DotFoundry.Testing` test kit needs it, always at the same version as the rest of the platform packages.

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
