# Gestor de issues: Markdown local

[English](../../agents/issue-tracker.md) · **Español**

Las issues y las especificaciones de este repositorio son ficheros Markdown en `.scratch/`.

## Convenciones

- Una funcionalidad por carpeta: `.scratch/<feature-slug>/`
- La especificación es `.scratch/<feature-slug>/spec.md`
- Las issues de implementación van una por fichero en `.scratch/<feature-slug>/issues/<NN>-<slug>.md`, numeradas desde `01`; nunca un único fichero con todas
- El estado de triaje es una línea `Status:` al principio de cada issue (los valores están en `triage-labels.md`)
- Los comentarios y el historial se añaden al final del fichero, bajo un encabezado `## Comments`

## Cuando una skill dice «publish to the issue tracker»

Crea un fichero nuevo en `.scratch/<feature-slug>/` (y la carpeta, si no existe).

## Cuando una skill dice «fetch the relevant ticket»

Lee el fichero de la ruta indicada. Normalmente el usuario pasa la ruta o el número de la issue.

## Operaciones de wayfinding

Las usa `/wayfinder`. El **mapa** es un fichero y cada **ticket hijo** es otro fichero.

- **Mapa**: `.scratch/<effort>/map.md` (con las secciones Notes / Decisions-so-far / Fog).
- **Ticket hijo**: `.scratch/<effort>/issues/NN-<slug>.md`, numerado desde `01`, con la pregunta en el cuerpo. Una línea `Type:` dice el tipo (`research`/`prototype`/`grilling`/`task`) y una línea `Status:` dice `claimed`/`resolved`.
- **Bloqueos**: una línea `Blocked by: NN, NN` al principio. Un ticket se desbloquea cuando todos los que lista están `resolved`.
- **Frontera**: busca en `.scratch/<effort>/issues/` los ficheros abiertos, sin bloqueos y sin reclamar; gana el de número más bajo.
- **Reclamar**: pon `Status: claimed` y guarda antes de empezar.
- **Resolver**: añade la respuesta bajo un encabezado `## Answer`, pon `Status: resolved` y añade una referencia (resumen y enlace) en Decisions-so-far de `map.md`.
