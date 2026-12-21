# Instalar y actualizar

[English](../../sdk/install-upgrade.md) · **Español**

Un paquete sigue el mismo ciclo en cada entorno: se sube (o se descarga de una galería), se valida, se instala y,
más adelante, se sustituye por una versión nueva o se desinstala. La extensión participa en ese ciclo con una clase
`ExtensionLifecycle` que siembra datos al instalar y los migra al actualizar.

## Instalar un paquete

Un paquete llega al entorno de dos maneras: subido a mano, como sigue, o descargado de una galería NuGet (nuget.org o un
feed privado) desde **Extension gallery**, que además enseña las versiones y las actualizaciones; ver
[Galerías de extensiones](../galleries.md). Lo descargado entra en el paso 2 de este mismo ciclo y, si la validación lo da
por válido, se instala solo.

1. `Ctrl+K` → **Extensions** (página `ExtensionPackageList`, dirección `extensions`) y **Upload**, que pide el `.nupkg`
   (hasta 32 MB).
2. Se guarda en la tabla `dotfoundry.extension_package` del tenant y un job de Hangfire (cola `validation`) lo valida:
   formato del paquete, un ensamblado con `[assembly: Extension]`, id igual al del paquete, referencia a
   `DotFoundry.Sdk`, dependencias instaladas y metadatos que compilan junto a lo ya instalado (`DF0001`…).
   Un paquete no puede usar un id que empiece por `dotfoundry.` ni llevar un ensamblado con un nombre reservado
   (`System.*`, `Microsoft.*`, `DotFoundry.*`, una biblioteca que aporta el host): referencia el paquete NuGet en lugar
   de copiar su DLL (`DF0121`). Los paquetes se suben en un entorno, nunca en el centro de administración (`DF0128`).
   Si las únicas API fuera de la lista blanca están en bibliotecas que trae el paquete, espera en *Needs consent*: el
   personal de la plataforma lee el informe y pulsa **Consent to libraries** para esa versión (`DF0410`, ver
   [seguridad](../security.md#bibliotecas-que-trae-el-paquete-consentimiento)).
   La lista se relee sola mientras el paquete se valida; el informe queda en la fila («Reports» → «Validation report»).
   Un paquete compilado contra un `DotFoundry.Sdk` más nuevo que el de la plataforma (usa un atributo, una clase o
   un miembro que aquí no existe) queda *Invalid* con el tipo que falta: hay que actualizar la plataforma antes de
   instalarlo. Cualquier otro fallo inesperado del validador también deja el paquete *Invalid* con el motivo, nunca en
   *Validating*.
   El informe también dice qué versión sustituye y si sus dependencias están (ver
   [Dependencias y versiones](create-extension.md#dependencias-y-versiones)) y qué cambiará en la base al instalar: las tablas, columnas,
   índices y claves que se crearán, avisos de lo que se borra por estar `[Obsoleted(Removed)]` y, como error, un cambio
   destructivo (ver [Plan de esquema](../data.md#plan-de-esquema)). En una actualización, una extensión instalada que
   depende de ella y se rompería sale nombrada en el error, y lo que la actualización quita o cambia que puedan usar otras
   extensiones o clientes de la API aparece como avisos (ver [Cambios incompatibles entre versiones](breaking-changes.md#al-actualizar-una-versión-instalada)).
   Nada se aplica hasta pulsar **Install**.
3. **Install**: se carga en su propio `AssemblyLoadContext` (compartiendo `DotFoundry.Sdk` con el host), se recompila
   el `MetadataModel`, se crean sus esquemas y tablas (solo añadidos; un cambio destructivo lo deja en *Failed* con el
   motivo) y las páginas aparecen en `Ctrl+K` sin reiniciar; quien tiene una página abierta ve un aviso con «Reload» para
   pasar al modelo nuevo (el anterior sigue sirviendo dos minutos a lo que ya estaba en marcha). Solo el personal de la
   plataforma (`Administrator`) sube, valida, instala o desinstala paquetes (`DF0120`), y la validación rechaza el código
   que usa API prohibidas (`DF0121`) o llama a algo que no existe (`DF0122`): ver
   [seguridad](../security.md#extensiones-código-de-confianza). En producción, una actualización copia antes la base del
   entorno ([entornos](../environments.md#papelera-y-copias)). Una versión nueva de la misma extensión sustituye a la
   instalada; sus datos se conservan y las extensiones que dependen de ella se vuelven a cargar contra la nueva.
4. **Uninstall** quita la extensión del modelo y deja sus tablas con sus datos. Si otra instalada depende de ella, se
   rechaza con el nombre de esa otra; **Uninstall with dependents** (con confirmación) quita las dos, también con sus
   datos intactos. Al arrancar, la plataforma carga los paquetes con estado *Installed*.

## Código de instalación y actualización

```csharp
public sealed class FabrikamLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context) { /* datos de partida por empresa */ }

    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "FLEET-DEFAULT-DISCOUNT-2026-10";
        if (await context.HasTagAsync(tag)) return;
        /* migración de datos */
        await context.SetTagAsync(tag);
    }
}
```

- Una clase por extensión (`DF0053`), con `OnInstallAsync`, `OnInstallPerCompanyAsync`, `OnUpgradeAsync` y
  `OnUpgradePerCompanyAsync`. La plataforma compara la versión del ensamblado con `dotfoundry.installed_extension` al
  arrancar el entorno y al instalar o desinstalar un paquete: sin fila, instala (una vez y una vez por empresa); con una
  versión menor, actualiza (`UpgradeContext.FromVersion`). Una empresa nueva recibe la instalación por empresa de todas
  las extensiones (`CompanyService`, aprovisionador). Cada método corre en su propia transacción con la empresa en el
  contexto (`context.Company`; null en los pasos por entorno); si lanza, el paquete queda *Failed* con el motivo y al
  reintentar no se repiten las empresas ya instaladas.
- Para sembrar datos basta `context.Data.Add(...)` las filas que hagan falta: `IDataContext.Add` asigna el `SystemId` al
  añadir (antes lo hacía el interceptor al guardar y dos filas nuevas chocaban en EF Core por la clave alternativa vacía).
  Las consultas ven lo recién añadido sin guardar a mano ([acceso a datos](data-access.md)); un
  gancho de tabla que dependa de filas sembradas antes necesita que se hayan escrito, así que entre un lote y el siguiente
  se llama a `SaveChangesAsync`. Las extensiones de ejemplo Northwind siembran así sus datos (ver [ejemplos](../samples.md)).
- Las **etiquetas de upgrade** (`dotfoundry.upgrade_tag`) marcan migraciones hechas: una migración marcada no se repite
  aunque la actualización se reintente o la versión vuelva atrás.
