# Depurar extensiones

[English](../debugging.md) · **Español**

Lo que necesita un desarrollador para depurar una extensión contra lo que se ejecuta en un entorno: símbolos en cada
ensamblado y un **feed de símbolos** por entorno que sirve exactamente los paquetes instalados allí (08/12/2026). El feed
es el primer paso de la depuración por sesión; la plataforma no engancha un depurador a un entorno en marcha.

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
| Cada paquete de extensión instalado en el entorno | La instalada | El `.nupkg` guardado, byte a byte, PDB incluidos |
| `DotFoundry.Sdk`, `DotFoundry.Testing` | La de la instancia (`PlatformSdkVersion`) | Una redirección a `DotFoundry:SymbolFeed:PlatformPackagesAddress` (el contenedor plano de nuget.org por defecto) |

- Solo se ofrece el contenedor plano (`PackageBaseAddress/3.0.0`): el `index.json` de un paquete lista sus versiones y
  `{id}.{versión}.nupkg` lo descarga. Es todo lo que necesita `dotnet restore`; buscar en el feed no está soportado.
- `/_feed/manifest.json` lista los mismos paquetes con su tipo y si tienen símbolos, más la versión de la instancia y la
  dirección del feed. Lo lee `dotnet dotfoundry symbols`.
- Cada petición necesita un **cliente de API M2M**: su token (`Authorization: Bearer`) o, como NuGet solo envía usuario
  y contraseña, HTTP Basic con su id de cliente y su secreto (`SecurityDefaults.ClientBasicScheme`, que solo acepta el
  feed). Las restricciones de entorno del cliente se aplican igual que en la API. Sin credenciales el feed responde 401
  pidiendo `Basic`.
- El cliente además debe poder abrir la página **Symbol packages** en ese entorno (un permiso de página en algún conjunto
  de permisos de sus roles); si no, 403 con `DF0431`. Los clientes con el rol Administrator pueden.
- Las peticiones cuentan para el límite de la API del cliente (`DotFoundry:Api:RequestsPerMinute`).
- En modo Dynasoft Hub el feed solo acepta los clientes de API de la propia instancia, no los tokens del Hub.

### Página Symbol packages

*Symbol packages* (Ctrl+K, Administración) lista lo que sirve el feed: paquete, versión, tipo (Extension o Platform),
nombre y si tiene símbolos. *Feed address* muestra la dirección del feed del entorno (con la dirección pública de la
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
