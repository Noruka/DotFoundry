# Cambios incompatibles entre versiones

[English](../../sdk/breaking-changes.md) · **Español**

Otras extensiones se construyen sobre la tuya: añaden campos a sus tablas y cosas a sus páginas, se suscriben a sus
eventos y llaman a sus clases públicas, y los clientes de la API leen y escriben sus páginas API. Una versión nueva que
quita o cambia algo que usan los rompe: una extensión que depende de ella ya no se puede instalar con ella, y un cliente
recibe errores. `dotnet dotfoundry check` compara cada compilación con la última versión publicada y lista lo que se
rompería, antes de publicar el paquete; la plataforma lo vuelve a comprobar al actualizar una versión instalada.

## Comprobar contra la versión anterior

```bash
dotnet dotfoundry check                                   # compara con la última versión en nuget.org
dotnet dotfoundry check --source https://pkgs.example.com/v3/index.json
dotnet dotfoundry check --baseline 1.4.0                  # una versión del origen
dotnet dotfoundry check --baseline ../packages/contoso.sales.1.4.0.nupkg
dotnet dotfoundry check --no-baseline                     # solo el modelo y las API
```

Tras compilar el proyecto y el modelo ([Comprobar sin instalar](create-extension.md#comprobar-sin-instalar)), la
comprobación busca la versión anterior de la extensión: la versión estable más alta del origen que no sea mayor que la que
se compila (una prerrelease como `1.5.0-beta` nunca es la base). Descarga ese paquete, compila su modelo con las mismas
dependencias y compara los dos:

| Opción | Qué hace |
| --- | --- |
| `--source <url o carpeta>` | Dónde están las versiones publicadas: un origen NuGet v3 o una carpeta de archivos `.nupkg` (`DF0345` si no es ninguna de las dos). Por defecto: nuget.org |
| `--baseline <versión>` | Compara con esa versión del origen en lugar de con la más alta |
| `--baseline <archivo.nupkg>` | Compara con ese paquete, venga de donde venga (para un origen que pide credenciales, descarga antes el paquete) |
| `--no-baseline` | No compara con nada |

```text
Contoso.Sales.dll: the model compiles without errors (12 tables, 20 pages).
error DF0593 (Contoso.Sales.CustomerCard/Shipping): Page 'CustomerCard' no longer has the element 'Shipping': page extensions in other extensions may place things next to it or change it. Keep it, or give what replaces it that name with .Name("Shipping").
error DF0596: 1 change(s) above break extensions or clients that use version 1.4.0: raise the version to 2.0.0 so they know, or keep what they use.
Contoso.Sales.dll: compared with contoso.sales 1.4.0: 1 breaking change(s).
```

La comprobación acaba con código de salida 1 cuando hay errores. Cuando el origen no tiene ninguna versión hasta la que se
compila (la primera versión de la extensión), no hay nada con lo que comparar y lo dice. Cuando el origen no se puede leer,
o la versión anterior ya no compila con esta versión de la plataforma, escribe el aviso `DF0597` y no compara nada; con
`--baseline` es un error, porque la comparación se pidió.

## Qué rompe

La comparación mira los objetos propios de la extensión; lo que añade a tablas y páginas de otras extensiones se comprueba
contra esas extensiones cuando cambian.

| Cambio | Código | Con una versión mayor nueva |
| --- | --- | --- |
| Desaparece una tabla o un campo almacenado (también al renombrar su clase o propiedad si no declara nombre con `[Table]`/`[Field]`), cambia su tipo (salvo un entero que crece: `short` → `int` → `long`), se acorta, deja de admitir ningún valor, pasa a ser obligatorio o deja de estar almacenado; cambia la clave primaria o `DataPerCompany`; una tabla o campo pasa a `[Obsoleted(Removed)]` sin haber estado `[Obsoleted(Pending)]` en una versión publicada | `DF0590` | Sigue siendo un error |
| Desaparece un valor de un enumerado propio de la extensión sin haber estado `[Obsoleted]`, o cambia su ordinal (siempre es un error: las filas guardadas mostrarían otro valor) | `DF0591` | Aviso |
| Desaparece un evento de integración (`IIntegrationEvent`), o una de sus propiedades desaparece o cambia de tipo | `DF0592` | Aviso |
| Desaparece una página, o uno de sus elementos con nombre (grupo, parte, fila, pestaña), los campos de sus grupos, sus columnas o sus acciones: son los anclajes que usan las extensiones de página | `DF0593` | Aviso |
| Desaparece una página API (por ruta y conjunto de entidades), o una de sus propiedades o acciones; una propiedad cambia de tipo o pasa a ser de solo lectura; se desactiva insertar, modificar o borrar | `DF0594` | Aviso |
| Desaparece o cambia de firma un tipo o miembro público (también uno protegido, si del tipo se puede derivar) | `DF0595` | Aviso |

Añadir no rompe nada: tablas, campos, valores, páginas, elementos, acciones, propiedades, tipos y miembros nuevos, campos
más largos, un entero que crece, un campo que deja de ser obligatorio. Añadir un parámetro a un método público, aunque sea
opcional, cambia su firma: añade una sobrecarga en su lugar.

## Versiones

Las extensiones siguen el versionado semántico. Un cambio que rompe lo que usan otras extensiones o clientes necesita una
versión mayor nueva (`1.4.0` → `2.0.0`), o una menor nueva antes de la 1.0 (`0.3.2` → `0.4.0`): así sabe quien construye
sobre ella o la instala que algo de lo que usa puede no estar ([Dependencias y versiones](create-extension.md#dependencias-y-versiones)).
Con ella, `DF0591`–`DF0595` son avisos; sin ella, son errores y `DF0596` dice qué versión usar.

`DF0590` es un error con cualquier versión: una versión mayor nueva anuncia el cambio, pero no mueve los datos. Los datos
pasan por el camino de obsolescencia de abajo.

## Quitar una tabla o un campo

```csharp
// Versión 1.5.0: sigue existiendo, la interfaz lo oculta y un paso de actualización mueve sus datos.
[Obsoleted(ObsoleteState.Pending)] public string Fax { get; set; } = "";

// Versión 1.6.0, o posterior: su columna se borra al instalar.
[Obsoleted(ObsoleteState.Removed)] public string Fax { get; set; } = "";

// Una versión posterior: la declaración ya se puede quitar.
```

`Pending` en una versión publicada da a las extensiones que usan el campo una versión para dejar de hacerlo; `check`
rechaza pasar directamente a `Removed` (`DF0590`). Renombrar una clase o una propiedad sin nombre declarado cambia el
nombre físico, así que también es quitarla: declara el nombre antiguo con `[Table("…")]`/`[Field("…")]` en su lugar
([Nombres físicos](../data.md#nombres-físicos)).

## Al actualizar una versión instalada

Al validar un paquete que actualiza una extensión instalada ([Instalar y actualizar](install-upgrade.md#instalar-un-paquete)),
las extensiones instaladas que dependen de ella se recargan contra la versión nueva y el modelo se compila con todas. Lo
que usan tiene que seguir ahí: lo que llama su código (`DF0122`), los anclajes de sus extensiones de página, los campos de
sus extensiones de tabla. Cada error nombra la dependiente que se rompe y deja el paquete *Invalid*:

```text
ERR The installed extension 'contoso.fleet' depends on it and would break: DF0051 'CustomerCardFleet' places 'FleetSize' next to 'Shipping', which CustomerCard does not show.
```

El informe también lista, como `WARN`, lo que la actualización cambia respecto a la versión instalada que podría romper
extensiones o clientes que no están instalados en ese entorno (`DF0590`–`DF0596`). No detienen la instalación: `check` los
da como errores antes de publicar el paquete.

## En integración continua

La plantilla de extensión trae `.github/workflows/check.yml`: en cada push y pull request instala el `DotFoundry.Tool` de la
versión de la plantilla, ejecuta `dotnet dotfoundry check -c Release` contra nuget.org y las pruebas contra un servicio de
PostgreSQL. Para un origen privado, añade `--source <origen>` a la comprobación.
