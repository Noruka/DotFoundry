# Depurar extensiones

[English](../debugging.md) · **Español**

Lo que necesita un desarrollador para depurar una extensión contra lo que se ejecuta en un entorno (08/12/2026):
símbolos en cada ensamblado, un **feed de símbolos** por entorno que sirve exactamente los paquetes instalados allí, y
**sesiones de depuración** que graban lo que hace el código de las extensiones en las ejecuciones elegidas y lo
reproducen en VS Code o, en un sandbox, lo detienen en vivo en los puntos de interrupción de un VS Code adjunto.

La plataforma nunca engancha un depurador de .NET a un entorno en marcha: un punto de interrupción pararía todos los
hilos del proceso, que atiende a todas las organizaciones. La depuración la lleva la plataforma y se limita a una sesión:
solo se graban las ejecuciones a las que apunta una sesión de depuración, y nada se detiene salvo, en un sandbox, las
ejecuciones de una sesión en vivo, cada una en su propio hilo. En una instancia que se ejecuta en la máquina del propio
desarrollador también se puede usar cualquier depurador de .NET (ver [Depurar en tu propia instancia](#depurar-en-tu-propia-instancia)).

## Símbolos en los paquetes

- Un paquete se puede depurar cuando cada uno de sus ensamblados tiene un **PDB portable**, incrustado en el ensamblado
  o como `.pdb` junto a él en `lib/<framework>/`. La plantilla fija `<DebugType>embedded</DebugType>`; los paquetes de la
  plataforma hacen lo mismo (`Directory.Build.props`, con Source Link al commit).
- `ExtensionPackageReader` lee los `.pdb` del paquete y solo se queda con los que tienen el id que registra el
  ensamblado (`PackageSymbols.Matches`): un PDB compilado con otras fuentes apuntaría a líneas equivocadas.
  `PackageContents.WithoutSymbols` lista los ensamblados que no tienen ninguno.
- `ExtensionLoadContext` carga cada ensamblado con su PDB separado (`Symbols`), así que las trazas de los errores de una
  extensión llevan fichero y línea. Los PDB incrustados no necesitan nada más.
- La validación añade una línea al informe: `OK  Symbols (PDB) for every assembly` o `WARN No symbols (PDB) for …`
  (`DF0430`). Un paquete sin símbolos sigue siendo válido y se puede instalar.

## El feed de símbolos de un entorno

Un feed NuGet v3 de solo lectura en `/{organización}/{entorno}/_feed/v3/index.json` (`SymbolFeedEndpoints`,
`SymbolFeed`). Sirve:

| Paquete | Versión | De dónde sale |
| --- | --- | --- |
| Cada paquete de extensión instalado en el entorno | La instalada | El `.nupkg` guardado, byte a byte, PDB incluidos; solo su estructura si la extensión oculta su código (abajo) |
| `DotFoundry.Sdk`, `DotFoundry.Testing` | La de la instancia (`PlatformSdkVersion`) | Una redirección a `DotFoundry:SymbolFeed:PlatformPackagesAddress` (el contenedor plano de nuget.org por defecto) |

- Solo se ofrece el contenedor plano (`PackageBaseAddress/3.0.0`): el `index.json` de un paquete lista sus versiones y
  `{id}.{versión}.nupkg` lo descarga. Es todo lo que necesita `dotnet restore`; buscar en el feed no está soportado.
- `/_feed/manifest.json` lista los mismos paquetes con su tipo, si tienen símbolos y si muestran su código, más la versión de la instancia y la
  dirección del feed. Lo lee `dotnet dotfoundry symbols`.
- Cada petición necesita un **cliente de API M2M**: su token (`Authorization: Bearer`) o, como NuGet solo envía usuario
  y contraseña, HTTP Basic con su id de cliente y su secreto (`SecurityDefaults.ClientBasicScheme`, que solo acepta el
  feed). Las restricciones de entorno del cliente se aplican igual que en la API. Sin credenciales el feed responde 401
  pidiendo `Basic`.
- El cliente además debe poder abrir la página **Symbol packages** en ese entorno (un permiso de página en algún conjunto
  de permisos de sus roles); si no, 403 con `DF0431`. Los clientes con el rol Administrator pueden.
- Las peticiones cuentan para el límite de la API del cliente (`DotFoundry:Api:RequestsPerMinute`).

### Ocultar el código de una extensión

Una extensión sobre la que se puede construir pero cuyo código no se debe poder leer lo declara en su `App.cs`:

```csharp
[assembly: Extension("contoso.pricing", ShowMyCode = false)]
```

`ShowMyCode` vale `true` por defecto: el feed sirve el paquete tal como se instaló. Con `false` (19/12/2026):

- El feed sirve un **paquete de referencia** (`ReferencePackage`) que se genera a partir del instalado al descargarlo:
  cada ensamblado conserva sus tipos, miembros, firmas, atributos y recursos, el cuerpo de cada método pasa a ser
  `throw null`, no lleva PDB (ni incrustado ni al lado, así que tampoco fuentes incrustadas) y se marca con
  `[ReferenceAssembly]`, así que el runtime se niega a ejecutarlo. Se quitan los `.pdb`, `.cs`, `src/` y la firma del
  paquete. Un proyecto que depende de la extensión restaura y compila contra él como siempre.
- Los ensamblados reales nunca salen del servidor: el entorno sigue ejecutando el paquete instalado.
- La página, el manifiesto y `dotnet dotfoundry symbols` lo muestran como *código oculto* y sin símbolos.
- La extensión **no se instrumenta** para las sesiones de depuración, ni siquiera en un sandbox: una sesión mostraría
  sus líneas y valores locales. Sus propios desarrolladores la depuran desde una compilación con `ShowMyCode = true` o
  desde su propio entorno.
- Es una propiedad de la versión de la extensión: una versión posterior puede cambiarla.

### Página Symbol packages

*Symbol packages* (Ctrl+K, Administración) lista lo que sirve el feed: paquete, versión, tipo (Extension o Platform),
nombre, si tiene símbolos y si muestra su código. *Feed address* muestra la dirección del feed del entorno (con la dirección pública de la
instancia cuando `DotFoundry:PublicUrl` está configurada) y la orden para conectar un proyecto.

### Configuración

| Ajuste | Por defecto | Qué hace |
| --- | --- | --- |
| `DotFoundry:SymbolFeed:Enabled` | `true` | `false`: el feed responde 404 en todos los entornos |
| `DotFoundry:SymbolFeed:PlatformPackagesAddress` | `https://api.nuget.org/v3-flatcontainer/` | Contenedor plano del que se descargan los paquetes de la plataforma |

## Conectar un proyecto: `dotnet dotfoundry symbols`

```bash
export DOTFOUNDRY_CLIENT_ID=<id de cliente>
export DOTFOUNDRY_CLIENT_SECRET=<secreto>
dotnet dotfoundry symbols https://erp.example.com/contoso/production
dotnet restore
```

La orden (`tools/DotFoundry.Cli/SymbolsCommand.cs`):

1. Lee el manifiesto del entorno con las credenciales del cliente y muestra cada paquete con su versión y si tiene
   símbolos.
2. Añade el origen `dotfoundry-<organización>-<entorno>` (`--source-name` lo cambia) al `nuget.config` del proyecto
   (`--project`, la carpeta actual por defecto), creando el fichero con nuget.org si no existe y sustituyendo el origen si
   ya estaba. Las credenciales son el id de cliente y `%DOTFOUNDRY_CLIENT_SECRET%`: NuGet lee el secreto de la
   variable, nunca se escribe en el fichero.
3. Avisa cuando un fichero del proyecto referencia una versión de `DotFoundry.Sdk` distinta de la del entorno.

Después el proyecto puede referenciar cualquier extensión instalada (`<PackageReference Include="contoso.sales" Version="1.4.0" />`)
y restaurar la versión y los símbolos exactos que se ejecutan en el entorno. Los errores son `DF0349`.

## Sesiones de depuración

Una sesión de depuración graba, para las ejecuciones a las que apunta, cada línea de código de extensión que ejecutan con
los valores a su alcance, las excepciones lanzadas en código de extensión o a través de él y, si se pide, el SQL que
envían. Al cerrarse la sesión, la grabación se guarda como una **instantánea** cifrada que su propietario descarga y
reproduce en VS Code.

### Paquetes instrumentados

- Cuando un entorno está instrumentado, `ExtensionLoadContext` reescribe cada ensamblado del paquete con Mono.Cecil
  (`PackageInstrumenter`) antes de cargarlo: delante de cada punto de secuencia del PDB inserta
  `if (DebugProbe.Armed) DebugProbe.Hit(method, point, values)`, donde los valores son `this`, los parámetros y las
  variables locales a su alcance en esa línea. Los saltos y los manejadores de excepciones se redirigen para que el
  código se comporte como el original. No se capturan punteros, ref structs ni variables fijadas (pinned).
- `DebugProbe.Armed` es un indicador estático, activo solo mientras haya alguna sesión de depuración abierta en el
  proceso; si no, una sonda cuesta la lectura de un campo. El ensamblado instrumentado lleva su propio PDB portable, así
  que las trazas de pila conservan sus líneas.
- Un ensamblado sin símbolos, o uno que el instrumentador no puede reescribir, se carga tal cual y se registra con
  `DF0435`; su código se ejecuta pero no se graba.
- **Un sandbox siempre está instrumentado. Un entorno de producción solo en modo depuración** (*Debug Setup*, *Turn on
  debug mode*), que dura `DebugModeHours` (24 por defecto) y luego se desactiva solo. Activarlo o desactivarlo recarga las
  extensiones del entorno, como una reinstalación; las páginas abiertas piden recargar. Sin modo depuración, un entorno
  de producción rechaza las sesiones de depuración con `DF0434`.

### Qué graba una sesión

Cada sesión tiene un **objetivo**, que se elige con la acción que la abre:

| Objetivo | Se abre desde | Graba |
| --- | --- | --- |
| Próxima sesión | *Debug sessions*, *Debug my next session*; *Active sessions*, *Debug this user's next session* | La próxima pestaña del navegador que abra el usuario en el entorno |
| Sesión abierta | *Active sessions*, *Debug this session* | Una pestaña ya abierta, a partir de su próxima acción |
| Próximas peticiones de API | *Debug next API requests* | Las próximas N peticiones de un cliente de API (o del usuario) |
| Peticiones con la cabecera | *Debug requests with a header* | Solo las peticiones que llevan la cabecera `DotFoundry-Debug` de la sesión |
| Próxima ejecución de trabajo | *Debug next job run* | Las próximas N ejecuciones de un trabajo o de un movimiento de la cola de trabajos (por id) |

- Cada acción, petición y ejecución de trabajo lleva su **origen** (`ExecutionOrigin`: pestaña del navegador, petición
  de API o ejecución de trabajo, con su usuario y cliente), que `SessionRegistry` lista mientras dura. Cuando empieza a
  ejecutarse código de extensión (`ExtensionExecution`) y hay una sesión armada, `DebugSessions.Match` decide si ese
  origen pertenece a una sesión abierta; las ejecuciones anidadas heredan la decisión. Un registro guardado o borrado
  desde una página o la API y un campo validado sin acceso a datos ejecutan código de tabla fuera de una ejecución;
  `DebugWatch` los asocia igual, así que sus triggers de tabla y reglas de validación también se graban como una ejecución.
- Un movimiento de la cola de trabajos encolado por una ejecución grabada conserva la sesión
  (`job_queue_entry.debug_session_id`), así que su ejecución también se graba mientras la sesión siga abierta.
- La cabecera `DotFoundry-Debug` es un token aleatorio que solo ve el propietario de la sesión. Una petición solo se
  asocia cuando el token es correcto y quien llama es el propietario o el cliente indicado en la sesión; si no, se ignora
  y se registra con `DF0437`.
- Los puntos de captura (`File.cs:42`, separados por comas) limitan la grabación a esas líneas; vacío graba todas.
- Una sesión se cierra cuando la cierra su propietario, cuando ha grabado lo que se le pidió (sus peticiones o
  ejecuciones, o se cerró la pestaña que seguía), o pasados `MaxSessionMinutes`. Una sesión que quedó abierta al parar el
  proceso se marca como *Lost* la próxima vez que se abren sesiones.
- Una pestaña que se está grabando muestra un aviso (*This session is being debugged*).

### Valores

`DebugValueWriter` escribe cada valor como texto con su tipo y expande los objetos hasta `ValueDepth` niveles y
`ValueItems` elementos: solo se expanden los tipos de la extensión, las filas de tabla, los tipos generados por el
compilador (clausuras, estado de async) y las colecciones; los demás tipos se escriben con su `ToString`. Los campos
marcados con `[Secret]` y los miembros cuyo nombre parece una contraseña, un secreto o un token se escriben como `***`.
Con *Record Table Values* desactivado en *Debug Setup*, las filas de tabla solo muestran su tipo y su clave. Los comandos
SQL se graban cuando la sesión lo pide, siempre con los valores de los parámetros ocultos. Las filas de una tabla que
quien abrió la sesión no puede leer también muestran solo su tipo y su clave, aunque el usuario depurado sí pueda leerlas:
depurar a otra persona nunca enseña más datos de los que vería quien depura (un superusuario lo ve todo).

### Instantáneas

- Al cerrarse la sesión, `DebugSessions` escribe el `.dfsnap`, lo cifra con Data Protection (propósito
  `DotFoundry.Debugging.Snapshot.v1`) y lo guarda en `debug_snapshot` en la base de datos del entorno.
- Solo el usuario que abrió la sesión puede descargarla (*Download snapshot*); si no, `DF0436`. Las instantáneas se
  borran pasados `SnapshotRetentionDays` (7) con el trabajo recurrente `dotfoundry:debug-snapshots`; la fila de la sesión
  se queda.
- Una grabación deja de añadir líneas al llegar a `MaxEvents` eventos o `MaxSnapshotBytes` y se marca como cortada; las
  excepciones y el final de cada ejecución se siguen grabando.

### Quién puede depurar

- Abrir una sesión para la propia próxima pestaña, las propias peticiones de API o las peticiones con cabecera requiere
  permiso para abrir la página *Debug sessions*; depurar pestañas de otros usuarios, clientes de API o trabajos requiere
  además *Active sessions* y permiso para modificar *Debug Setup*. Si no, `DF0433`.
- Un usuario cuya pestaña empieza a grabarse recibe una notificación, una vez, con quién la graba y hasta cuándo.
- El personal de la plataforma que no es miembro de la organización solo puede depurar sus entornos después de que un
  propietario lo permita en *Debug Setup* (*Allow platform staff for 24 hours*, *Withdraw platform staff*).
- Como mucho hay `MaxSessionsPerEnvironment` sesiones abiertas por entorno (`DF0438`).

### Páginas

*Debug sessions*, *Active sessions* y *Debug Setup* están en Ctrl+K (Administración). *Debug sessions* lista las sesiones
del entorno con su objetivo, estado, ejecuciones, líneas grabadas e instantánea; su ficha muestra la cabecera de
depuración al propietario, y *Attach debugger* lo que necesita un depurador para adjuntarse a una sesión en vivo.
*Active sessions* también [cierra sesiones](environments.md#sesiones-activas).

### Configuración

| Ajuste | Por defecto | Qué hace |
| --- | --- | --- |
| `DotFoundry:Debugging:Enabled` | `true` | `false`: no se puede abrir ninguna sesión y no se instrumenta nada (`DF0432`) |
| `DotFoundry:Debugging:MaxSessionMinutes` | `30` | Lo máximo que una sesión sigue abierta |
| `DotFoundry:Debugging:MaxSessionsPerEnvironment` | `5` | Sesiones abiertas por entorno |
| `DotFoundry:Debugging:DebugModeHours` | `24` | Cuánto dura el modo depuración de un entorno de producción |
| `DotFoundry:Debugging:SnapshotRetentionDays` | `7` | Días que se guarda una instantánea |
| `DotFoundry:Debugging:MaxEvents` | `20000` | Eventos grabados antes de cortar la instantánea |
| `DotFoundry:Debugging:MaxSnapshotBytes` | `67108864` | Tamaño de los eventos antes de cortar la instantánea |
| `DotFoundry:Debugging:ValueDepth` | `3` | Niveles que se expande un objeto |
| `DotFoundry:Debugging:ValueItems` | `64` | Elementos grabados por colección |
| `DotFoundry:Debugging:ValueTextLength` | `4096` | Caracteres grabados por valor |
| `DotFoundry:Debugging:LiveStopsPerEnvironment` | `2` | Ejecuciones detenidas a la vez en un entorno |
| `DotFoundry:Debugging:LiveStopsPerInstance` | `10` | Ejecuciones detenidas a la vez en el proceso |
| `DotFoundry:Debugging:LiveAutoContinueMinutes` | `10` | Minutos tras los que una parada continúa sola |

## El formato de la instantánea (`.dfsnap`)

Un zip con tres entradas:

- `manifest.json`: `format` (1), `platformVersion`, `environment`, `environmentType`, `session` (id, descripción,
  objetivo, propietario, apertura, cierre, estado), `executions`, `events`, `truncated`, `failure` y `assemblies`
  (nombre, versión, extensión, MVID e id del PDB de cada ensamblado que se ejecutó).
- `methods.json`: `methods`, cada uno con `id`, `assembly`, `type`, `name` y sus `points` (índice, documento, línea,
  columna, línea final y columna final).
- `events.jsonl`: un objeto JSON por línea, en orden, cada uno con `seq`, `ms` (desde que se abrió la sesión), `kind` y
  `exec` (el número de ejecución):
  - `start`: `origin` (`ui`, `api`, `job`), `session`, `user`, `entry` (página, `MÉTODO ruta` o trabajo).
  - `hit`: `method`, `point`, `line`, `file`, `depth`, `frames` (tipo, método, archivo y línea de cada marco de la
    extensión, el más interno primero) y `values` (`{"n": nombre, "t": tipo, "v": texto, "c": [hijos]}`).
  - `exception`: `type`, `message`, `frames`.
  - `sql`: `command`, `parameters` (solo los nombres), `duration` en milisegundos.
  - `end`.

## Reproducir una instantánea: `dotnet dotfoundry debug`

- `dotnet dotfoundry debug <archivo.dfsnap>` imprime un resumen: cada ejecución con su origen, las líneas grabadas, las
  excepciones y el SQL. Los errores son `DF0439`.
- `dotnet dotfoundry debug --dap` es un servidor del Debug Adapter Protocol sobre la entrada y la salida estándar
  (`tools/DotFoundry.Cli/Debugging/ReplayAdapter.cs`). Cada ejecución es un hilo y cada línea grabada una parada con su
  pila y sus variables. Continuar va al siguiente punto de interrupción o excepción; paso a paso por encima, hacia dentro
  y hacia fuera siguen la profundidad de llamadas grabada; retroceder un paso y continuar hacia atrás recorren la
  grabación al revés. El SQL aparece en la consola de depuración. Evaluar solo lee variables grabadas (`total`,
  `customer.Name`); no se ejecuta nada.
- Los archivos de código se buscan en la ruta grabada o, si el paquete se compiló en otra máquina, bajo `sourceRoot`
  por el sufijo de ruta más largo que coincida.
- La extensión de VS Code de `tools/vscode-dotfoundry` registra el tipo de depuración `dotfoundry` y arranca el
  adaptador:

```json
{
  "type": "dotfoundry",
  "request": "launch",
  "name": "Replay DotFoundry snapshot",
  "snapshot": "${command:dotfoundry.pickSnapshot}",
  "sourceRoot": "${workspaceFolder}",
  "stopOnEntry": true
}
```

## Depuración en vivo en un sandbox

En un sandbox, una sesión de depuración también puede ser **en vivo**: un depurador adjunto pone puntos de interrupción
y las ejecuciones de la sesión se detienen allí, cada una en su propio hilo, mientras el resto del entorno sigue. Solo
espera el usuario, la petición o la ejecución del trabajo a la que apunta la sesión; los demás usuarios del sandbox no
se ven afectados.

- Abrir una sesión con **Live (sandbox)** marcado (en *Debug my next session*, *Debug next API requests*, *Debug
  requests with a header* o *Debug next job run*) se rechaza fuera de un sandbox con `DF0450`. Una sesión en vivo graba
  todas las líneas (los snappoints no se aplican) y guarda igualmente su instantánea al cerrarse.
- El mensaje al abrirla, y después *Attach debugger*, muestran a su propietario el entorno (`inquilino/entorno`), el id
  de la sesión y su token. El depurador se conecta al WebSocket `/{tenant}/{environment}/_debug/{session}` con el token
  en la cabecera `DotFoundry-Debug` (`LiveDebugEndpoints`); un entorno, sesión o token incorrectos, una sesión que no es
  en vivo o un segundo depurador se rechazan con `DF0452`. Con un contenedor por entorno, la pasarela le reenvía el
  WebSocket.
- `LiveDebugger` decide en cada línea grabada si se detiene: un punto de interrupción (nombre de archivo y línea), un
  paso (por encima: misma profundidad o menor; hacia dentro: la siguiente línea; hacia fuera: menor profundidad), una
  petición de pausa, o una excepción cuando el depurador las pidió. Una ejecución detenida bloquea su hilo en la sonda
  hasta que el depurador continúa o avanza.
- Límites: como mucho `LiveStopsPerEnvironment` ejecuciones detenidas por entorno y `LiveStopsPerInstance` por proceso;
  pasado eso la línea sigue y se registra `DF0451`. Una parada continúa sola tras `LiveAutoContinueMinutes`. Desadjuntar,
  cerrar la sesión o que caduque reanudan todas las ejecuciones detenidas.
- El depurador solo lee: los valores grabados en la parada, sin editar valores, saltar de línea ni evaluar expresiones.
  La pestaña depurada muestra el aviso de siempre.

### Adjuntar VS Code

`dotnet dotfoundry debug --dap` también acepta una petición `attach` (`ReplayAdapter.Live.cs`): se conecta a la sesión,
envía los puntos de interrupción y el filtro de excepciones (*Exceptions in extension code*), muestra cada ejecución en
marcha como un hilo y cada parada con su pila y sus variables. Retroceder y continuar hacia atrás solo existen al
reproducir. El token se lee de `token` o de la variable de entorno `DOTFOUNDRY_DEBUG_TOKEN`. Con `sessionFile`, la dirección, el
entorno, la sesión y el token salen del archivo que escribe `dotnet dotfoundry publish --debug`
(`obj/dotfoundry/debug-session.json`), que es lo que usa F5 en un proyecto creado con `dotnet dotfoundry new` (ver
[Publicar en un sandbox desde el editor](developer-publish.md#f5-en-vs-code)); las demás propiedades lo sustituyen.

```json
{
  "type": "dotfoundry",
  "request": "attach",
  "name": "Attach to DotFoundry sandbox",
  "address": "https://erp.example.com",
  "environment": "tenant/sandbox",
  "session": "00000000-0000-0000-0000-000000000000",
  "sourceRoot": "${workspaceFolder}"
}
```

### Visual Studio y Rider (previsto)

Aún no está implementado. Ambos IDE pueden reutilizar el mismo adaptador, `dotnet dotfoundry debug --dap`, para
reproducir instantáneas y para sesiones en vivo en cualquier sandbox, también remotos:

- **Visual Studio**: un VSIX que registra el adaptador en el Debug Adapter Host de Visual Studio (una entrada de motor
  en un `.pkgdef`) y un perfil de arranque para F5. Visual Studio detiene y reanuda todos los hilos a la vez, así que el
  adaptador necesita un modo en el que continuar reanude todas las ejecuciones detenidas; Visual Studio no tiene
  retroceder ni continuar hacia atrás.
- **Rider**: un plugin con un cliente del Debug Adapter Protocol que replica en el adaptador los puntos de interrupción
  de línea de C# del propio Rider y lanza `publish --debug` antes de adjuntarse.

Mientras tanto, Visual Studio y Rider depuran extensiones en una instancia propia (sección siguiente).

## Depurar en tu propia instancia

Cuando la instancia se ejecuta en la máquina del desarrollador (el host arrancado desde este repositorio, ver
[Desarrollo](development.md)), nadie más usa el proceso, así que Visual Studio, Rider o VS Code con C# Dev Kit pueden
depurarlo como cualquier aplicación ASP.NET Core: puntos de interrupción en el propio proyecto de la extensión,
condiciones, evaluación de expresiones, edición de valores y toda la pila. Un punto de interrupción detiene todo el
host, por eso es solo para una instancia propia y nunca para una compartida.

- `ExtensionLoadContext` carga cada ensamblado de un paquete instalado desde memoria junto con su PDB
  (`LoadFromStream(assembly, symbols)`), así que el depurador obtiene los símbolos sin ningún archivo en disco. El PDB
  de un ensamblado instrumentado se reescribe con él, así que las líneas son las mismas.
- Los puntos de interrupción se enlazan cuando se carga el paquete: al arrancar, y de nuevo cada vez que se instala una
  versión nueva o se recarga el paquete mientras el depurador sigue adjunto.
- El PDB guarda las rutas de los archivos fuente donde se compiló el paquete. Compilado en la misma máquina, el
  depurador abre directamente los archivos del proyecto; un paquete compilado en CI (`ContinuousIntegrationBuild`)
  tiene rutas `/_/` y necesita Source Link o una correspondencia de fuentes en el IDE.
- Un paquete compilado en `Release` está optimizado: con **Just My Code** activado, Visual Studio y Rider lo tratan como
  código externo y sus puntos de interrupción no se enlazan nunca. Compila el paquete en `Debug` para depurar, o
  desactiva Just My Code.

### Visual Studio

1. Abre `DotFoundry.slnx` y añade el proyecto de la extensión a la solución (o ábrelo en una segunda ventana).
2. Arranca `DotFoundry.Host.Web` con **F5** (perfil `https`). Para usar un host que ya está en marcha, usa
   **Debug > Attach to Process** (Ctrl+Alt+P) sobre el proceso `dotnet` que ejecuta `DotFoundry.Host.Web.dll` con el
   tipo de código *Managed (.NET Core, .NET 5+)*; **Reattach to Process** (Shift+Alt+P) lo repite tras un reinicio.
3. Instala el paquete en un sandbox (página *Extensions*, o `dotnet dotfoundry publish`) y pon puntos de interrupción
   en los archivos de la extensión.

### Rider

1. Abre `DotFoundry.slnx` y añade el proyecto de la extensión a la solución (*Add > Existing Project*).
2. Depura la configuración de ejecución `DotFoundry.Host.Web: https`, o usa **Run > Attach to Process** sobre el host en
   marcha.
3. Instala el paquete en un sandbox y pon puntos de interrupción en los archivos de la extensión.

El ciclo de desarrollo es publicar y reasociar: deja el depurador adjunto, ejecuta `dotnet dotfoundry publish` (o
instala el paquete nuevo) tras cada cambio, y los puntos de interrupción se enlazan en la versión nueva al cargarse; tras
reiniciar el host, **Reattach to Process** en Visual Studio o **Run > Reattach to Process** en Rider vuelve a adjuntarse
en un paso.

Puede que algunos depuradores no enlacen los paquetes cargados antes de adjuntarse; arrancar el host desde el depurador,
o reinstalar el paquete después de adjuntarse, funciona siempre.

## Decisiones (08/12/2026)

- Un sandbox siempre está instrumentado; un entorno de producción solo en modo depuración, durante 24 horas.
- Se permiten instantáneas en entornos de producción.
- La reproducción se hace primero en VS Code.
- Grabar SQL es opcional por sesión, con los valores de los parámetros ocultos.
- El personal de la plataforma solo depura los entornos de una organización después de que un propietario lo permita.
- Los paquetes sin símbolos se instalan con un aviso (`DF0430`) y no se graban.
- Una extensión puede ocultar su código (`ShowMyCode = false`, 19/12/2026): el feed sirve su paquete de referencia y
  nunca se graba.
- El feed sirve el SDK y el kit de pruebas.
- Sin evaluación de expresiones: solo se pueden leer los valores grabados.
- Depuración en vivo solo en sandboxes, como mucho 2 ejecuciones detenidas por entorno y 10 por instancia, cada una
  continúa sola tras 10 minutos; el depurador solo lee.
- Las instantáneas se guardan cifradas en la base de datos del entorno (`debug_snapshot`), no en el almacén de archivos;
  los permisos para depurar son los de abrir las páginas *Debug sessions* y *Active sessions* en lugar de tipos de
  permiso nuevos.
- En una instancia propia, cualquier depurador de .NET puede depurar el host (19/12/2026): no se comparte nada, así que
  detener el proceso no perjudica a nadie.
