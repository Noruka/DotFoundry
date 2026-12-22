# Pruebas de extensiones (`DotFoundry.Testing`)

[English](../extension-testing.md) · **Español**

El kit de pruebas permite a quien escribe una extensión probarla como la usaría una persona, sin navegador y sin copiar
el arranque del host: instala la extensión en una plataforma de verdad (PostgreSQL, esquema, ciclo de vida, permisos,
eventos y jobs), abre sus páginas por su metadato, rellena campos con la misma validación que la web, ejecuta acciones y
comprueba lo guardado. Es el punto 5.3 del repaso del sistema base (13/11/2026).

Se publica como el paquete NuGet `DotFoundry.Testing`, con la misma versión que el SDK (`DotFoundry.Sdk`). Depende de
los paquetes de la plataforma (`DotFoundry.Runtime`, `DotFoundry.Data`, `DotFoundry.Metadata`, `DotFoundry.ControlPlane`,
`DotFoundry.Security`), que solo llegan al proyecto de pruebas: la extensión sigue referenciando solo
`DotFoundry.Sdk`. El núcleo no depende de un marco de pruebas; los adaptadores de xUnit v3 (`IAsyncLifetime` del
entorno, `Assert.Skip` sin base de datos) van en el mismo paquete.

## Empezar

La plantilla crea el proyecto de pruebas junto a la extensión (`dotnet dotfoundry new`, que lo pregunta, o
`dotnet new dotfoundry-extension -n Acme.Sales`; con `--tests false` no lo crea). A mano, es un proyecto de xUnit v3 que referencia `DotFoundry.Testing` y la extensión:

```xml
<PackageReference Include="DotFoundry.Testing" Version="0.6.0" />
<PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.10.1" />
<PackageReference Include="xunit.v3" Version="4.0.4" />
<PackageReference Include="xunit.runner.visualstudio" Version="4.0.2" />
<ProjectReference Include="..\Acme.Sales.csproj" />
```

Con el SDK de .NET 10, `dotnet test` necesita la plataforma de pruebas nueva en `global.json`
(`{ "test": { "runner": "Microsoft.Testing.Platform" } }`, que la plantilla ya trae) y se ejecuta con
`dotnet test --project Acme.Sales.Tests`.

Las pruebas con base de datos necesitan la variable `DOTFOUNDRY_TEST_PG` con una conexión a PostgreSQL que pueda crear bases
de datos (`Host=localhost;Username=postgres;Password=postgres`). Sin ella esas pruebas **se saltan** con `DF0300` y el
resto (modelo y paquete) se ejecuta igual. No hay otra forma de proveer la base (13/11/2026): ni contenedores
ni base en memoria.

## Sin base de datos: modelo y paquete

```csharp
var model = DotFoundryAssert.CompilesWithoutErrors(typeof(Item).Assembly);          // DF0301 con los errores DF
DotFoundryAssert.PackageIsValid(DotFoundryPackages.Built("acme.sales"));                 // la validación de «Extensions»
```

- `CompilesWithoutErrors(extensión, dependencias…)` compila el modelo como la plataforma (`MetadataCompiler`) y devuelve
  el `MetadataModel` para seguir comprobando lo que declara (tablas, páginas, permisos, jobs, Role Centers).
- `PackageIsValid(ruta | bytes, instaladas…)` pasa el `.nupkg` por `ExtensionValidator`, igual que al subirlo: formato,
  id del paquete, ensamblados y modelo junto a la plataforma y a las extensiones de las que depende.
- `DotFoundryPackages.Built(id)` busca el `.nupkg` más reciente del id en una carpeta `bin/<configuración>` por encima de la
  de las pruebas. La extensión de la plantilla lleva `GeneratePackageOnBuild` (salvo durante `dotnet pack`), así que
  basta con compilar.

## El entorno de pruebas

Una clase derivada de `DotFoundryTestEnvironment` declara qué se instala; xUnit la crea una vez por clase de pruebas
(`IClassFixture<T>`) y la borra al terminar:

```csharp
public sealed class SalesEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options) => options
        .AddExtension<Customer>()                 // las dependencias primero, en orden
        .AddExtension<SalesOrder>()
        .AddCompany("Main")                       // la primera es la de las sesiones; sin ninguna, «Main»
        .AddCompany("Second")
        .UseClock(new FakeTimeProvider(start))    // TimeProvider de la plataforma y de las extensiones
        .ReplaceService<IShippingRates, FixedRates>();   // un servicio de IExtensionStartup sustituido
}

public class SalesOrderTests(SalesEnvironment env) : IClassFixture<SalesEnvironment> { … }
```

Al iniciarse, el entorno comprueba las dependencias (`DF0302`) y el modelo (`DF0301`) antes de tocar la base, crea una
base `dotfoundry_test_<guid>` en el servidor de `DOTFOUNDRY_TEST_PG` como plano de control, arranca la plataforma con los mismos
servicios que el host (`AddDotFoundryTestPlatform`), crea el entorno por defecto con sus empresas y ejecuta el ciclo de vida
(`Install`/`Upgrade`, por entorno y por empresa) y la sincronización de los conjuntos de permisos. Al terminar borra
todas las bases que creó.

Otras opciones: `UseConnectionString` (en vez de la variable), `ReplaceService<TService>(instancia)` y
`ConfigurePlatform(services => …)` para sustituir un servicio de la plataforma. Lo que el entorno expone: `Model`,
`Runtime`, `Services`, `Clock`, `DefaultCompany`, `DatabaseName`, `Jobs`, `IsAvailable` y `SkipIfUnavailable()`.

Cada clase de pruebas tiene su propia base, así que las clases corren en paralelo sin pisarse. Dentro de una clase las
pruebas comparten los datos: usa claves distintas en cada prueba o llama a `ResetAsync()`, que vacía las tablas de las
extensiones instaladas y vuelve a ejecutar su instalación (los datos de partida vuelven a estar).

## Sesiones: quién actúa y en qué empresa

```csharp
await using var admin = env.Admin;                                         // usuario ADMIN, sin límites
await using var clerk = env.Session("CLERK", permissionSets: "SALES-CLERK");   // solo lo que da ese conjunto
await using var other = env.Session(company: "Second");
```

Una sesión es un usuario (`TestUser`: su código es el de `%me` y `[UserCode]`, y su id es estable por código) con sus
permisos efectivos, en una empresa. Sin conjuntos, o con `SUPER`, puede todo; con conjuntos, `IPermissions` y las
acciones (`[PageAction(Permission = …)]`) se comprueban como en la web. Un conjunto desconocido falla al crear la sesión.

Datos sin páginas, siempre en un `UnitOfWorkScope` como una acción y con el código de extensión en su
`ExtensionExecution` (sus servicios y su usuario):

| Método | Qué hace |
| --- | --- |
| `InsertAsync(fila)` / `InsertAsync(filas)` | Inserta por `TableService` (ganchos, reglas de campo, series, permisos) y devuelve la fila guardada |
| `ListAsync<T>(condición)`, `FindAsync<T>(condición)`, `GetAsync<T>(systemId)` | Lee sin rastrear, con los permisos y la empresa de la sesión; `GetAsync` falla con `DF0309` |
| `RunAsync(data => …)` | Un trozo de código con `IDataContext`, como el de una extensión, que se confirma al terminar |
| `PublishAsync(evento)` | Publica un evento de integración (`IIntegrationEvent`) y espera a sus suscriptores |
| `RunJobAsync<TJob>(parámetros)` | Ejecuta un job como lo haría Hangfire, en la empresa de la sesión si el job es por empresa |

Los jobs que el código encola o programa con `IJobScheduler` no van a Hangfire: quedan en `env.Jobs.Scheduled`
(`ScheduledJob`: tipo, parámetros, empresa, retraso) para comprobarlos y, si se quiere, ejecutarlos con `RunJobAsync`.
`IJobQueue` sí escribe las entradas de verdad en la [cola de trabajos](job-queue.md) del entorno de prueba (no hay
despachador: se leen con `Data` y el job se ejecuta con `RunJobAsync`).

El [registro de cambios](sdk/change-log.md) se captura como en la plataforma, pero sin el servicio de
fondo que lo escribe: antes de comprobarlo, `IChangeLog.FlushAsync()` (o se lee con `HistoryAsync` después de llamarlo).

## Páginas

Las páginas se abren por su tipo, como en la web, y se usan por su metadato (`TestPage<TPage>`). No hace falta la
interfaz: la ficha es la misma `CardSession` de `DotFoundry.Runtime` que usa `CardView` (13/11/2026), así que el
guardado se comporta igual.

### Ficha

```csharp
var card = await session.OpenNewAsync<SalesOrderCard>();
await card.SetAsync((SalesOrder o) => o.No, "SO-1");          // clave completa: la fila se inserta, como en la web
await card.SetAsync((SalesOrder o) => o.CustomerNo, "C001");   // se valida al «salir del campo» y queda pendiente
Assert.True(card.IsDirty);
await Assert.ThrowsAsync<FieldValidationException>(() => card.SetAsync((SalesOrder o) => o.Discount, 120m));
await card.CloseAsync();                                       // escribe lo pendiente, como salir de la página
```

- `OpenCardAsync<TPage>(fila | systemId)` abre una fila; `OpenNewAsync<TPage>(valores)` una ficha nueva con valores
  iniciales (como los que hereda desde una subpágina).
- `SetAsync(campo, valor)` (por expresión o por nombre, también `"Extensión.Propiedad"` para un campo de extensión de
  tabla) hace lo que hace el editor de la web: comprueba que el campo está en la página y se ve (`DF0304`), que se puede
  editar (`DF0305`) y que la sesión puede guardar (`DF0307`); valida con `EventDispatcher.ValidateAsync` (propiedades
  de campo, reglas de validación de la tabla y de la página, suscriptores) y, si se rechaza, el error queda en `FieldErrors` y se lanza. Una fila nueva se
  inserta al completar su clave salvo con `DelayedInsert`, que espera a `CloseAsync`.
- `Get(campo)`, `Record`/`RecordAs<T>()`, `IsNew`, `IsDirty`, `Error`, `FieldErrors`, `IsReadOnly` (el `Editable` de la
  página para la fila) y `Field(campo)` (`TestField`: metadato, `IsVisible`, `IsEditable` según las reglas sobre la fila
  guardada).
- `CloseAsync()` escribe lo pendiente y lanza el error si no se pudo; `ReloadAsync()` escribe y vuelve a leer;
  `DeleteAsync()` borra la fila.
- `PartAsync<TPart>()` abre una subpágina enlazada (escribe antes la cabecera, como al pasar a las líneas) con el filtro
  fijo de su enlace.

### Lista

```csharp
var list = await session.OpenListAsync<CustomerList>("Blocked=No", "Name=A*");   // filtros con la sintaxis de filtros
Assert.All(list.RowsAs<Customer>(), c => Assert.False(c.Blocked));
await list.Select((Customer c) => c.No == "C001").InvokeAsync("Block");
```

`Rows`/`RowsAs<T>()` son las filas con los filtros de la página (`SourceTableView`, enlace) y los de la prueba
(`FilterAsync`, hasta `MaxRows` = 1000, con las variables de página calculadas); `Select(condición)`, `SelectAll()`
(todas las que cumplen los filtros, también las no leídas) y `ClearSelection()` marcan la selección de las acciones.

### Acciones

`InvokeAsync(nombre, opciones, archivo)` ejecuta una acción como el botón: tiene que existir y estar visible y habilitada
para la fila o la selección (`DF0306`) y la sesión tiene que poder ejecutarla (`DF0307`). En la ficha se escribe antes
lo pendiente (una fila nueva con `DelayedInsert` y la clave completa se inserta) y después se relee la fila; en la lista se relee. Si la acción pide opciones (su diálogo), se rellenan con
`options: o => ((RejectOptions)o).Reason = "…"`; sin ellas falla con `DF0308`. `ActionAsync(nombre)` devuelve sin
ejecutarla cómo la pintaría la barra (`TestAction`: `IsAllowed`, `IsVisible`, `IsEnabled`).

El resultado (`TestActionResult`) tiene lo que dejó la acción: `Messages`, `Dialogs` (`Show`), `Opens` (las páginas que
pidió abrir), `Download` y `Link`. `OpenAsync<TPage>()` abre la página que pidió la acción como lo haría la interfaz (la
ficha de una fila, una ficha nueva con sus valores o una lista con sus filtros).

`InvokeFailingAsync(nombre, opciones, archivo)` ejecuta una acción que debe fallar y devuelve sus errores (`UserError`:
mensaje, registro, campo y acciones); si recoge errores, todos. La página se relee, como después de cualquier ejecución, y
si la acción funciona la prueba falla con `DF0562` ([Errores y trabajo protegido](sdk/protected-work-errors.md)):

```csharp
var errors = await journal.InvokeFailingAsync("Post");
Assert.Equal(["ProjectCode", "Hours"], errors.Select(e => e.Field));
```

### Triggers de página y preguntas

Abrir una página ejecuta su `IOnOpenPage` (en una lista, sus filtros ocultos se quedan fijos y los de por defecto valen si la
prueba no da otros); `OpenNewAsync` ejecuta `IOnNewRecord`. `card.AssistEditAsync(campo)` pulsa el «…» del campo y valida
lo que deje el método; `LeaveAsync()` sale como con *Back* y devuelve lo que diga `IOnQueryClosePage`.

Las preguntas del código (`ConfirmAsync`, `StrMenuAsync`) toman las respuestas de `session.Answer(...)` en orden: `true` o
`false`; para un menú, la posición, el texto de la opción, un valor del enumerado o `null` (cancelar). `session.Asked`
tiene las preguntas hechas. Sin respuestas la sesión no tiene usuario delante y preguntar falla con `DF0204`, como en la
API ([diálogos y triggers](dialogs-triggers.md)).

```csharp
session.Answer(false);
await card.InvokeAsync("MarkWon");             // la acción pregunta y, con «No», no hace nada
Assert.Contains("Mark it as won anyway?", session.Asked.Single());
```

Una búsqueda (`LookupAsync`, `LookupManyAsync`) toma la fila que elige el usuario, una `List` de filas (un array contaría
como una respuesta por fila) o `null` (cancelar); la acción las recibe leídas de nuevo en su propia unidad de trabajo. Una
ficha modal (`RunModalAsync`) toma `true` (*OK*) o `false` (*Cancel*); el kit de pruebas no edita la ficha entre medias.
`Asked` apunta «Select {tabla}» en una búsqueda y el caption de la página en una ficha modal.

```csharp
session.Answer(sourceProject);
var result = await card.InvokeAsync(nameof(ProjectCard.CopyTasks));
Assert.Equal("2 tasks copied from Source.", result.Messages.Single());
```

Una búsqueda sobre una tabla temporal (`LookupAsync(temporal)`) toma las mismas respuestas: la propia fila temporal, una
`List` de ellas o `null`; la acción recibe de vuelta sus propias instancias. Una ventana de progreso (`OpenProgress`) queda en
`session.Progress` con su título, total, último paso y texto, pero solo cuando la sesión tiene un usuario delante
(`session.Answer()` sin respuestas basta): sin él, como en un trabajo, no se muestra nada. El final de la acción la cierra.
Ver [Tablas temporales](sdk/temporary-tables.md) y [Ventanas de progreso](sdk/progress-windows.md).

```csharp
session.Answer();
await list.InvokeAsync("PostAll");
var window = Assert.Single(session.Progress);
Assert.Equal(("Posting sales", 2, 2), (window.Title, window.Total, window.Current));
```

### Notificaciones

Los avisos de página que se muestran durante la sesión están en `session.Notifications`, en orden: un aviso con el mismo
id sustituye al anterior y `Recall` lo quita; `ClearNotifications()` vacía la lista.
`session.RunNotificationActionAsync(aviso, texto)` pulsa un botón que ejecuta un manejador, en su propia unidad de
trabajo como en la interfaz; un texto que el aviso no tiene, o un botón que abre un registro o una página, falla con
`DF0306`. `session.InboxAsync(códigoUsuario)` devuelve la bandeja de un usuario, de la más nueva a la más antigua, como
`TestInboxMessage` (número, mensaje, detalle, empresa, registro, página, remitente y si está leída). El entorno de pruebas
no tiene directorio de usuarios salvo que la prueba añada uno con `ConfigurePlatform`, así que acepta cualquier código de
usuario. Ver [Notificaciones](sdk/notifications.md).

```csharp
await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 15);
var notice = Assert.Single(session.Notifications);
await session.RunNotificationActionAsync(notice, "Raise the budget");
Assert.Equal(25, (await session.FindAsync<Project>(p => p.Code == "NT-BUD"))!.BudgetHours);
```

## Telemetría

`env.Telemetry` guarda todos los eventos de telemetría enviados durante la prueba, del más antiguo al más nuevo: los
propios de la extensión (`ITelemetry<T>`) y las señales `DFT` de la plataforma (una acción lenta, un error inesperado, un
trabajo fallido...), cada uno como un `TestTelemetryEvent` con su id, mensaje, gravedad, la extensión a la que se atribuye
y sus dimensiones. `WithId(id)` los filtra y `Clear()` los olvida. No se envía nada a ningún publicador. Ver
[Telemetría](telemetry.md).

```csharp
await card.InvokeAsync(nameof(SalesOrderCard.Post));
Assert.Equal("12", Assert.Single(env.Telemetry.WithId("SALES-0001")).Dimensions["lines"]);
```

## Lo que no simula

- Las confirmaciones de las acciones (`Confirm`) se dan por aceptadas.
- La edición en la lista («Edit list») y las líneas nuevas de una lista con `DelayedInsert` no tienen equivalente: se
  prueban con la ficha, con `InsertAsync` o con el recorrido de Playwright.
- La extensión se carga en el contexto de ensamblados de la prueba, no en un `AssemblyLoadContext` recolectable como al
  instalar un paquete; la validación del paquete (`PackageIsValid`) sí lo hace como la plataforma.
- Lo que solo existe en la interfaz (disposición visual, controles de Blueprint) se prueba con los recorridos de
  Playwright ([desarrollo](development.md#recorridos-en-el-navegador)).

## Errores

Los errores del kit llevan los códigos `DF0300`–`DF0309` (`DotFoundryTestException.Code`); la tabla está en
[errors.md](errors.md#kit-de-pruebas-df0300df0309). `InvokeFailingAsync` sobre una acción que funciona es `DF0562`
([errors.md](errors.md#errores-recogidos-df0560df0569)).

## Ejemplos en el repositorio

- `templates/DotFoundry.Extension/Acme.Template.Tests`: lo que crea la plantilla (modelo, paquete, ficha, lista y un
  campo calculado).
- `tests/DotFoundry.Tests/TestingKitTests.cs`: el kit sobre Acme y Fabrikam (ciclo de vida por empresa, suscriptores de
  otra extensión, servicios sustituidos, permisos, jobs y eventos) y sobre una extensión compilada en la prueba
  (`Visible`/`Editable` por fila, `DelayedInsert`, acciones con opciones, `ResetAsync`).
