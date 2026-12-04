# Acme.Template

EXTENSION_DESCRIPTION

<!--#if (sample) -->
Declara tablas (`Item.cs`, `ItemCategory.cs`) y páginas (`ItemPages.cs`) con atributos de C#; la
plataforma crea el esquema y pinta la lista y la ficha. `Item.CategoryCode` es una relación (`[TableRelation]`: clave
foránea y desplegable con búsqueda) y `ItemCategory.ItemCount` un campo calculado (`[FlowField]` + `[FlowFilter]`: una
subconsulta, sin columna). Los métodos con `[PageAction]` de una página son sus acciones: salen en la barra de acciones
(promocionadas) o en el menú de su área, corren en su propia transacción y reciben la selección o la fila.
<!--#else -->
La extensión empieza vacía: `Extension.cs` declara su identidad. Las tablas (clases con `[Table]` que heredan de
`TableEntity`) y las páginas (`ListPage<T>`, `CardPage<T>`…) se declaran con atributos de C# y la plataforma crea el
esquema y pinta la lista y la ficha. La guía está en la documentación de DotFoundry, «Extensiones».
<!--#endif -->

```bash
dotnet pack -c Release          # produce bin/Release/acme.template.EXTENSION_VERSION.nupkg
```

`dotnet build` también deja el paquete en `bin/Debug`, que es el que comprueban las pruebas.

Sube el `.nupkg` en **Extensions** (`Ctrl+K` → Extensions) de tu entorno DotFoundry: se valida en segundo plano y, si es
válido, se instala sin reiniciar.

## Pruebas

`Acme.Template.Tests` (si creaste el proyecto sin `--tests false`) prueba la extensión con el kit `DotFoundry.Testing` y
xUnit v3. `ModelTests` no necesita nada: comprueba que el modelo compila sin errores `DF` y que el `.nupkg` pasa la misma
validación que en **Extensions**.
<!--#if (sample) -->
`ItemTests` instala la extensión en una plataforma de verdad, con una base de datos
nueva por clase de pruebas en el PostgreSQL de `DOTFOUNDRY_TEST_PG` (una conexión que pueda crear bases de datos), y usa
las páginas como una persona: abre la ficha, rellena campos (cada uno se valida al salir, como en la web), ejecuta
acciones de la lista y comprueba lo guardado.
<!--#else -->
Las pruebas con base de datos (una clase que hereda de `DotFoundryTestEnvironment`, en el PostgreSQL de `DOTFOUNDRY_TEST_PG`)
se añaden cuando la extensión tenga tablas y páginas.
<!--#endif -->

```bash
export DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres"
dotnet test --project Acme.Template.Tests
```

Sin `DOTFOUNDRY_TEST_PG`, las pruebas con base de datos se saltan (`DF0300`) y las del modelo se ejecutan igual. La guía
completa del kit (sesiones con usuario y permisos, reloj, servicios sustituidos, jobs, eventos y los códigos
`DF0300`–`DF0309`) está en la documentación de DotFoundry, «Pruebas de extensiones».

## Traducciones

Los textos se escriben en inglés y ese texto es la clave de la traducción: los captions de tablas, campos, páginas y
acciones, los grupos y ayudas de las páginas y los mensajes. Cada idioma es un fichero
`Translations/{Ensamblado}.{idioma}.json` (aquí `Translations/Acme.Template.es.json`), un objeto plano
`{ "texto en inglés": "traducción" }`; el paquete `DotFoundry.Sdk` lo incrusta en el ensamblado sin tocar el
`.csproj`. Lo que falta sale en inglés.

Los captions y los textos de las páginas se traducen solos desde los metadatos. Los mensajes (excepciones, avisos de
las acciones) pasan por `T("…", args)` con `using static DotFoundry.Globalization.Translations;`, con huecos `{0}` en
lugar de interpolación: `T("Item {0} is blocked.", item.No)`.

La herramienta del SDK `dotfoundry-translations` (dotnet tool, en `tools/DotFoundry.Translations`) genera o actualiza el
fichero a partir del ensamblado compilado y de las llamadas a `T`, conservando lo ya traducido; con `--check` no
escribe nada y falla si queda algún texto sin traducir:

```bash
dotnet build
dotfoundry-translations . --lang es           # añade los textos nuevos con el valor vacío
dotfoundry-translations . --lang es --check   # para la compilación o las pruebas
```
