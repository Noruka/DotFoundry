# Galerías de extensiones (NuGet)

[English](../galleries.md) · **Español**

Además de subir un `.nupkg` a mano, un entorno instala extensiones desde **galerías NuGet** (03/12/2026): la
pública (nuget.org) y las privadas con credenciales (Azure DevOps Artifacts, GitHub Packages, un servidor propio). La
plataforma explora la galería, enseña las versiones de cada extensión, dice cuáles admite, instala la que se elija y avisa
cuando hay una versión más nueva de algo instalado.

Una extensión es, para una galería, **un paquete NuGet que depende de `DotFoundry.Sdk`**. Es lo que produce la plantilla
(`dotnet dotfoundry new`): su `.nupkg` lleva la dependencia del SDK con el que se compiló y la etiqueta
`dotfoundry-extension`.

## Las piezas

| Qué | Dónde |
| --- | --- |
| Galerías (`dotfoundry_control.package_feed`) | Plano de control: `DotFoundry.ControlPlane/PackageFeed`, `PackageFeedService` |
| Cliente del protocolo NuGet v3 | `DotFoundry.Runtime/Extensions/Gallery/NuGetFeedClient` |
| Galería de un entorno, compatibilidad, instalación y actualizaciones | `ExtensionGalleryService`, `GalleryCache`, `GalleryUpdateJob` |
| Página *Package feeds* del centro de administración (`/admin/package-feeds`) | `DotFoundry.Runtime/Platform/PackageFeedPages` |
| Páginas *Extension gallery* (`extension-gallery`) y sus versiones, por entorno | `DotFoundry.Runtime/Platform/ExtensionGalleryPages` |
| Opciones (`DotFoundry:PackageFeeds`) y errores `DF0370`–`DF0377` | `PackageFeedOptions`, `PackageFeedErrors` |

Todas las pantallas son páginas normales sobre tablas virtuales (`platform_package_feed`, `gallery_package`,
`gallery_package_version`), como el resto de las de sistema.

## Configurar una galería

En el centro de administración, **Package feeds**:

| Campo | Para qué |
| --- | --- |
| *Name* | Nombre único (2 a 50 letras, cifras, `.`, `-`, `_`). Los paquetes instalados lo recuerdan como su origen (*Source*) |
| *Address* | El índice de servicios de NuGet v3. nuget.org: `https://api.nuget.org/v3/index.json`. Azure DevOps: `https://pkgs.dev.azure.com/{organización}/{proyecto}/_packaging/{feed}/nuget/v3/index.json` (sin `{proyecto}/` si el feed es de la organización). GitHub: `https://nuget.pkg.github.com/{propietario}/index.json` |
| *Organization* | Vacía, la galería es **común**: la ven todos los entornos (solo la crea y la cambia el personal de la plataforma). Con organización, solo la ven los entornos de esa organización; su propietario la administra |
| *Enabled* | Desactivada, los entornos dejan de verla; lo instalado sigue instalado |
| *User name*, *Password or token* | Solo en una galería privada: autenticación básica. Con Azure DevOps, cualquier usuario y un token de acceso personal con el permiso *Packaging (Read)*; con GitHub, el usuario y un token con `read:packages` |
| *Search* | Lo que se busca para listar extensiones, con la sintaxis de búsqueda de NuGet. En nuget.org, `tags:dotfoundry-extension`. Vacío, todos los paquetes del feed: lo normal en uno privado |
| *Include prerelease* | Ofrecer versiones preliminares (`1.2.0-beta`) como versión que instalar y como actualización |

- **Add nuget.org** añade la galería pública como común, con la búsqueda por la etiqueta. No viene dada de alta: es una
  decisión del administrador de cada instalación.
- **Test connection** llama a la galería con sus credenciales (índice y una búsqueda) y dice qué contestó.
- La contraseña o el token se guarda **cifrado** con Data Protection (las claves de `DOTFOUNDRY_KEYS_PATH`, las mismas de
  las cookies) en `package_feed.protected_secret`. Nunca vuelve a la interfaz: la ficha solo dice *Has credentials*; para
  cambiarlo se escribe uno nuevo y **Remove credentials** lo borra. Si se pierden las claves, la galería responde
  `DF0377` hasta que se vuelve a escribir.
- Al cambiar la dirección a otro servidor sin escribir la contraseña, la guardada se borra: no se manda a un sitio
  distinto de aquel para el que se dio.

## La galería del entorno

`Ctrl+K` → **Extension gallery** (también desde *Extensions* → *Navigate*). La abren quienes administran el entorno, como
*Extensions*: el personal de la plataforma y los propietarios de su organización. Instalar o actualizar desde ella es
solo del personal (`DF0120`; ver [seguridad](security.md#extensiones-código-de-confianza)).

- Lista las extensiones de las galerías que ve el entorno, con su versión, editor, galería, el SDK que piden y su estado:
  *Available*, *Installed*, *Update available* o *Incompatible*. Las vistas *Updates* y *Not installed* filtran.
- La ficha (`extension-gallery/{galería}/{paquete}`) lista **todas las versiones** publicadas: fecha, SDK que pide, si es
  compatible, si es preliminar y cuál está instalada.
- **Install** descarga la versión compatible más nueva (estable, salvo que la galería incluya preliminares o no haya
  otra). **Install this version**, en la ficha, instala una concreta. **Update** es lo mismo sobre una instalada.
- **Refresh gallery** vuelve a leer las galerías y dice qué contestó cada una (cuántas extensiones o el error). Lo leído
  se guarda en memoria 10 minutos (`CacheLifetime`).

Una galería que falla (sin red, token caducado) no impide ver las demás: no aporta filas y su error sale en *Refresh
gallery* y en el log.

### Qué es compatible

De cada versión se mira el grupo de dependencias más cercano a `net10.0` (con `NuGet.Frameworks`) y, en él, la dependencia
de `DotFoundry.Sdk`:

- Sin esa dependencia en ninguna versión, el paquete **no es una extensión** y no se lista.
- Con ella, la versión es **compatible** si su rango admite la versión del SDK de la plataforma (`PlatformSdkVersion`, la
  del ensamblado `DotFoundry.Sdk` cargado). `dotnet pack` escribe `>= la versión con la que se compiló`, así que una
  extensión hecha con un SDK más nuevo que el de la plataforma no se ofrece, y una hecha con uno más antiguo sí.
- Las versiones retiradas de la galería (*unlisted*) no se ofrecen.

Lo incompatible no se descarga (`DF0374`, con el SDK que pide y el que hay). Es un filtro previo: la validación de
siempre sigue comprobando el paquete entero.

### Instalar: el mismo ciclo que un paquete subido

`ExtensionGalleryService.InstallAsync` descarga el `.nupkg` (hasta 32 MB) y lo entrega a
`ExtensionPackageService.UploadAsync` con su origen (`extension_package.source`) y la marca `auto_install`. A partir de
ahí es [el ciclo de siempre](sdk/install-upgrade.md#instalar-un-paquete): queda *Uploaded*, el job de la cola `validation` lo
valida (formato, id, dependencias, metadatos, plan de esquema) y, **si es válido, lo instala sin más pasos**
(`ExtensionValidationJob`); si no, queda *Invalid*, *Needs consent* (se instala cuando el personal da su consentimiento
a sus bibliotecas) o *Failed* con su informe en *Extensions*, como cualquier otro. Una
versión nueva sustituye a la instalada y conserva sus datos; una anterior a la instalada se rechaza.

Las dependencias entre extensiones (`Dependencies = ["otra>=1.0"]`) no se descargan solas: la validación dice cuál
falta y se instala antes desde la galería.

### Actualizaciones

**Check for updates**, en *Extensions*, busca para cada extensión instalada como paquete una versión compatible más
nueva: en la galería de la que vino o, si se subió a mano, en cualquiera de las del entorno que la tenga. Lo anota en la
fila (*Update available*, *Update from*, *Updates checked*; vista *Updates*) y **Update** la descarga e instala. El job
diario `dotfoundry:extension-updates` (`UpdateCheckHourUtc`, las 5:00 UTC) hace la misma comprobación en todos los
entornos. Nada se actualiza solo: instalar la versión nueva siempre es una acción de quien administra el entorno.

## Protocolo y seguridad

`NuGetFeedClient` habla NuGet v3 con `HttpClient`: índice de servicios (`SearchQueryService`, `RegistrationsBaseUrl`,
`PackageBaseAddress`), búsqueda paginada (hasta `MaxSearchResults`), registro del paquete (con las páginas que no vienen
dentro del índice) y descarga del `.nupkg`. De NuGet solo se usan `NuGet.Versioning` y `NuGet.Frameworks`.

- **Las credenciales solo viajan al servidor del índice** (mismo esquema, host y puerto). La descarga de Azure DevOps
  redirige al almacenamiento: .NET no reenvía la autorización en la redirección.
- **SSRF**: la dirección es `https://` (`http://` solo en desarrollo o con `AllowHttp`), sin credenciales dentro; una
  dirección privada, de *loopback* o de enlace local se rechaza al guardarla si es literal y al conectar si el nombre
  resuelve a una (`ConnectCallback`, como los webhooks). `AllowPrivateNetworks=true` lo permite para un servidor de
  paquetes en la red interna, y es también la única forma de usar un proxy de salida (`HTTPS_PROXY`): sin él las
  variables del proxy se ignoran, porque a través de un proxy la comprobación juzgaría al proxy y no al destino.
- Un entorno solo usa las galerías comunes y las de su organización (`DF0375`).
- Instalar desde una galería pública es ejecutar código de terceros en el servidor: la galería común de nuget.org la
  activa el personal de la plataforma, y la búsqueda por etiqueta solo decide qué se lista, no qué es de fiar.
- **No se comprueban las firmas de los paquetes.** Un paquete es de fiar por la galería de la que viene: quien puede
  publicar en esa galería (o se adueña de su cuenta o de su servidor) puede poner código en la instancia. Mejor galerías
  que controlas (un feed privado de Azure DevOps o de GitHub Packages), deja apagada la galería de nuget.org si no la
  necesitas, protege las cuentas que publican con verificación en dos pasos y revisa lo que trae una actualización antes
  de instalarla.

## Publicar una extensión

```bash
dotnet pack -c Release                                   # la plantilla ya pone PackageTags=dotfoundry-extension
dotnet nuget push bin/Release/contoso.sales.1.0.0.nupkg --source https://api.nuget.org/v3/index.json --api-key …
# o a un feed de Azure DevOps:
dotnet nuget push bin/Release/contoso.sales.1.0.0.nupkg --source "https://pkgs.dev.azure.com/…/nuget/v3/index.json" --api-key az
```

El id del paquete es el id de la extensión y su versión, la del ensamblado. En una galería pública hace falta la etiqueta
`dotfoundry-extension` para que la búsqueda por defecto la encuentre.

## Configuración (`DotFoundry:PackageFeeds`)

| Variable | Por defecto | Para qué |
| --- | --- | --- |
| `DotFoundry__PackageFeeds__AllowPrivateNetworks` | `false` (`true` en desarrollo) | Admitir galerías en redes privadas o en la propia máquina |
| `DotFoundry__PackageFeeds__AllowHttp` | `false` (`true` en desarrollo) | Admitir galerías `http://` |
| `DotFoundry__PackageFeeds__CacheLifetime` | `00:10:00` | Cuánto se guarda en memoria lo leído de una galería |
| `DotFoundry__PackageFeeds__MaxSearchResults` | `300` | Resultados de la búsqueda que se examinan por galería |
| `DotFoundry__PackageFeeds__Timeout` | `00:00:30` | Espera de cada respuesta |
| `DotFoundry__PackageFeeds__UpdateCheckHourUtc` | `5` | Hora UTC de la comprobación diaria de actualizaciones |

## Errores (`DF0370`–`DF0377`)

En [errors.md](errors.md#galerías-de-extensiones-df0370df0379).

## Pruebas

`ExtensionGalleryTests` con una galería en memoria (`Support/FakeNuGetFeed`): el protocolo (índice, búsqueda, registro en
línea y paginado, descarga, límites), que las credenciales no salen del servidor del índice, la compatibilidad por rango
del SDK y, con base de datos, galerías por organización, instalación con validación e instalación automática,
actualizaciones y una galería que deja de aceptar el token. Recorrido `tests/e2e/gallery.mjs` contra `fake-feed.mjs`
(una galería NuGet v3 mínima que sirve los `.nupkg` de una carpeta, con contraseña opcional).

Contra servicios reales solo está comprobado nuget.org (índice, registro con páginas y descarga). Azure DevOps Artifacts y
GitHub Packages hablan el mismo protocolo con autenticación básica, pero no se han probado contra un feed real: la
primera vez, **Test connection** dice si la dirección y el token valen.
