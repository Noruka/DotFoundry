# Telemetría

[English](../telemetry.md) · **Español**

Cada extensión puede enviar sus propios eventos de telemetría, y la plataforma envía señales sobre el trabajo de cada
extensión: acciones y comandos de base de datos lentos, errores inesperados, bloqueos, trabajos, suscriptores aislados,
instalaciones, informes y webhooks. Todos los eventos llegan a la canalización OpenTelemetry de la instancia. Una
extensión puede declarar además el destino de su publicador, que recibe los eventos de esa extensión cuando el personal de
la plataforma lo permite, con el usuario, la empresa y el entorno como hashes con clave y sin mensajes de error
(20/12/2026, «telemetría por extensión» del plan de huecos técnicos; por defecto los publicadores no reciben nada).

## Para administradores de la instancia

### Adónde van los eventos

Cada evento es un registro de log de la categoría `DotFoundry.Telemetry` cuyo nombre de `EventId` es el id del evento
(`DFT0006`, `SALES-0001`). La canalización OpenTelemetry del host (`DotFoundry.ServiceDefaults`) lo exporta con las trazas
y las métricas a `OTEL_EXPORTER_OTLP_ENDPOINT`, o al panel de Aspire en desarrollo; sin destino, solo llega al log de la
consola. Sus atributos:

| Atributo | Valor |
| --- | --- |
| `dotfoundry.event_id` | El id del evento |
| `dotfoundry.version` | La versión de la plataforma |
| `dotfoundry.extension.id`, `.name`, `.version` | La extensión de la que trata el evento; no está en el trabajo propio de la plataforma |
| `dotfoundry.environment`, `dotfoundry.environment.type` | El nombre y el tipo del entorno (`Production`, `Sandbox`) |
| `dotfoundry.company`, `dotfoundry.user` | La empresa y el código de usuario (el id de un cliente API, o `SYSTEM` en trabajos sin usuario) |
| `error.message` | Solo en las señales de error: el texto del error, que puede llevar datos, así que solo lo recibe la instancia |
| El resto | Las dimensiones del evento (ver las señales de abajo y los eventos propios de la extensión) |

Ajustes (`DotFoundry:Telemetry`, como variables de entorno `DotFoundry__Telemetry__…`):

| Ajuste | Por defecto | Significado |
| --- | --- | --- |
| `LongRunningAction` | `00:00:10` | Una acción de página que tarda más envía `DFT0001` |
| `LongRunningQuery` | `00:00:02` | Un comando de base de datos que tarda más mientras corre código de una extensión envía `DFT0004` |
| `RecentEvents` | `50` | Cuántos de los últimos eventos enviados a cada publicador muestra el Admin center |

### Permitir un publicador

La página *Extension telemetry* del [Admin center](admin-center.md) (`/admin/extension-telemetry`, solo personal de la
plataforma) lista cada extensión que declara un destino del publicador en algún entorno: el destino, los nombres de las
cabeceras que envía (nunca sus valores), los entornos donde está instalada, *Send to publisher* y cuándo envió por última
vez. No se envía nada hasta que el personal activa *Send to publisher*; cada proceso aplica el cambio en menos de 30
segundos. Hasta entonces, el log del servidor dice una vez por proceso que la extensión declara un destino no permitido
(`DF0613`).

El permiso es para esa extensión y ese destino: una versión nueva con el mismo destino lo conserva; una con otro destino
necesita uno nuevo. La parte *Recently sent* de la ficha muestra los últimos eventos que este proceso envió allí, con los
atributos tal como los recibió el publicador.

Lo que recibe el publicador y lo que no:

- El usuario, la empresa y el entorno van como hashes con clave (HMAC-SHA256, 16 caracteres hexadecimales) con una clave
  aleatoria por extensión y destino que nunca sale de la instancia: el publicador puede contar usuarios distintos y seguir
  los eventos de un usuario, pero no saber quién es, ni cruzar usuarios entre instancias o entre publicadores.
- Los mensajes de error (`error.message`) nunca salen de la instancia. Los errores inesperados y los trabajos fallidos
  envían el tipo de la excepción, los códigos `DF` que menciona su mensaje y solo las líneas de la pila del código de esa
  extensión.
- El texto de un comando de base de datos lento (`DFT0004`) sí va: EF Core envía los valores de las variables como
  parámetros, así que lleva lo que escribe el código, no los datos.
- Los eventos propios de la extensión van tal como los envía la extensión: lo que lleven sus dimensiones es
  responsabilidad del publicador.

Los eventos van con el protocolo OpenTelemetry sobre HTTP (protobuf) a `{destino}/v1/logs`, por el cliente saliente de la
plataforma, que rechaza las direcciones privadas ([Llamadas externas](sdk/http-and-apis.md)). Enviar nunca hace fallar
ni ralentiza el trabajo que envía: un publicador que no responde pierde esos eventos.

### Señales de la plataforma

Sus ids nunca cambian de significado, así que se pueden construir paneles y alertas sobre ellos. Cada una trata de la
extensión cuyo código corría (en un error inesperado, la extensión del marco más interno de su pila).

| Id | Cuándo | Dimensiones |
| --- | --- | --- |
| `DFT0001` | Una acción de página (interfaz o API) tardó más que `LongRunningAction` | `page`, `action`, `operation`, `durationMs`, `succeeded` |
| `DFT0002` | Un error inesperado (`DF0381`) en una acción o un trigger de página, incluidos los suscriptores y el trabajo protegido que ejecutan | `operation`, `errorId`, `exceptionType`, `stack` |
| `DFT0003` | Un bloqueo que no se liberó a tiempo, un interbloqueo o un fallo de serialización (`DF0530`) | `operation`, `sqlState`, y `errorId` o `table` cuando se conocen |
| `DFT0004` | Un comando de base de datos tardó más que `LongRunningQuery` mientras corría código de la extensión | `operation`, `durationMs`, `sql` |
| `DFT0005` | Terminó un trabajo de la extensión | `job`, `durationMs`, `entryId` y `attempt` en las entradas de la cola |
| `DFT0006` | Falló un trabajo de la extensión | Las de `DFT0005`, `exceptionType`, `codes`, `stack` |
| `DFT0007` | Un suscriptor aislado falló y se deshizo (`DF0603`) | `subscriber`, `exceptionType`, `codes` |
| `DFT0008` | Se instaló la extensión en un entorno | `version` |
| `DFT0009` | Se actualizó la extensión | `version`, `previousVersion` |
| `DFT0010` | Se desinstaló la extensión | — |
| `DFT0011` | Falló la instalación o la actualización de la extensión; el entorno se quedó con lo que tenía | `version`, `exceptionType`, `codes` |
| `DFT0012` | Se generó (o falló) un informe de la extensión | `report`, `format`, `succeeded`, `durationMs`, `rows` |
| `DFT0013` | Una suscripción de la API sobre una tabla de la extensión no pudo avisar a su receptor | `table`, `resource`, `attempts`, `disabled` |
| `DFT0014` | Un agente llamó a una herramienta del [servidor MCP](mcp.md) sobre una página API de la extensión | `tool`, `operation`, `entitySet`, `status`, `durationMs` |

`DFT0002`, `DFT0006`, `DFT0007`, `DFT0011` y `DFT0013` llevan `error.message` solo para la instancia. `DFT0014` lleva el `dotfoundry.client_id` del cliente API solo para la instancia.

## Para desarrolladores de extensiones

### Enviar tus propios eventos

Inyecta `ITelemetry<T>` (`DotFoundry.Telemetry`), con `T` un tipo de tu extensión, donde la plataforma inyecta servicios:
los parámetros de una acción, un trabajo, un suscriptor, tus propios servicios.

```csharp
public class SalesOrderCard : CardPage<SalesOrder>
{
    [PageAction("Post")]
    public async Task Post(SalesOrder order, ITelemetry<SalesOrderCard> telemetry)
    {
        // ...
        telemetry.LogEvent("SALES-0001", "Sales order posted", new Dictionary<string, string>
        {
            ["orderType"] = order.Type.ToString(),
            ["lines"] = order.LineCount.ToString(),
        });
    }
}
```

- El id es tuyo: hasta 64 letras, dígitos, `-`, `_` o `.`, sin empezar nunca por `DFT`, que usa la plataforma
  (`DF0611`). Mantén fijo su significado: los paneles se construyen sobre él.
- Como mucho 30 dimensiones; un nombre empieza por una letra y tiene letras, dígitos, `_` o `.`, sin empezar nunca por
  `dotfoundry.` (`DF0612`). Los valores de más de 1.000 caracteres y los mensajes de más de 2.000 se cortan.
- Un id o una dimensión no válidos lanzan `ArgumentException`: un error de programación que encuentra una prueba.
- La gravedad es `Information` por defecto; también `Verbose`, `Warning` y `Error`.
- Todo lo que va en el mensaje y las dimensiones llega a tu destino cuando el personal lo permite: envía recuentos, tipos
  y códigos, nunca nombres, correos, importes de un cliente ni otros datos personales.

El evento llega a la instancia declares o no un destino, así que el administrador de una instancia también lo ve.

### Declarar tu destino

```csharp
[assembly: Extension("contoso.sales", Name = "Contoso Sales",
    Telemetry = "https://otlp.example.com/contoso", TelemetryHeaders = "x-ingestion-key=public-write-key")]
```

- `Telemetry` es la dirección base de un colector OpenTelemetry que acepta OTLP sobre HTTP: los eventos van a
  `{Telemetry}/v1/logs`. Solo `https`, sin usuario, consulta ni fragmento (`DF0610`).
- `TelemetryHeaders` son pares `nombre=valor` separados por comas, que se envían con cada petición. Viajan dentro del
  paquete y cualquiera que lo tenga puede leerlos: usa una clave que solo pueda escribir.
- Cada instancia decide si envía allí: hasta que su personal lo permite, no sale nada.

Tu colector recibe registros de log con el recurso `service.name = dotfoundry`, el mensaje como cuerpo y los atributos de
la tabla de arriba, con `dotfoundry.user`, `dotfoundry.company` y `dotfoundry.environment` en hash y sin `error.message`.

### En las pruebas

El [kit de pruebas](extension-testing.md) guarda todos los eventos: `env.Telemetry.Events` (tus eventos y las señales
`DFT`, con la extensión a la que se atribuye cada uno y sus dimensiones), `env.Telemetry.WithId("SALES-0001")` y
`env.Telemetry.Clear()`. No sale nada de la prueba.

```csharp
await card.InvokeAsync(nameof(SalesOrderCard.Post));
var posted = Assert.Single(env.Telemetry.WithId("SALES-0001"));
Assert.Equal("12", posted.Dimensions["lines"]);
```

## Cómo funciona

- `ExtensionTelemetry` (`src/DotFoundry.Runtime/Telemetry`, singleton) envía cada evento: un registro de log a la
  instancia y, si la extensión declara un destino y el ajuste lo permite, el registro con los valores en hash al envío del
  publicador (`OtlpPublisherSink`: una canalización de log con su exportador por lotes por cada destino y cabeceras).
  Cualquier fallo se registra como aviso y nunca llega al trabajo que envió el evento.
- `TelemetryContext` es el trabajo que corre ahora: la extensión de la que es el código, un nombre legible de la operación
  (`Sales Order Card · Post`, el id de un trabajo) y los servicios de la petición. Lo abren los ejecutores de acciones,
  trabajos, suscriptores, triggers de página e informes; lo leen las señales que no saben dónde están (un error
  inesperado, un bloqueo, un comando lento). `LongRunningQueryInterceptor` es un interceptor más de EF Core en cada
  contexto de base de datos que crea la plataforma.
- `ExtensionTelemetrySettings` lee la tabla `extension_telemetry` del plano de control (extensión, destino, *Send to
  publisher* y la clave del hash) y la guarda 30 segundos; después de la primera lectura, la copia nueva se lee en segundo
  plano, así que enviar un evento no espera a la base de datos.
- `ITelemetry<T>` se registra en el contenedor de extensiones de cada entorno (`ExtensionServiceProvider`) y atribuye el
  evento a la extensión cuyo ensamblado declara `T`.

## Errores

`DF0610` (el destino y las cabeceras, del compilador), `DF0611` (id del evento), `DF0612` (dimensiones) y `DF0613` (un
destino que el personal no ha permitido, en el log). Ver [Códigos de error](errors.md#telemetría-df0610df0619).
