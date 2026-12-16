---
_layout: landing
---

# DotFoundry

A framework for building business applications in C# and .NET 10. You declare **tables** and **pages** with C# attributes in an
extension; the platform gives you the PostgreSQL schema, a Blazor Blueprint UI, an OData API, background jobs,
environments, companies and security.

| | |
| --- | --- |
| **New to DotFoundry?** | [Getting started: your first extension](../getting-started.md) |
| **What can the SDK do?** | [SDK overview](../sdk-overview.md) |
| **Every attribute, base class and contract** | [API reference](api/index.md) |
| **All the technical documentation** | [Documentation index](../README.md) |
| **Run your own instance** | [Self-hosting](../self-hosting.md) |

## En español

La documentación completa está también en castellano: [índice](../es/README.md),
[primeros pasos](../es/getting-started.md) y [visión general del SDK](../es/sdk-overview.md). La referencia de la API se
genera de los comentarios del código y está en inglés.

## Packages

| Package | What it is |
| --- | --- |
| [`DotFoundry.Sdk`](https://www.nuget.org/packages/DotFoundry.Sdk) | The only package an extension references: attributes, base classes and contracts |
| [`DotFoundry.Testing`](https://www.nuget.org/packages/DotFoundry.Testing) | Test kit to run an extension against a real platform without a browser |
| [`DotFoundry.Tool`](https://www.nuget.org/packages/DotFoundry.Tool) | `dotnet dotfoundry`: new extension wizard, model check, symbols and debugging |
| [`DotFoundry.Templates`](https://www.nuget.org/packages/DotFoundry.Templates) | `dotnet new dotfoundry-extension` |

DotFoundry is open source under the [MPL-2.0](../../LICENSE) license. Source code, issues and releases are on
[GitHub](https://github.com/Noruka/DotFoundry).
