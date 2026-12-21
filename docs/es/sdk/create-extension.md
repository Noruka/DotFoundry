# Crear una extensión

[English](../../sdk/create-extension.md) · **Español**

Una extensión es un proyecto de C# que solo referencia `DotFoundry.Sdk` y declara sus tablas, páginas y lógica con
atributos, clases base e interfaces. Se distribuye como un `.nupkg` corriente (`dotnet pack`), cuyo **id de paquete es el
id de la extensión** (`[assembly: Extension("acme.sales")]` ↔ `<PackageId>acme.sales</PackageId>`). Esta página explica cómo
crear el proyecto, cómo se organiza y cómo declara sus dependencias; [Instalar y actualizar](install-upgrade.md) explica
cómo llega a un entorno. Para una primera extensión guiada, sigue [Primeros pasos](../getting-started.md).

## Crear el proyecto

La forma corta es el asistente `dotnet dotfoundry new` (herramienta `tools/DotFoundry.Cli`, paquete `DotFoundry.Tool`):
pregunta los datos de la extensión, enseña un resumen y la crea con la plantilla `dotfoundry-extension`, que viaja dentro de
la herramienta (siempre de la misma versión; no hace falta instalar `DotFoundry.Templates`). Con los paquetes publicados en
nuget.org basta con `dotnet tool install -g DotFoundry.Tool` y `dotnet dotfoundry new`. Sin terminal, el repositorio
plantilla [DotFoundry-extension-template](https://github.com/Noruka/DotFoundry-extension-template) (*Use this template* en
GitHub y `./rename.sh Contoso.Sales`) da lo mismo que la plantilla con sus valores por defecto. Para probar con paquetes
compilados en local (antes de publicar una versión):

```bash
for p in Sdk Metadata Data ControlPlane Runtime Security Testing; do
  dotnet pack src/DotFoundry.$p -c Release -o ./nupkgs              # el SDK y el kit de pruebas (y lo que este trae)
done
dotnet pack tools/DotFoundry.Cli -c Release -o ./nupkgs           # el asistente (DotFoundry.Tool.0.4.1.nupkg)
dotnet tool install -g DotFoundry.Tool --add-source ./nupkgs      # o sin -g, en un dotnet-tools.json del repositorio
dotnet dotfoundry new                                             # pregunta todo
```

| Pregunta | Opción | Por defecto | Regla |
| --- | --- | --- | --- |
| Nombre del proyecto (espacio de nombres) | `[nombre]`, `-n`, `--name` | — (obligatorio) | Letras, dígitos y `_` separados por puntos: `Contoso.Sales` (`DF0340`) |
| Nombre visible | `--display-name` | El nombre | `Name` de `[Extension]` |
| Id de la extensión (id del paquete) | `--id` | El nombre en minúsculas | Minúsculas y dígitos separados por `.`, `-` o `_`, como mucho 63 caracteres (el esquema sale de él); `dotfoundry.*` es de la plataforma (`DF0341`) |
| Editor | `--publisher` | La primera parte del nombre (`Contoso`) | `Authors` del paquete |
| Versión | `--version` | `1.0.0` | `mayor.menor.revisión` con un cuarto número opcional, sin sufijos (`DF0342`) |
| Descripción | `--description` | «Extensión de DotFoundry.» | `Description` del paquete y primera línea del README |
| Tablas y páginas de ejemplo | `--sample [true\|false]`, `--no-sample` | Sí | Sin ellas, solo `App.cs`: la extensión empieza vacía |
| Proyecto de pruebas | `--tests [true\|false]`, `--no-tests` | Sí | `<Nombre>.Tests` con el [kit de pruebas](../extension-testing.md) |
| Carpeta | `-o`, `--output` | `./<Nombre>` | No puede existir con contenido (`DF0343`) |
| Origen de los paquetes de DotFoundry | `--source` | Vacío (nuget.org) | Una carpeta que exista o una dirección http(s) (`DF0345`): escribe un `nuget.config` que la añade |
| Instancia en la que publicar mientras se desarrolla | `--dev-url` | `https://localhost:7501` | Una dirección http(s) (`DF0524`); el destino `local` de `dotfoundry.json` |
| Sandbox en el que publicar | `--dev-environment` | `default/sandbox` | `organización/entorno` (`DF0524`); ver [Publicar en un sandbox](../developer-publish.md) |
| — | `--dotfoundry-version` | La de la herramienta | Versión de `DotFoundry.Sdk` y `DotFoundry.Testing` que se referencian |

Lo que viene en la línea de órdenes no se pregunta y, si está mal, es un error (`error DF0342: …`, código de salida 1; 2 si
la opción no existe, `DF0347`). Con `--yes` o la entrada redirigida no pregunta nada: lo que falta toma su valor por
defecto y el nombre es obligatorio (`DF0346`). Una respuesta no válida se vuelve a preguntar. Los textos salen en español
con la cultura de la interfaz en español (`LANG=es_ES.UTF-8`) y en inglés si no.

```bash
dotnet dotfoundry new Contoso.Sales --publisher "Contoso Ltd" --version 1.0.0 --no-sample --source ./nupkgs --yes
cd Contoso.Sales
dotnet build                                                    # también deja el .nupkg en bin/Debug
dotnet test --project Contoso.Sales.Tests                       # con DOTFOUNDRY_TEST_PG, también las de base de datos
dotnet pack -c Release                                          # contoso.sales.1.0.0.nupkg
```

El proyecto se compila con `<DebugType>embedded</DebugType>`: los símbolos van dentro del ensamblado, así que los errores
en un entorno muestran fichero y línea y la extensión se puede depurar. Un paquete sin símbolos se instala con un aviso
(`DF0430`). Para restaurar exactamente lo que ejecuta un entorno, o para grabar lo que hace la extensión en un entorno y reproducirlo
en VS Code, ver [Depurar extensiones](../debugging.md).

Para crear la plantilla de `dotnet new` sin el asistente (los mismos datos son sus parámetros: `--id`, `--displayName`,
`--publisher`, `--extensionVersion`, `--description`, `--sample`, `--tests`, `--dotfoundryVersion`):

```bash
dotnet pack templates -c Release -o ./nupkgs                    # la plantilla (DotFoundry.Templates.0.4.1.nupkg)
dotnet new install ./nupkgs/DotFoundry.Templates.0.4.1.nupkg
dotnet new dotfoundry-extension -n Acme.Sales                       # tablas, listas, fichas y su proyecto de pruebas
cd Acme.Sales && dotnet new nugetconfig && dotnet nuget add source ../nupkgs -n local
```

Mientras los paquetes no estén en un feed, la carpeta `./nupkgs` hace de origen en el `nuget.config` del proyecto. El proyecto
`<Nombre>.Tests` usa el [kit de pruebas](../extension-testing.md): comprueba el modelo y el paquete sin base de datos y, con el
ejemplo, instala la extensión en un PostgreSQL de prueba para usar sus fichas y listas.

## Comprobar sin instalar

`dotnet dotfoundry check`, lanzado en la carpeta de la extensión, compila el proyecto y
compila el modelo de la extensión como lo hará la plataforma (las dependencias, las DLL con `[Extension]` de la carpeta de
salida) y lista los errores `DF` con su tipo, sin base de datos ni host; termina con código 1 si hay alguno. Sin argumento
busca el proyecto de la extensión en la carpeta actual: el único `.csproj` que haya o, en una carpeta con varios proyectos
(una solución), el único de ella o de sus subcarpetas que referencia `DotFoundry.Sdk` y no `DotFoundry.Testing`. También
admite una carpeta, un `.csproj` o un `.dll` ya compilado (`dotnet dotfoundry check Contoso.Sales`), `-c Release` para
compilar y comprobar otra configuración (por defecto `Debug`) y `--no-build` para comprobar la última compilación.
`DF0348` indica que no encontró el proyecto, que la compilación falló o que la DLL no es una extensión. Sirve en el
proceso de compilación de la extensión antes de subir el paquete.

Después compara la compilación con la última versión publicada en nuget.org (o en el origen de `--source`, o con el paquete
de `--baseline`) y falla si desaparece algo que usan otras extensiones o clientes de la API sin una versión mayor nueva, o
si una tabla o un campo perdería datos (`DF0590`–`DF0597`); `--no-baseline` se lo salta. Ver
[Cambios incompatibles entre versiones](breaking-changes.md). El `.github/workflows/check.yml` de la plantilla lo ejecuta
en cada push y pull request.

## Publicar en un sandbox en un paso

El proyecto también tiene un `dotfoundry.json` con el sandbox en el que se
publica y las tareas de VS Code para ello: `dotnet dotfoundry publish` lo comprueba, empaqueta, sube e instala (la
primera vez inicia sesión en el navegador), y F5 hace lo mismo y conecta el depurador. Ver
[Publicar en un sandbox desde el editor](../developer-publish.md).

El asistente se prueba en `CliTests`: los argumentos, las reglas, las preguntas con respuestas escritas y la extensión creada
de punta a punta con la plantilla del repositorio (`--template`, opción interna para eso).

## Estructura del proyecto

Un proyecto de extensión tiene **un objeto por archivo**, en una **carpeta por tipo de objeto**, y el tipo va en el
nombre del archivo antes de `.cs`. La plantilla, el asistente y las extensiones de ejemplo lo siguen; la
plataforma no lo comprueba (el compilador solo ve clases), pero una estructura común hace que cualquier extensión se
recorra igual:

```text
Contoso.Sales/
  App.cs                               [assembly: Extension(...)] y otros atributos de ensamblado
  SalesStartup.Startup.cs              IExtensionStartup
  Tables/Customer.Table.cs
  TableExtensions/CustomerLoyalty.TableExt.cs
  Pages/CustomerList.Page.cs
  Pages/CustomerCard.Page.cs
  PageExtensions/CustomerCardLoyalty.PageExt.cs
  Enums/CustomerKind.Enum.cs
  ...
  Translations/Contoso.Sales.es.json
  Icons/loyalty-card.svg
```

| Objeto | Tipo base o atributo | Carpeta | Sufijo del archivo |
| --- | --- | --- | --- |
| Tabla | `TableEntity`, `SetupTable` (también las tablas virtuales y las opciones de un informe o diálogo) | `Tables/` | `.Table.cs` |
| Extensión de tabla | `TableExtension<T>` | `TableExtensions/` | `.TableExt.cs` |
| Página | `ListPage<T>`, `CardPage<T>`, `ListPartPage<T>`, `FactBoxPage<T>`, `ApiPage<T>`, `SetupPage<T>`, `WizardPage<T>`, `WorksheetPage<T>`, `CalendarPage<T>`, `KanbanPage<T>`, `GanttPage<T>`, `DiagramPage<T>` | `Pages/` | `.Page.cs` |
| Extensión de página | `PageExtension<T>`, o una clase con `[ExtendsPage]` que añade acciones | `PageExtensions/` | `.PageExt.cs` |
| Enumerado | `enum` de C#, `ExtensibleEnum<T>` | `Enums/` | `.Enum.cs` |
| Extensión de enumerado | `[ExtendsEnum]` | `EnumExtensions/` | `.EnumExt.cs` |
| Role Center | `RoleCenter` | `RoleCenters/` | `.RoleCenter.cs` |
| Widget | `CueWidget<T>`, `ChartWidget<T>`, `ListWidget<T>`, `LinksWidget`, `ValueWidget<T>` | `Widgets/` | `.Widget.cs` |
| Informe | `ReportDefinition`, `ReportDefinition<TOptions>` | `Reports/` | `.Report.cs` |
| Categoría de uso | `UsageCategoryDefinition` | `UsageCategories/` | `.UsageCategory.cs` |
| Consulta | `QueryDefinition<TRow>` | `Queries/` | `.Query.cs` |
| Fila de consulta | `QueryRow` | `Queries/` | `.QueryRow.cs` |
| Conjunto de permisos | `PermissionSetDefinition` | `PermissionSets/` | `.PermissionSet.cs` |
| Evento de integración | `IIntegrationEvent` (un `record`) | `Events/` | `.Event.cs` |
| Suscriptor de eventos | Una clase con métodos `[EventSubscriber]` (eventos de tabla, de acción de página o de integración) | `EventSubscribers/` | `.EventSubscriber.cs` |
| Trabajo | `IJob` | `Jobs/` | `.Job.cs` |
| Arreglo de error | `IErrorFix` (ver [Errores y trabajo protegido](protected-work-errors.md#arreglos-ierrorfix)) | `ErrorFixes/` | `.ErrorFix.cs` |
| Manejador de notificación | `INotificationHandler` (ver [Notificaciones](notifications.md#botones-que-ejecutan-código-inotificationhandler)) | `NotificationHandlers/` | `.NotificationHandler.cs` |
| Instalación y actualización | `ExtensionLifecycle`; una clase de paso de actualización a la que llama | `Lifecycle/` | `.Lifecycle.cs`, `.Upgrade.cs` |
| Interfaz | `interface` (el contrato de un servicio, la interfaz de un enumerado extensible) | `Interfaces/` | `.Interface.cs` |
| Servicio y otro código | La implementación de un servicio o de la interfaz de un enumerado, una clase auxiliar estática | `Services/` | `.Service.cs` |
| Arranque | `IExtensionStartup` | Raíz del proyecto | `.Startup.cs` |
| Traducciones | `{Ensamblado}.{idioma}.json` | `Translations/` | `.es.json`, … |
| Icono | Un archivo SVG (ver [Iconos](icons-personalization.md#iconos)) | `Icons/` | `.svg` |

El archivo se llama como su clase: `CustomerCard.Page.cs` contiene `CustomerCard`. Reglas que lo acompañan:

- **Las carpetas no cambian el espacio de nombres**: todas las clases se quedan en el espacio de nombres raíz del
  proyecto (`Contoso.Sales`), así que mover un archivo de carpeta nunca rompe otra extensión ni un test que lo use.
- **Un objeto por archivo.** Un tipo que solo existe como parte de la firma de otro objeto (por ejemplo, el `record`
  que devuelve la interfaz de un servicio) va en el archivo de ese objeto; lo que usan otros objetos tiene su propio
  archivo.
- **El nombre dice lo que es**: las listas acaban en `List`, las fichas en `Card`, las partes en `Part`, los FactBoxes
  en `FactBox`, las páginas API en `Api`, los conjuntos de permisos en `Permissions` y los trabajos en `Job`. Una
  extensión de página se llama como la página que extiende más lo que añade (`CustomerCardFleet`).
- `App.cs` se queda en la raíz con `[assembly: Extension]` y cualquier otro atributo de ensamblado.

## Dependencias y versiones

Dependencias y versiones de una extensión:

```csharp
[assembly: Extension("northwind.helpdesk", Name = "Northwind Helpdesk", Dependencies = ["northwind.crm>=1.0"])]
[assembly: AssemblyVersion("1.2.0")]
```

- `ShowMyCode = false` en el mismo atributo oculta el código de la extensión en el feed de símbolos del entorno: quien
  la descarga para construir sobre ella recibe solo su estructura, sin cuerpos de métodos ni símbolos
  ([Depurar extensiones](../debugging.md)).
- `Telemetry` y `TelemetryHeaders` declaran el destino OpenTelemetry del publicador, que recibe la telemetría de la
  extensión cuando el personal de cada instancia lo permite ([Telemetría](../telemetry.md#declarar-tu-destino)).
- Cada dependencia es el id de otra extensión y, opcionalmente, `>=` y su versión mínima, de 2 a 4 números (`1.2`,
  `1.2.0` y `1.2.0.0` son la misma). Sin versión vale cualquiera. Una mal escrita, repetida o que se nombra a sí misma es
  `DF0290` (también en el analizador); una que falta o es más antigua que la mínima, `DF0291`; un ciclo, `DF0292`.
- La versión de la extensión es la de su ensamblado (`AssemblyVersion`, la que también usa el ciclo de vida). La del
  paquete (`<Version>` del `.csproj`) tiene que coincidir en los números; puede llevar sufijo preliminar
  (`1.2.0-beta1`), que a igualdad de números es anterior, como en NuGet.
- **No se baja de versión**: un paquete con una versión menor que la instalada es *Invalid*. Para volver atrás se publica
  una versión nueva con el código anterior.
- **La misma versión** se acepta con un aviso (WARN), para reinstalar un paquete rehecho sin cambiar el número; su
  código de upgrade no corre porque la versión no sube.
- Una versión nueva de una extensión de la que dependen otras se valida y se instala junto a ellas: si una necesita una
  versión mínima mayor (`ERR The installed extension '…' needs …`) o deja de compilar con la nueva, el paquete es
  *Invalid*.
- Al arrancar, un paquete cuya dependencia falta o es más antigua que la mínima no se carga (queda *Failed* con el motivo)
  y el resto del entorno arranca igual.

## Probarlo con una muestra

Las extensiones de ejemplo de `tests/Fixtures` son proyectos de extensión normales: empaqueta una y súbela a un entorno
(ver [Instalar y actualizar](install-upgrade.md)), o recórrelas en [Extensiones de ejemplo](../samples.md).

```bash
dotnet pack tests/Fixtures/Fabrikam.Vehicles -c Release -o ./nupkgs    # fabrikam.vehicles.1.0.0.nupkg
```
