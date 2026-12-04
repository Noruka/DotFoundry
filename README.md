# DotFoundry

Framework para construir aplicaciones de negocio en C# y .NET 10, basado en tablas, páginas, extensiones instalables, entornos y empresas, sin ser un ERP: un desarrollador declara **tablas** y **páginas** con atributos de C# y el framework trae el resto del fullstack (esquema en PostgreSQL con EF Core, UI generada con Blazor Blueprint, instalación de extensiones, jobs con Hangfire, tenants). Sin lenguaje propio: las extensiones se escriben en C# y consultan con LINQ.

**Estado:** versión 0.1, en desarrollo activo. Hasta la 1.0 el SDK puede cambiar entre versiones; los cambios se anuncian en las notas de cada versión.

**Licencia:** código abierto con [MPL-2.0](LICENSE). Puedes montar tu instancia y usarla para lo que quieras; las mejoras a los archivos de DotFoundry se publican con su código (mejor como PR aquí, ver [CONTRIBUTING.md](CONTRIBUTING.md)), y las extensiones que escribas con el SDK son tuyas y pueden ser privadas. La plantilla y los ejemplos van con [MIT-0](templates/LICENSE).

**Repositorios:** este es el framework. Los ejemplos están en [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) y la plantilla para empezar una extensión en [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template). Los paquetes (`DotFoundry.Sdk`, `DotFoundry.Testing`, `DotFoundry.Templates`, la herramienta `DotFoundry.Tool`…) están en nuget.org: `dotnet tool install -g DotFoundry.Tool` y `dotnet dotfoundry new` crean una extensión desde la terminal. Avisos de terceros en [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); para informar de un fallo de seguridad, [SECURITY.md](SECURITY.md).

La documentación técnica completa empieza en [`docs/README.md`](docs/README.md): arquitectura, runtime, datos y esquema, interfaz, SDK de extensiones, entornos, seguridad, despliegue y códigos de error.

## Montar tu instancia

Con Docker en un servidor con dominio propio (Caddy pone el certificado):

```bash
git clone https://github.com/Noruka/DotFoundry.git && cd DotFoundry
cp .env.example .env      # contraseñas, primer administrador y dominio
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
```

La guía completa (otros proxies, sin Docker, copias de seguridad, actualizar) está en [`docs/autoalojamiento.md`](docs/autoalojamiento.md); en Coolify, [`docs/despliegue.md`](docs/despliegue.md).

## Paquetes NuGet

| Paquete | Para qué |
| --- | --- |
| `DotFoundry.Sdk` | Lo único que referencia una extensión (con el analizador y sus correcciones) |
| `DotFoundry.Tool` | `dotnet dotfoundry new` (asistente) y `dotnet dotfoundry check` |
| `DotFoundry.Templates` | Plantilla `dotnet new dotfoundry-extension` |
| `DotFoundry.Testing` | Kit de pruebas de extensiones (y sus dependencias `DotFoundry.Runtime`, `.Data`, `.Metadata`, `.ControlPlane`, `.Security`) |
| `DotFoundry.Translations` | Herramienta `dotfoundry-translations` |

Cómo se publican: [`docs/desarrollo.md`](docs/desarrollo.md#publicar-los-paquetes).

## Cómo arrancar en desarrollo

Requisitos: SDK de .NET 10 y Docker (para el PostgreSQL 18 de Aspire).

```bash
dotnet run --project src/DotFoundry.Host.AppHost
```

El AppHost levanta PostgreSQL 18 y el host web. Al arrancar, el host compila los metadatos de las extensiones, crea en PostgreSQL los esquemas y tablas que falten y arranca Hangfire (`/jobs`). En la web, `Ctrl+K` abre el buscador de páginas.

La plataforma es multiempresa: cada cliente tiene entornos (*Production* o *Sandbox*), cada entorno es su propia base de datos (`dotfoundry_env_<cliente>_<entorno>`) con sus empresas, y el usuario elige empresa y entorno desde el selector de la cabecera. El primer arranque crea el cliente `default`, el entorno `production` y la empresa `Main`; los administradores crean, copian y borran entornos en la página **Environments** (Ctrl+K). Ver `docs/entornos.md`.

Pruebas (las de base de datos necesitan un PostgreSQL con usuario administrador; sin la variable se saltan):

```bash
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

La aplicación exige sesión: en desarrollo entra con `admin@dotfoundry.local` / `Admin12345678` (`appsettings.Development.json`); en producción el primer administrador lo dan `DOTFOUNDRY_ADMIN_EMAIL` y `DOTFOUNDRY_ADMIN_PASSWORD`. Usuarios, roles, conjuntos de permisos y clientes de la API se administran desde el menú de usuario o Ctrl+K; ver `docs/seguridad.md`.

Despliegue en Coolify: `Dockerfile` y `docker-compose.yml` en la raíz (host web + PostgreSQL 18), ver `docs/despliegue.md`.

## Cómo se escribe una extensión

Una extensión es un proyecto que solo referencia `DotFoundry.Sdk` (ver `Acme.Customers` en [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples)):

```csharp
[assembly: Extension("acme.customers", Name = "Acme Customers")]   // la declaración de la extensión; su esquema es acme_customers

[Table("customer"), Caption("Customer")]
public class Customer : TableEntity
{
    [Key, MaxLength(20), Field("no"), Caption("No.")]
    public string No { get; set; } = "";

    [Field("credit_limit")]
    public decimal CreditLimit { get; set; } = 1000m;                  // valor por defecto: C#, sin Init

    public override void OnValidate(string field) { /* FieldValidationException para rechazar */ }
}

[Page, Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.CreditLimit).Format("N2");
        list.CardPage<CustomerCard>();
        list.Paging(PagingMode.InfiniteScroll);                        // toda lista va paginada; aquí se elige cómo
    }
}
```

- `[Table("customer")]` y `[Field("credit_limit")]` llevan el nombre físico en PostgreSQL (snake_case). La clase y la propiedad son el nombre humano y se renombran libremente; el analizador de Roslyn (`DotFoundry.Sdk.Analyzers`) marca lo que falte y lo rellena con un clic.
- Los cambios destructivos (borrar un campo, cambiar un tipo, acortar una longitud) se rechazan al sincronizar: el camino es `[Obsoleted(ObsoleteState.Pending)]` y un paso de actualización.
- `[TableRelation(typeof(Customer))]` en un campo es una relación entre tablas: clave foránea en PostgreSQL (también entre extensiones), desplegable con búsqueda paginada en la ficha y comprobación al guardar. `[FlowField(FlowMethod.Sum, typeof(SalesInvoice), nameof(SalesInvoice.Amount))]` más `[FlowFilter(...)]` es un campo calculado como un FlowField: sin columna, una subconsulta en la misma consulta que trae las filas, de solo lectura y ordenable y filtrable en SQL (ver `docs/extensiones.md`).
- Cada campo se pinta con el componente de Blazor Blueprint que toca por su tipo o con el que pide `.Control(FieldControl.X)` (estrellas, deslizador, etiquetas, máscara, hora, selector múltiple, color, texto enriquecido, imagen, insignia con estilo, código de barras, QR…), y la ficha coloca sus grupos como tarjetas, FastTabs o pestañas (`card.Layout(...)`); ver `docs/componentes.md`.
- `TableEntity` aporta `SystemId` (uuid v7), `SystemCreatedAt/By`, `SystemModifiedAt/By` y los ganchos `OnInsert`, `OnModify`, `OnDelete`, `OnValidate` (sin `Init`: los valores por defecto los da C#). La concurrencia optimista usa el `xmin` de PostgreSQL.

## Estructura

| Proyecto | Qué hace |
| --- | --- |
| `DotFoundry.Sdk` | Lo único que referencia una extensión: atributos, `TableEntity`, `ListPage<T>`, `CardPage<T>`, `RoleCenter` y los widgets (`CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget`), contratos (`ICurrentUser`, `IPermissions`) |
| `DotFoundry.Metadata` | `MetadataCompiler`: de los ensamblados al `MetadataModel` inmutable, con la validación (códigos `DF0001`…) |
| `DotFoundry.Data` | `PlatformDbContext` con modelo dinámico, `SchemaSynchronizer`, interceptor de ganchos |
| `DotFoundry.Runtime` | Registro de la plataforma (`AddDotFoundryPlatform`), `UnitOfWorkScope` (una transacción por acción), `TableService`, `EntityTools.Validate`, Hangfire; `Extensions/` (catálogo, paquetes, validación, carga en caliente); `RoleCenters/` (perfiles, disposición por usuario, datos de los widgets, Role Center del administrador) |
| `DotFoundry.Security` | Usuarios locales (Identity), servidor de tokens OpenIddict (solo clientes M2M con client credentials), conjuntos de permisos y roles (RBAC), `IPermissions` e `ICurrentUser` del host |
| `DotFoundry.UI` | Shell con App Bar, Command (`Ctrl+K`), menú de usuario y tema (`wwwroot/css/theme.css`, variables claro/oscuro de Blazor Blueprint; `wwwroot/css/app.css`, utilidades de Tailwind compiladas desde `tools/tailwind`); inicio = Role Center del perfil del usuario (`Pages/RoleCenters`: Dashboard Grid con modo edición, widgets de indicador, lista, gráfico y enlaces); `PageHost` con `ListView`, `CardView` y `DiagramView`; cada página con su dirección legible (`PageRoutes`, `/customers/C0001`) y navegación con atrás del navegador; pantallas de cuenta (`/account/...`); las de sistema son páginas declaradas como las de una extensión |
| `DotFoundry.Reporting` | Motores de informes: PDF con MigraDoc (fuente Inter incrustada) y Excel con ClosedXML. Ver `docs/informes.md` |
| `DotFoundry.Sdk.Analyzers`, `DotFoundry.Sdk.CodeFixes` | Analizador y corrección para `[Table]` y `[Field]` |
| `DotFoundry.Host.Web`, `DotFoundry.Host.AppHost`, `DotFoundry.ServiceDefaults` | Blazor Server y Aspire |
| `tests/Fixtures/Acme.Customers` | Copia de prueba del ejemplo de DotFoundry-samples: extensión instalable (`dotnet pack` y página *Extensions*): clientes y facturas de venta (relación y campos calculados), con sus listas, fichas y acciones, más los widgets y el Role Center «Sales Manager» |
| `tests/Fixtures/Fabrikam.Vehicles` | Extensión instalable de prueba: se empaqueta con `dotnet pack` y se sube desde la pantalla de extensiones; depende de `acme.customers` (relación entre extensiones) |
| `tests/Fixtures/Northwind.*` | Copia de prueba de las cinco apps SaaS de ejemplo (CRM, soporte, proyectos, reservas, suscripciones) que validan el alcance del framework; se instalan como paquetes, como Acme. Ver `docs/ejemplos.md` |
| `templates/DotFoundry.Extension` | Plantilla `dotnet new dotfoundry-extension` (paquete `DotFoundry.Templates`) |
| `tools/DotFoundry.Cli` | Asistente `dotnet dotfoundry new` (paquete `DotFoundry.Tool`): pregunta nombre, id, editor, versión y lo demás, y crea la extensión con la plantilla |

## Hoja de ruta

1. **Esqueleto con Aspire y núcleo de metadatos** (hecho).
2. **Cliente genérico** (hecho): `ListView` pinta una `ListPage` con el Data Grid de Blueprint (siempre paginado: páginas de 10/20/50/100 o desplazamiento infinito virtualizado por lotes de 50; orden y filtro por columna en SQL; selección y «seleccionar todas las que coinciden» para borrar) y `CardView` una `CardPage` con sus grupos de campos, `Validate` en cada cambio, Guardar con control de concurrencia (`xmin`) y Borrar. Debajo, `TableService` (una transacción por acción) y `TableQuery` (filtros, orden y tramo construidos como expresiones sobre el tipo de la tabla).
3. **Extensiones instalables** (hecho): un `.nupkg` de librería de clases se sube con «Upload» en la página **Extensions** (estilo PTE), se guarda en la tabla de sistema `dotfoundry.extension_package`, un job de Hangfire (cola `validation`) lo compila fuera del tenant y deja el informe, e Instalar lo carga en un `AssemblyLoadContext` recolectable, recompila el modelo, crea sus tablas y lo publica sin reiniciar; Desinstalar lo quita del modelo y conserva sus datos. Se crea con `dotnet new dotfoundry-extension` (ver `docs/extensiones.md`).
4. **Extensión de prueba** (hecho): `tests/Fixtures/Fabrikam.Vehicles` recorre el ciclo completo en `tests/e2e/extensions.mjs` (subir, validar, instalar, crear una fila, desinstalar y reinstalar conservando los datos).
5. **Role Centers** (hecho): la página de inicio es el Role Center del perfil del usuario; las extensiones declaran widgets (`CueWidget<T>`, `ListWidget<T>`, `ChartWidget<T>`, `LinksWidget`) y Role Centers con `[Profile]`, y cada usuario mueve, redimensiona, quita y añade widgets desde «Edit layout», con su disposición guardada en `dotfoundry.role_center_layout` (ver `docs/extensiones.md`).
6. **Multiempresa y entornos** (hecho): plano de control (`dotfoundry_control`: clientes y entornos) en la base `dotfoundry`, una base de datos por entorno, empresas con `DataPerCompany` (columna `company_name` delante de la clave y filtro global de EF Core), selector de empresa y entorno en la cabecera y páginas **Environments** y **Platform customers** para crear, copiar (sandbox desde producción) y borrar entornos con jobs de Hangfire (ver `docs/entornos.md`).
7. **Extensibilidad entre extensiones** (hecho): extensiones de tabla (`[ExtendsTable]`, tabla compañera por `SystemId`) y de página con disposición (`PageExtension<T>`), eventos de tabla y de integración entre extensiones (`[EventSubscriber]`, `IEventPublisher`), pasos de instalación y actualización por entorno y por empresa con etiquetas de upgrade (`ExtensionLifecycle`), servicios propios por inyección (`IExtensionStartup`), jobs de Hangfire declarados con `[Job]` y conjuntos de permisos en código (`[PermissionSet]`). Muestra: `tests/Fixtures/Fabrikam.Vehicles` extiende `Customer` de Acme (ver `docs/extensiones.md`, «Fase 3»).
8. **Diagramas** (hecho): tipo de página `DiagramPage<T>` con Z.Blazor.Diagrams, configurable desde el SDK (ver `docs/extensiones.md`, «Diagramas»).
9. **Navegación por URL, guardado automático y edición en línea** (hecho): dirección legible por página, ficha sin botón Save, «Edit list» celda a celda, inserción en línea (`DelayedInsert`) y campos `[AutoIncrement]` (ver `docs/interfaz.md`).
10. **Documentación técnica** (hecho, 12/10/2026): `docs/README.md` como índice, actualizada en el mismo PR que cada desarrollo.
11. **Extensiones de ejemplo SaaS** (hecho, 15/10/2026): cinco apps Northwind hechas solo con el SDK y la lista de huecos del framework para elegir los siguientes pasos (ver `docs/ejemplos.md`).
12. **Pantallas de sistema como páginas** (hecho, 15/10/2026): extensiones, empresas, entornos, clientes de la plataforma, trabajos en segundo plano, usuarios, roles, conjuntos de permisos, clientes de la API y «My settings» son páginas declaradas sobre tablas virtuales (`TableSource<T>`), en Ctrl+K bajo «Administration»; las direcciones antiguas redirigen (ver `docs/extensiones.md`, «Tablas virtuales y orígenes»).
13. **Informes** (hecho, 13/11/2026): `[Report]` con dataset, opciones, diseños PDF y Excel escritos en C#, petición con vista previa, descarga, segundo plano con bandeja *Report Inbox* y `[PageReport]` en las páginas; permisos propios (ver `docs/informes.md`). Después: exportar e importar Excel desde las listas y copiar empresa.
