# Contribuir a DotFoundry

Gracias por querer mejorar DotFoundry. El proyecto es código abierto con licencia [MPL-2.0](LICENSE): las mejoras al
framework se hacen aquí, en el repositorio público, para que lleguen a todas las instancias. Las extensiones que escribas
con `DotFoundry.Sdk` son tuyas y no hace falta publicarlas.

## Antes de empezar

- Para un cambio grande (una función nueva, un cambio del SDK, algo que toca el esquema o la seguridad), abre primero una
  issue explicando el problema y la propuesta. Así no trabajas en algo que luego no encaja.
- Los fallos de seguridad **no** van en una issue pública: sigue [SECURITY.md](SECURITY.md).

## Preparar el entorno

Requisitos: SDK de .NET 10, Docker (para el PostgreSQL de Aspire) y, si tocas la interfaz, Node para compilar Tailwind.
Los pasos están en [docs/desarrollo.md](docs/desarrollo.md):

```bash
dotnet run --project src/DotFoundry.Host.AppHost      # PostgreSQL 18 y el host web
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

No hay integración continua: ejecuta las pruebas antes de abrir el PR y, si tocas pantallas, los recorridos de
`tests/e2e` que correspondan.

## Reglas del código

Las reglas completas están en [CLAUDE.md](CLAUDE.md) y en [docs/](docs/README.md). Las que más se olvidan:

- Código y nombres en inglés; comentarios, documentación, textos de la interfaz y mensajes de commit en español.
- Toda cadena nueva de la interfaz lleva su traducción al español en `Translations/*.es.json`.
- Una extensión solo referencia `DotFoundry.Sdk`; lo que necesite se declara allí.
- La interfaz usa solo componentes de Blazor Blueprint; nada de HTML ni CSS propio salvo el tema.
- Los cambios de esquema no son destructivos: `[Obsoleted]` y un paso de actualización.
- Un código de error nuevo (`DFxxxx`) toma el siguiente libre de su tramo y entra en `docs/errores.md`.
- **La documentación de `docs/` se actualiza en el mismo PR** que el cambio que describe (la tabla «Mantener la
  documentación» de [docs/desarrollo.md](docs/desarrollo.md) dice qué documento toca cada cambio).

## Pull requests

- Un PR por cambio, con base `master`, y una descripción de qué cambia y cómo lo has probado.
- Al enviar un PR aceptas que tu contribución se publique con la licencia MPL-2.0 del proyecto (o MIT-0 si es de
  `templates/` o `tests/Fixtures/`).
- No incluyas secretos, cadenas de conexión reales ni datos de clientes.
