# Cuotas por organización

[English](../quotas.md) · **Español**

Opcionales (08/12/2026) y desactivadas por defecto: una instancia que aloja su propia empresa no tiene nada que limitar.
Una instancia que vende entornos a otras organizaciones las activa con `DotFoundry__Quotas__Enabled=true`, y entonces el
centro de administración controla, por organización, cuántos entornos puede tener, cuánto almacenamiento puede usar, qué
niveles puede elegir y cuántas peticiones por minuto admite cada entorno. Las cuotas funcionan con o sin
[contenedor por entorno](hosting.md).

## Planes

Un **plan** (`dotfoundry_control.quota_plan`, página *Planes* del centro de administración, solo personal de la plataforma)
fija, con 0 como sin límite:

| Campo | Límite |
| --- | --- |
| Entornos de producción, Entornos sandbox | Entornos de cada tipo que puede tener la organización (`DF0420` al crear o copiar uno más) |
| Almacenamiento (MB) | Bases de datos más archivos de todos sus entornos |
| Nivel máximo | El [nivel](hosting.md#niveles) más grande que puede elegir un propietario (por orden); el personal de la plataforma puede elegir cualquiera (`DF0422`) |
| Peticiones por minuto | Por entorno: páginas, llamadas a la API y descargas de archivos, no el circuito ni los recursos estáticos (429, `DF0423`) |
| Minutos de inactividad | Cuándo se detienen sus sandbox en contenedor (0: el de la instancia) |

Cada organización recibe un plan en su ficha (*Plan y consumo*, `dotfoundry_control.customer_quota`); sin plan recibe
`DotFoundry__Quotas__DefaultPlan`, y sin eso, ningún límite.

## Almacenamiento y solo lectura

El trabajo `dotfoundry:quota-usage` (cola `environments`, cada `MeasureEveryMinutes`, cada hora por defecto) mide la base de
datos de cada entorno (`pg_database_size`) y sus archivos guardados (`stored_file.size`), los suma por organización y los
anota en su fila de cuota. Con el almacén de archivos por defecto los archivos están dentro de la base, así que se restan
del tamaño de la base y cuentan solo como archivos. La ficha de la organización muestra el consumo y el límite; *Medir el consumo ahora* en la
página Planes lo ejecuta en el momento.

Por encima del límite, la organización tiene un periodo de gracia (`GraceDays`, 7 días) y después pasa a **solo lectura**:

- guardar registros nuevos o modificados de tablas de extensiones, y subir archivos, falla con `DF0421`;
- borrar está permitido, para que la organización pueda liberar espacio, y también las demás tablas de la plataforma
  (ajustes, registros de trabajos y de correo), para que la gente pueda seguir entrando y trabajar con lo que tiene.

La siguiente medición por debajo del límite (tras borrar datos o pasar a un plan mayor) lo quita.

Cada proceso lee los planes, los niveles y las organizaciones en solo lectura en memoria una vez por minuto
(`QuotaRefresher`), así que un contenedor de entorno aplica un cambio hecho en la instancia principal en menos de un
minuto; la instancia principal aplica sus propios cambios al momento.

## Configuración

| Variable | Por defecto | Para qué |
| --- | --- | --- |
| `DotFoundry__Quotas__Enabled` | `false` | Activa las cuotas: planes en el centro de administración y los límites de arriba |
| `DotFoundry__Quotas__DefaultPlan` | (vacío) | Plan de una organización que no tiene; vacío significa sin límites para ella |
| `DotFoundry__Quotas__GraceDays` | `7` | Días por encima del límite de almacenamiento antes de pasar a solo lectura |
| `DotFoundry__Quotas__MeasureEveryMinutes` | `60` | Minutos entre mediciones del almacenamiento |

## Errores (`DF0420`–`DF0429`)

`QuotaErrors` (`src/DotFoundry.Runtime/Quotas/QuotaOptions.cs`); la lista está en [errors.md](errors.md#cuotas-por-organización-df0420df0429).

## Pruebas

`QuotaTests`: número de entornos por tipo, niveles dentro del plan para los propietarios y cualquiera para el personal, el
periodo de gracia, guardados en solo lectura con los borrados aún permitidos y la recuperación con un plan mayor, y nada
limitado cuando las cuotas están desactivadas.
