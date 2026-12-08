# Idiomas y formatos regionales

[English](../languages.md) · **Español**

Punto 17 del plan SaaS (15/10/2026): la interfaz, los captions de las extensiones y los mensajes salen en el
idioma de cada usuario, y las fechas, números e importes con el formato de su región, desde *My settings*.
Idiomas de la plataforma: inglés (el del código) y español. Los datos (descripciones, nombres que
escribe el usuario, datos de partida) no se traducen.

## Cómo se elige el idioma

- Cada usuario guarda **idioma** y **región** en «My settings» (menú del avatar o Ctrl+K; la página `UserSettingsCard`
  de la extensión de sistema `dotfoundry.security`, dirección `my-settings`, que se guarda al elegir cada valor): columnas
  `Language` y `Region` de `dotfoundry_security.user` (`AppUser.Language`, `AppUser.Region`; null = lo que diga el
  navegador). `UserService.SetCultureAsync` valida contra `UserCultures.Languages` (`en`, `es`) y `UserCultures.Regions`.
- Viajan en la cookie de cultura de ASP.NET Core (`.AspNetCore.Culture`, `c=es-ES|uic=es`). La escribe
  `UserCultures.Apply` al iniciar sesión (`/account/signin`) y con la acción «Apply» de «My settings» (recarga completa
  a través de `/account/culture`, porque un circuito no puede escribir cookies; vuelve a `returnUrl` o, sin él, a la
  página que enlazó, así que «Apply» se queda en «My settings»). Sin preferencias se borra la cookie.
- `app.UseDotFoundryLocalization()` (antes del enrutado) aplica, por orden: la cookie, el `Accept-Language` del navegador
  y, por último, `DotFoundry:Culture` (por defecto `en-US`; en un despliegue `DotFoundry__Culture`). El circuito de Blazor toma
  la cultura de la petición que lo abre: `CultureInfo.CurrentUICulture` es el idioma y `CurrentCulture` la región.
- Idioma del navegador (17/10/2026: «el idioma por defecto intentará coger el del navegador y si no le damos
  soporte cae al fallback que es en-US»). `UserCultures.FromBrowser` recorre **todos** los valores de `Accept-Language`
  por calidad (el proveedor de ASP.NET Core solo miraba los tres primeros) y gana el primero cuyo idioma tenga
  traducción, también por su cultura neutra (`es-AR` → `es`). La región es la del navegador si está en
  `UserCultures.Regions` y, si no, la del idioma (`es-PE` → `es-ES`, `en` → `en-US`). Un idioma sin traducción no
  cuenta aunque su región se ofrezca: un navegador solo en francés da `en-US` entero, no interfaz en inglés con
  formatos franceses.

  | `Accept-Language` | Región | Idioma |
  | --- | --- | --- |
  | `es-MX` | `es-MX` | `es` |
  | `es-PE` | `es-ES` | `es` |
  | `en-GB,en;q=0.9` | `en-GB` | `en` |
  | `fr-FR,fr;q=0.9,de;q=0.8,it;q=0.7,es;q=0.6` | `es-ES` | `es` |
  | `fr-FR,fr;q=0.9` | `DotFoundry:Culture` (`en-US`) | `en` |
- Lo que el usuario elige en «My settings» manda sobre el navegador; si deja los dos valores vacíos, vuelve a mandar el
  navegador.
- La región solo cambia formatos; sin región elegida se usa la del idioma (`UserCultures.RegionFor`: `es` → `es-ES`).
- Desviación del plan: no hay idioma por defecto por entorno; el valor por defecto es de la instalación (`DotFoundry:Culture`).

## Catálogos de traducciones

`DotFoundry.Globalization.Translations` (en `DotFoundry.Sdk`, así que lo usa cualquier extensión) es todo el sistema:

- La **clave es el texto en inglés** del código: un `[Caption("Credit Limit")]`, un `.Caption("General")` del
  constructor, una ayuda, un mensaje. No hay identificadores aparte.
- Cada ensamblado trae sus traducciones como recursos incrustados `Translations/{nombre}.{idioma}.json`, un objeto plano
  `{ "Credit Limit": "Límite de crédito" }`. El fichero de `build/DotFoundry.Sdk.targets` (en el paquete
  `DotFoundry.Sdk`, como `build`/`buildTransitive`; en el repositorio lo importa `Directory.Build.targets`) incrusta
  todo `Translations/**/*.json` con ese nombre lógico y `WithCulture="false"` (sin él, MSBuild ve `.es.` en el nombre y lo
  manda a un ensamblado satélite). El idioma son las dos letras antes de `.json`; un ensamblado puede tener varios
  ficheros por idioma (DotFoundry.UI tiene `ui-core`, `ui-shell` y `blueprint`).
- Búsqueda: primero el catálogo del ensamblado que declara el texto y después todo lo cargado (una extensión de página o
  un texto común). Los catálogos de un paquete instalado solo cuentan para los paquetes de su propio entorno; los del
  host, para todos. Lo que no está traducido, o tiene valor vacío, sale en inglés. `MetadataCompiler.Compile` carga los
  catálogos de cada extensión; los demás se cargan la primera vez que se buscan.
- `T("The account {0} is blocked.", No)` traduce con el catálogo del ensamblado que llama y pone los argumentos con el
  formato de la región (`{1:N2}` sale `1.234,50` en `es-ES`). `Of(ensamblado, texto)` traduce un texto dinámico.
  `Translations.Neutral()` fija la cultura invariable mientras dura (direcciones).

## Qué se traduce solo

- **Metadatos**: `Caption` de tablas, campos, páginas, acciones, widgets, Role Centers y jobs devuelve el idioma del
  usuario; `SourceCaption` es el del código. Acciones: `ConfirmText`, `TooltipText`, `GroupText`.
- **Enumerados**: `FieldDisplay.MemberCaption` y `FilterExpression.EnumText`; el panel de filtros acepta el caption en
  inglés y el traducido. Un valor de un enumerado extensible se traduce con el catálogo del ensamblado que lo declara
  (`EnumValueMetadata.Caption`): «Fleet review», que Fabrikam añade al estado de Acme, va en el catálogo de Fabrikam, y
  `dotfoundry-translations` lo recoge de las clases `[ExtendsEnum]`.
- **Disposición de una página** (captions de grupos, partes, vistas y campos sobrescritos, ayudas, marcadores, mensaje de
  solo lectura; en un asistente, título, descripción y textos de cada paso y el caption de «Finish»): la UI los pinta con
  `page.Text(…)`/`page.TextOrNull(…)` (`DotFoundry.UI.PageTexts`), y `dotfoundry-translations` recoge también
  `Text(…)` y `FinishCaption(…)`.
- **Interfaz de la plataforma**: los `.razor` usan `@T("…")` (`@using static DotFoundry.Globalization.Translations` en
  `_Imports.razor`). El aviso de reconexión del circuito (`Shell/ReconnectNotice.razor`, que pinta la página host porque un
  circuito caído no puede pintar) se traduce al pedir la página, en el idioma de esa petición.
- **Blazor Blueprint**: `DotFoundryBbLocalizer` (registrado como scoped antes de `AddBlazorBlueprintComponents`, como pide su
  guía) busca las claves de la librería (`DataGrid.Loading`) en `DotFoundry.UI/Translations/blueprint.{idioma}.json` y, si
  no están, usa los textos en inglés de `DefaultBbLocalizer`.
- **Importes**: `BbCurrencyInput` formatea con la cultura de su moneda, no con la del circuito, así que `FieldEditor` le
  pasa `FieldDisplay.InputCurrency` (la moneda cuyo formato es el de la región del usuario; si no, la de su país).
- **Direcciones**: el slug sale de `SourceCaption` (`/customers` para todos) y los filtros de la query se escriben y se
  leen con la cultura invariable (`PageRoutes.FilterQuery`/`FiltersFrom`), así un enlace vale para cualquier usuario.
- Lo que se guarda en la base de datos usa el texto del código (el caption de un perfil nuevo es el `SourceCaption`).

## En una extensión

1. Los captions se escriben en inglés en el código, como siempre.
2. Los mensajes al usuario (excepciones que heredan de `PlatformException`, como `FieldValidationException`, y los
   textos de `ActionContext.Message`) pasan por `T`:

   ```csharp
   using static DotFoundry.Globalization.Translations;

   throw new FieldValidationException(nameof(Status), T("The task cannot start after its due date."));
   context.Message(T("{0} open opportunities: {1:N0} in total.", count, total));
   ```

   El analizador avisa con `DF0092` de un mensaje escrito tal cual (literal, interpolado o concatenado). La primera
   cadena de `T` es un literal: así la encuentra la herramienta.
3. La herramienta del SDK `dotfoundry-translations` (`tools/DotFoundry.Translations`, empaquetada como `dotnet tool`) reúne los
   textos: compila los metadatos del ensamblado ya construido (captions de tablas, campos, enumerados, páginas, acciones,
   widgets, Role Centers, jobs y las cadenas de la disposición, también lo que una extensión de página añade a otra) y
   busca los `T("…")` de los `.cs` y `.razor`. Escribe `Translations/{Ensamblado}.{idioma}.json` con los que faltan
   vacíos y conserva lo traducido:

   ```bash
   dotnet build
   dotnet run --project tools/DotFoundry.Translations -- tests/Fixtures/Northwind.Crm --lang es
   dotnet run --project tools/DotFoundry.Translations -- tests/Fixtures/Northwind.Crm --lang es --check   # falla si falta algo
   ```

   `--prune` quita los textos que ya no se usan; `--assembly` indica el `.dll` si no está en `bin/`.
4. Se rellenan los valores y se compila: el fichero va incrustado sin declarar nada.

Las cinco muestras Northwind, Acme.Customers, Fabrikam.Vehicles y la plantilla `dotnet new dotfoundry-extension` traen su
traducción al español; las pruebas comprueban que no les falta ningún caption.

La propia plataforma se comprueba igual: `PlatformTranslationsTests` reúne todos los textos de las extensiones del sistema
(captions, valores de enumerados, acciones, textos del diseño y ayudas) y todos los mensajes literales que se pasan a `T`
bajo `src/`, y falla si alguno no tiene traducción al español en un `Translations/*.es.json` de `src/`. Un mensaje tiene
que llegar a `T` como literal para que la comprobación (y la herramienta) lo encuentren: se pasa
`count => T("{0} entries.", count)`, no el texto en una variable. La herramienta y la prueba comparten la recogida
(`DotFoundry.Metadata.TranslatableTexts`).

## Fuera de alcance

Textos de los datos (traducciones por registro), idiomas de derecha a izquierda, informes
por idioma y XLIFF (el formato es JSON; un convertidor sería otra herramienta).
