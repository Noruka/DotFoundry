# Iconos, categorías de uso y personalización

[English](../../sdk/icons-personalization.md) · **Español**

Cómo se encuentran las páginas y cómo las ve cada usuario: los iconos de acciones y widgets, las categorías de uso que
agrupan las páginas en el buscador (`Ctrl+K`) y lo que cada usuario puede cambiar en una página sin tocar el código.

## Iconos

Todo lo que muestra un icono (una acción, el botón de un informe, un widget y sus enlaces, el nodo de un diagrama, el
paso de un asistente) recibe el icono como **constante**, nunca como texto libre:

```csharp
[PageAction("Post", Icon = Icon.Send, Promoted = true)]
public void Post(Invoice invoice) { … }

protected override void Build(CueBuilder<Customer> cue) => cue.Count().Icon(Icon.Users);
```

- **Iconos de serie**: `DotFoundry.Pages.Icon` tiene una constante por cada icono de [Lucide](https://lucide.dev/icons/)
  que trae la interfaz (unos 1.700): `Icon.ShoppingCart` es `"shopping-cart"`, `Icon.Building2` es `"building-2"`. El
  editor los autocompleta, e `IconTests` mantiene la clase igual a los iconos de la versión de Blazor Blueprint en uso.
- **Comprobados al compilar**: el analizador del SDK revisa cada valor que se da a un icono (los parámetros y propiedades
  marcados con `[IconName]`). Un nombre que no es un icono de serie ni un icono de la extensión o de una que referencia
  es un error (`DF0480`); un icono válido escrito como texto (`Icon = "check"`) es un aviso (`DF0481`) con una
  corrección que escribe la constante. Al compilar el modelo la plataforma vuelve a comprobarlo (`DF0480`), lo que
  cubre también nombres construidos en tiempo de ejecución.
- En una clase que tiene un miembro propio llamado `Icon`, el nombre resuelve a ese miembro: ahí se escribe
  `Pages.Icon.Check` (o `DotFoundry.Pages.Icon.Check`).

### Iconos de una extensión

Una extensión añade sus propios iconos como archivos SVG en su carpeta `Icons/`, con el nombre en palabras en minúscula
unidas por guiones (`Icons/loyalty-card.svg`). El SDK los embebe en el ensamblado y genera la clase `ExtensionIcons` en
el espacio de nombres raíz del proyecto, con una constante por archivo cuyo valor es `{id de la extensión}:{nombre del archivo}`:

```csharp
[PageAction("Loyalty", Icon = ExtensionIcons.LoyaltyCard)]   // "contoso.sales:loyalty-card"
```

Las constantes son públicas, así que una extensión que depende de esta también puede usarlas (`Contoso.Sales.ExtensionIcons.LoyaltyCard`).

- **Dibujo**: se dibujan como Lucide, sobre un `viewBox` de 24×24 con `stroke="currentColor"` y `fill="none"` en la
  raíz, para que tomen el color del texto y sigan el tema (claro, oscuro, acciones destructivas). Un icono sin colores
  en su raíz recibe `fill="currentColor"`.
- **Saneados al compilar el modelo** (al validar e instalar un paquete y al arrancar): solo se conservan los elementos
  de dibujo `g`, `path`, `circle`, `ellipse`, `line`, `polyline`, `polygon` y `rect`, con sus atributos de geometría y
  presentación (`d`, `points`, `fill`, `stroke`, `stroke-width`, `transform`, `opacity`…); se descartan scripts,
  manejadores de eventos, estilos, enlaces, `use`, imágenes, `foreignObject` y cualquier valor que no sea un número, un
  color o datos de trazado. Un archivo que no es XML, tiene DTD, no es un `<svg>`, pesa más de 64 KB, tiene un nombre
  inválido o se queda sin nada que dibujar es `DF0482`, y el paquete no se instala.
- **Dónde se pueden usar**: en todos los sitios que llevan icono salvo el paso de un asistente, cuyo indicador de pasos
  solo dibuja iconos de serie (`DF0480`).
- El icono de la instancia del Centro de administración (marca) es siempre un icono de serie.

## Categorías de uso

Además de las categorías incorporadas, una extensión puede declarar sus propios grupos del buscador. Una categoría es
una clase sellada que deriva de `UsageCategoryDefinition`; su caption es su `[Caption]` (traducido en
`Translations/*.es.json` como cualquier otro caption) o, sin él, el nombre de la clase separado en palabras. Las páginas
y los informes pasan su tipo en lugar de un `UsageCategory`:

```csharp
[Caption("Fleet")]
public sealed class FleetCategory : UsageCategoryDefinition;

[Page<FleetCategory>, Caption("Vehicles")]
public class VehicleList : ListPage<Vehicle> { … }

[Report<FleetCategory>("vehicle-usage"), Caption("Vehicle usage")]
public class VehicleUsageReport : ReportDefinition { … }
```

- `Ctrl+K` muestra primero los grupos incorporados, en su orden de siempre, y después los grupos de las extensiones que
  tienen al menos una página o informe que el usuario puede abrir, por caption. Escribir el caption de la categoría
  encuentra todas sus páginas.
- La identidad de una categoría es el nombre completo de su tipo: una extensión que depende de otra puede poner sus
  páginas e informes en los grupos de la otra usando su tipo. Dos clases distintas son dos grupos distintos, aunque
  tengan el mismo caption.
- Una clase por archivo, en `UsageCategories/` (`UsageCategories/FleetCategory.UsageCategory.cs`).
- Un tipo que no deriva de `UsageCategoryDefinition`, es abstracto o no está en una extensión instalada es `DF0460`.
- *Page Information* muestra el caption de la categoría, incorporada o propia.

## Personalizar una página

Con *Personalize*, el usuario cambia la disposición de una página sin tocar el código.
El botón *Personalize* (icono de deslizadores, a la derecha de la barra de acciones) abre un panel lateral con lo que la
página declara:

- En una lista, las columnas: arrastrar para ordenar y un interruptor para mostrar u ocultar. En la propia lista también
  se arrastra la cabecera para moverla y su borde para ensancharla; se guarda al soltar.
- En una ficha, los grupos y los campos de cada grupo, y las subpáginas (`Part<T>()`).
- En las dos, los FactBoxes, también los del sistema (adjuntos y visor).

Una columna toma el ancho que le da la página (`list.Column(c => c.Name).Width(240)`, en píxeles) o, sin él, uno calculado
a partir de su título y del tipo de valor. Si las columnas no caben, la lista tiene scroll horizontal; si sobra espacio, se
estiran hasta llenarlo. Un valor más largo que su columna termina en puntos suspensivos.

Solo se muestra lo que la página declara: no se añaden campos de la tabla que el código no puso. Lo
que el código marca `Hidden()` empieza oculto y el usuario lo puede mostrar; la clave, los campos `[Required]` y lo marcado
`Locked()` no se ocultan nunca:

```csharp
list.Column(c => c.Notes).Hidden();     // oculta por defecto; «Personalize» la muestra
list.Column(c => c.Balance).Locked();   // siempre visible
```

Hay dos niveles: el del **perfil** (la base de todos sus usuarios) y el del **usuario** encima. En cada lista
(columnas, grupos, campos de un grupo, subpáginas, FactBoxes) manda la del usuario si la tiene; si no, la del perfil. Quien
puede modificar `dotfoundry.page_personalization` (un administrador) elige en el panel «Personalize for» un perfil y guarda
para él. «Restore default» borra lo de ese nivel.

Lo guardado usa claves estables (`FieldMetadata.Key` de cada campo, el caption del código de cada grupo, el nombre de la
página de cada subpágina o FactBox, `attachments` y `preview` para los del sistema): una clave que el código quitó se ignora
y un elemento que el código añade después aparece detrás del que le precede en el código, así que actualizar una extensión
nunca rompe una personalización. `[Page(Personalizable = false)]` la desactiva en una página. `Hidden()` junto a `Locked()`, o
`Hidden()` en la clave o en un campo `[Required]`, es `DF0321`.

## Favoritos y recientes

La estrella junto al título de una página que sale en el buscador (con categoría de uso) la marca como favorita; abrirla
la apunta como reciente. Al abrir `Ctrl+K`, con la búsqueda aún vacía, solo salen Inicio y los grupos «Favorites» y
«Recent» (las 10 últimas) del usuario, con las páginas que sigue pudiendo abrir, más una pista para escribir; la lista
completa de páginas agrupadas por categoría aparece cuando el usuario escribe.
