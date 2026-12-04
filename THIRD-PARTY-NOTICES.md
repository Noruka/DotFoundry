# Avisos de terceros

DotFoundry se distribuye con la licencia [MPL-2.0](LICENSE). La plantilla de extensión (`templates/`) y las extensiones de
prueba (`tests/Fixtures/`, copia de las del repositorio DotFoundry-samples) van con [MIT-0](templates/LICENSE). Este archivo recoge lo que el repositorio, la imagen de Docker y los
paquetes NuGet incluyen o usan de terceros, con su licencia. Las licencias son las que declaran los paquetes en la versión
fijada en `Directory.Packages.props`; al subir una versión, revisa que no cambie (por eso PDFsharp-MigraDoc se queda en 6.2.x:
desde la 6.5 es AGPL-3.0).

## Incluido en el repositorio

| Qué | Dónde | Licencia |
| --- | --- | --- |
| Fuente Inter 4.1 (Rasmus Andersson) | `src/DotFoundry.UI/wwwroot/fonts`, `src/DotFoundry.Reporting/Fonts` | SIL Open Font License 1.1 (`Inter-LICENSE.txt` junto a la fuente) |
| SDK de Dynasoft Hub 2026.11.26.3 (Dynasoft) | `packages/hub/*.nupkg`, solo para el proyecto opcional `DotFoundry.Hub` | Apache-2.0 |
| CSS generado por Tailwind CSS 4 | `src/DotFoundry.UI/wwwroot/css/app.css` | MIT |
| Icono de Lucide (`anvil`) en el favicon y el icono de los paquetes | `src/DotFoundry.UI/wwwroot/favicon`, `packaging/icon.png` | ISC |

## Paquetes NuGet que usa la plataforma

| Paquete | Para qué | Licencia |
| --- | --- | --- |
| Microsoft.EntityFrameworkCore, Microsoft.AspNetCore.*, Microsoft.Extensions.*, System.Security.Cryptography.* | Base de .NET | MIT |
| Npgsql.EntityFrameworkCore.PostgreSQL | Proveedor de PostgreSQL | PostgreSQL |
| BlazorBlueprint.Components (y sus iconos de Lucide) | Componentes de la interfaz | Apache-2.0 |
| Z.Blazor.Diagrams | Lienzo de los diagramas | MIT |
| OpenIddict.AspNetCore, OpenIddict.EntityFrameworkCore | Servidor OpenID Connect | Apache-2.0 |
| Hangfire.Core, Hangfire.AspNetCore | Jobs en segundo plano | LGPL-3.0 (o comercial) |
| Hangfire.PostgreSql | Almacén de Hangfire en PostgreSQL | LGPL-3.0 |
| Newtonsoft.Json | JSON (dependencia de Hangfire) | MIT |
| Microsoft.OData.Core, Microsoft.OData.Edm | API OData v4 | MIT |
| NuGet.Versioning, NuGet.Frameworks | Galerías de extensiones | Apache-2.0 |
| AWSSDK.S3 | Archivos en servicios compatibles con S3 | Apache-2.0 |
| MailKit, MimeKit (y BouncyCastle.Cryptography) | Envío de correo por SMTP | MIT |
| Cronos | Expresiones cron de la cola de trabajos | MIT |
| HtmlSanitizer (y AngleSharp, AngleSharp.Css) | Sanear el HTML de los correos | MIT |
| ClosedXML | Excel | MIT |
| PDFsharp-MigraDoc 6.2.4 | PDF | MIT |
| OpenTelemetry.* | Trazas y métricas | Apache-2.0 |
| Aspire.Hosting.PostgreSQL | Arranque local en desarrollo (AppHost) | MIT |
| Microsoft.CodeAnalysis.* | Analizador del SDK | MIT |
| xunit.v3.*, Microsoft.NET.Test.Sdk, PdfPig | Kit de pruebas y pruebas del repositorio | Apache-2.0 / MIT |

Hangfire es LGPL-3.0: DotFoundry lo usa como biblioteca sin modificarla, lo que esa licencia permite desde código con otra
licencia. Quien modifique Hangfire tiene que cumplir la LGPL con esos cambios.

## Imagen de Docker

La imagen parte de `mcr.microsoft.com/dotnet/aspnet:10.0` (MIT, sobre Debian con sus propias licencias) y el compose usa
`postgres:18` (licencia PostgreSQL) y, para el autoalojamiento, `caddy:2` (Apache-2.0).
