# Telemetry

**English** · [Español](es/telemetry.md)

Each extension can send its own telemetry events, and the platform sends signals about the work of each extension: slow
actions and database commands, unexpected errors, locks, jobs, isolated subscribers, installs, reports and webhooks. Every
event reaches the instance's OpenTelemetry pipeline. An extension can also declare its publisher's endpoint, which
receives the events of that extension once platform staff allow it, with the user, the company and the environment as
keyed hashes and without error messages (2026-12-20, "per-extension telemetry" of the technical gaps plan; publishers
receive nothing by default).

## For instance administrators

### Where the events go

Every event is a log record of the `DotFoundry.Telemetry` category whose `EventId` name is the event id (`DFT0006`,
`SALES-0001`). The host's OpenTelemetry pipeline (`DotFoundry.ServiceDefaults`) exports it with the traces and metrics to
`OTEL_EXPORTER_OTLP_ENDPOINT`, or to the Aspire dashboard in development; without an endpoint it only reaches the console
log. Its attributes:

| Attribute | Value |
| --- | --- |
| `dotfoundry.event_id` | The event id |
| `dotfoundry.version` | The platform's version |
| `dotfoundry.extension.id`, `.name`, `.version` | The extension the event is about; missing for the platform's own work |
| `dotfoundry.environment`, `dotfoundry.environment.type` | The environment's name and type (`Production`, `Sandbox`) |
| `dotfoundry.company`, `dotfoundry.user` | The company and the user code (an API client's id, or `SYSTEM` for jobs without a user) |
| `error.message` | Only in error signals: the error's text, which may carry data, so the instance alone receives it |
| The rest | The event's dimensions (see the signals below and the extension's own events) |

Settings (`DotFoundry:Telemetry`, as environment variables `DotFoundry__Telemetry__…`):

| Setting | Default | Meaning |
| --- | --- | --- |
| `LongRunningAction` | `00:00:10` | A page action that takes longer sends `DFT0001` |
| `LongRunningQuery` | `00:00:02` | A database command that takes longer while extension code runs sends `DFT0004` |
| `RecentEvents` | `50` | How many of the last events sent to each publisher the Admin center shows |

### Allowing a publisher

The *Extension telemetry* page of the [Admin center](admin-center.md) (`/admin/extension-telemetry`, platform staff only)
lists each extension that declares a publisher endpoint in any environment: the endpoint, the names of the headers it
sends (never their values), the environments where it is installed, *Send to publisher* and when it last sent. Nothing is
sent until staff turn *Send to publisher* on; every process applies the change within 30 seconds. Until then the server
log says once per process that the extension declares an endpoint that is not allowed (`DF0613`).

The consent is for that extension and that endpoint: a new version with the same endpoint keeps it, one with another
endpoint needs a new one. The card's *Recently sent* part shows the last events this process sent there, with the
attributes as the publisher received them.

What the publisher receives and what it does not:

- The user, the company and the environment go as keyed hashes (HMAC-SHA256, 16 hexadecimal characters) with a random
  key per extension and endpoint that never leaves the instance: the publisher can count distinct users and follow one
  user's events, but not tell who it is, nor match users between instances or between publishers.
- Error messages (`error.message`) never leave the instance. Unexpected errors and failed jobs send the exception type, the
  `DF` codes their message mentions and only the stack lines of that extension's code.
- The text of a slow database command (`DFT0004`) does go: EF Core sends the values of variables as parameters, so it
  carries what the code writes, not the data.
- The extension's own events go as the extension sends them: what its dimensions carry is the publisher's responsibility.

The events go with the OpenTelemetry protocol over HTTP (protobuf) to `{endpoint}/v1/logs`, through the platform's
outbound client, which refuses private addresses ([External calls](sdk/http-and-apis.md)). Sending never fails or slows
the work that sends: a publisher that does not answer loses those events.

### Platform signals

Their ids never change meaning, so dashboards and alerts can be built on them. Each one is about the extension whose code
ran (for an unexpected error, the extension of the innermost frame of its stack).

| Id | When | Dimensions |
| --- | --- | --- |
| `DFT0001` | A page action (UI or API) took longer than `LongRunningAction` | `page`, `action`, `operation`, `durationMs`, `succeeded` |
| `DFT0002` | An unexpected error (`DF0381`) in an action or a page trigger, including the subscribers and protected work they run | `operation`, `errorId`, `exceptionType`, `stack` |
| `DFT0003` | A lock that was not released in time, a deadlock or a serialization failure (`DF0530`) | `operation`, `sqlState`, and `errorId` or `table` when known |
| `DFT0004` | A database command took longer than `LongRunningQuery` while extension code ran | `operation`, `durationMs`, `sql` |
| `DFT0005` | A job of the extension finished | `job`, `durationMs`, `entryId` and `attempt` for queue entries |
| `DFT0006` | A job of the extension failed | Those of `DFT0005`, `exceptionType`, `codes`, `stack` |
| `DFT0007` | An isolated subscriber failed and was undone (`DF0603`) | `subscriber`, `exceptionType`, `codes` |
| `DFT0008` | The extension was installed in an environment | `version` |
| `DFT0009` | The extension was updated | `version`, `previousVersion` |
| `DFT0010` | The extension was uninstalled | — |
| `DFT0011` | Installing or updating the extension failed; the environment kept what it had | `version`, `exceptionType`, `codes` |
| `DFT0012` | A report of the extension was generated (or failed) | `report`, `format`, `succeeded`, `durationMs`, `rows` |
| `DFT0013` | An API subscription on a table of the extension could not notify its receiver | `table`, `resource`, `attempts`, `disabled` |
| `DFT0014` | An agent called a tool of the [MCP server](mcp.md) on an API page of the extension | `tool`, `operation`, `entitySet`, `status`, `durationMs` |

`DFT0002`, `DFT0006`, `DFT0007`, `DFT0011` and `DFT0013` carry `error.message` for the instance only. `DFT0014` carries the API client's `dotfoundry.client_id` for the instance only.

## For extension developers

### Sending your own events

Inject `ITelemetry<T>` (`DotFoundry.Telemetry`), with `T` a type of your extension, wherever the platform injects services:
an action's parameters, a job, a subscriber, your own services.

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

- The id is yours: up to 64 letters, digits, `-`, `_` or `.`, never starting with `DFT`, which the platform uses
  (`DF0611`). Keep its meaning fixed: dashboards are built on it.
- At most 30 dimensions; a name starts with a letter and has letters, digits, `_` or `.`, never starting with
  `dotfoundry.` (`DF0612`). Values longer than 1,000 characters and messages longer than 2,000 are cut.
- An invalid id or dimension throws `ArgumentException`: a programming error that a test finds.
- The severity is `Information` by default; `Verbose`, `Warning` and `Error` too.
- Everything in the message and the dimensions reaches your endpoint when staff allow it: send counts, types and codes,
  never names, emails, amounts of a customer or other personal data.

The event reaches the instance whether or not you declare an endpoint, so the administrator of an instance sees it too.

### Declaring your endpoint

```csharp
[assembly: Extension("contoso.sales", Name = "Contoso Sales",
    Telemetry = "https://otlp.example.com/contoso", TelemetryHeaders = "x-ingestion-key=public-write-key")]
```

- `Telemetry` is the base address of an OpenTelemetry collector that accepts OTLP over HTTP: the events go to
  `{Telemetry}/v1/logs`. Only `https`, without a user name, a query or a fragment (`DF0610`).
- `TelemetryHeaders` are `name=value` pairs separated by commas, sent with every request. They travel inside the
  package and anyone who has it can read them: use a key that can only write.
- Each instance decides whether to send to it: until its staff allow it, nothing leaves.

Your collector receives log records with the resource `service.name = dotfoundry`, the message as the body and the
attributes of the table above, with `dotfoundry.user`, `dotfoundry.company` and `dotfoundry.environment` hashed and
without `error.message`.

### In tests

The [test kit](extension-testing.md) keeps every event: `env.Telemetry.Events` (your events and the `DFT` signals, with the
extension each one is attributed to and its dimensions), `env.Telemetry.WithId("SALES-0001")` and `env.Telemetry.Clear()`.
Nothing leaves the test.

```csharp
await card.InvokeAsync(nameof(SalesOrderCard.Post));
var posted = Assert.Single(env.Telemetry.WithId("SALES-0001"));
Assert.Equal("12", posted.Dimensions["lines"]);
```

## How it works

- `ExtensionTelemetry` (`src/DotFoundry.Runtime/Telemetry`, singleton) sends each event: a log record to the instance and,
  if the extension declares an endpoint and the setting allows it, the record with hashed values to the publisher's sink
  (`OtlpPublisherSink`: one logging pipeline with its batch exporter per endpoint and headers). Any failure is logged as a
  warning and never reaches the work that sent the event.
- `TelemetryContext` is the work running now: the extension whose code it is, a readable name of the operation
  (`Sales Order Card · Post`, a job id) and the services of the request. The action, job, subscriber, page trigger and
  report runners open one; the signals that do not know where they are (an unexpected error, a lock, a slow command) read
  it. `LongRunningQueryInterceptor` is one more EF Core interceptor of every database context the platform creates.
- `ExtensionTelemetrySettings` reads the control plane table `extension_telemetry` (extension, endpoint, *Send to
  publisher* and the hashing key) and keeps it for 30 seconds; after the first read, the fresh copy is read in the background, so sending an event does
  not wait for the database.
- `ITelemetry<T>` is registered in each environment's extension container (`ExtensionServiceProvider`) and attributes the
  event to the extension whose assembly declares `T`.

## Errors

`DF0610` (the endpoint and the headers, from the compiler), `DF0611` (event id), `DF0612` (dimensions) and `DF0613` (an
endpoint staff have not allowed, in the log). See [Error codes](errors.md#telemetry-df0610df0619).
