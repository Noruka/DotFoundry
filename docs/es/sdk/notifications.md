# Notificaciones

[English](../../sdk/notifications.md) · **Español**

Hay dos formas de avisar a los usuarios sin detenerlos:

- un **aviso de página**: una barra arriba de la página en la que trabaja el usuario, que se muestra en el momento, con
  botones que abren un registro o una página o ejecutan código de la extensión. Es para el usuario que está delante de la
  pantalla y trata de lo que hace ahora;
- una **notificación de usuario**: un mensaje que se guarda en la bandeja de un usuario, enviado desde cualquier código
  (una acción, un suscriptor, un trabajo) a cualquier usuario. La campana de la barra superior muestra cuántos mensajes
  sin leer tiene el usuario, en tiempo real.

Ninguna de las dos bloquea el código ni pregunta nada: para una pregunta están los diálogos de
[Diálogos y triggers de página](../dialogs-triggers.md).

## Avisos de página (`Notify`)

```csharp
public class TaskEvents
{
    [EventSubscriber<ProjectTask>(TableEvent.OnAfterValidate, Field = nameof(ProjectTask.EstimateHours))]
    public void WarnOverBudget(ProjectTask task, IDataContext data)
    {
        var project = data.Query<Project>().First(p => p.Code == task.ProjectCode);
        var estimates = data.Query<ProjectTask>().Where(t => t.ProjectCode == task.ProjectCode && t.No != task.No).Sum(t => t.EstimateHours)
            + task.EstimateHours;
        if (estimates <= project.BudgetHours)
        {
            Dialog.Recall(RaiseBudgetToEstimates.NoticeId);
            return;
        }
        Dialog.Notify(new PageNotification(T("The estimates of {0} add up to {1:N0} h, over its budget of {2:N0} h.", project.Name, estimates, project.BudgetHours))
            {
                Id = RaiseBudgetToEstimates.NoticeId,
                Record = project,
            }
            .WithAction(NotificationAction.ShowRecord(T("Open project")))
            .WithAction(NotificationAction.Run<RaiseBudgetToEstimates>(T("Raise the budget"))));
    }
}
```

- **Dónde.** `context.Notify(aviso)` en una acción (`ActionContext`) y en un trigger de página (`PageContext`), y
  `Dialog.Notify(aviso)` desde cualquier código que se ejecuta para un usuario: una validación de campo, un suscriptor de
  tabla o de acción, un servicio al que llaman. Sin un usuario delante (una petición de la API, un trabajo) el aviso se
  descarta y no falla nada.
- **Qué ve el usuario.** Una barra encima de la página con el mensaje, el `Detail` debajo y los botones en orden; se
  queda a la vista bajo la barra superior al desplazar la página. No detiene al usuario, que puede cerrarla. Se queda
  mientras el usuario sigue en la página y desaparece cuando abre otra.
- **Se muestra en el momento.** Un aviso no forma parte de la transacción: si después el trabajo falla, el aviso se queda
  junto al error. Envíalo cuando ya sepas que aplica.
- **Ids.** `Id` da nombre al tipo de aviso, único en el entorno: ponle delante el id de la extensión
  (`northwind.projects:estimates-over-budget`). Un aviso con el mismo id sustituye al que se muestra (el mensaje se
  actualiza mientras el usuario escribe), `Recall(id)` lo quita, y el usuario puede elegir **No volver a mostrar** («Don't
  show again»). Sin id, cada aviso se muestra y solo se puede cerrar. Un id tiene como mucho 100 caracteres.
- **No volver a mostrar.** La elección se guarda por usuario y por id: ese tipo de aviso deja de mostrársele en todas las
  empresas. En **My settings**, «Hidden notifications», ve la lista y puede deshacerlo.
- **Botones.** `NotificationAction.ShowRecord(texto)` abre el `Record` del aviso en la ficha de su tabla,
  `NotificationAction.OpenPage<TPage>(texto, filtros)` abre una lista con filtros o una ficha del registro, y
  `NotificationAction.Run<THandler>(texto)` ejecuta código de la extensión (abajo). `WithData(clave, valor)` guarda texto
  plano para el manejador; nunca se muestra.

### Botones que ejecutan código (`INotificationHandler`)

Un manejador es una clase que implementa `INotificationHandler`. Se ejecuta cuando el usuario pulsa su botón, después de
que la ficha escriba lo que ha tecleado el usuario: en su propia transacción, con los permisos del usuario más los permisos indirectos que declara la clase, y se crea con inyección de
dependencias como un servicio.

```csharp
public class RaiseBudgetToEstimates : INotificationHandler
{
    public const string NoticeId = "northwind.projects:estimates-over-budget";

    public async Task RunAsync(NotificationHandlerContext context)
    {
        if (await context.RecordAsync<Project>() is not { } project)
            return;
        project.BudgetHours = context.Data.Query<ProjectTask>().Where(t => t.ProjectCode == project.Code).Sum(t => t.EstimateHours);
    }
}
```

- `context.RecordAsync<T>()` vuelve a leer el registro del aviso, con seguimiento en la transacción del manejador (null
  si no tiene o ya no existe); `context.Data` es el `IDataContext` del manejador; `context.Notification.Data` tiene lo que
  el aviso guardó con `WithData`.
- Si el manejador lanza una excepción, no se guarda nada de lo que hizo y su error aparece en el aviso. Si funciona, el
  aviso desaparece, un mensaje dice que está hecho y la página se recarga.
- Un manejador cuya extensión ya no está instalada no se ejecuta (`DF0570`).
- Los manejadores van en `NotificationHandlers/` con el sufijo `.NotificationHandler.cs`
  ([Estructura del proyecto](create-extension.md#estructura-del-proyecto)).

## Notificaciones de usuario (`INotifications`)

`INotifications` se inyecta en acciones, triggers de página, suscriptores, servicios y trabajos. `SendAsync` escribe un
mensaje en la bandeja de un usuario y devuelve su número:

```csharp
[PageAction("Assign to…", Icon = Icon.UserPlus, Permission = "Modify")]
public async Task AssignTo(Ticket ticket, ActionContext<Ticket> context, INotifications notifications)
{
    var agent = await context.LookupAsync<AgentList, Agent>(new Dictionary<string, string> { [nameof(Agent.Active)] = "Yes" });
    if (agent is null) return;
    ticket.AgentCode = agent.Code;
    if (agent.UserCode is { } user && user != context.User.UserCode)
        await notifications.SendAsync(user, T("{0} assigned ticket #{1} to you: {2}", context.User.DisplayName, ticket.No, ticket.Subject), ticket, context.CancellationToken);
    context.Message(T("Assigned to {0}.", agent.Name));
}
```

- **Destinatario.** El código de un usuario de la plataforma, tal como lo guarda un campo `[UserCode]`. Un usuario que no
  existe falla con `DF0571`.
- **En la transacción de quien llama.** El mensaje es una fila que se escribe con el resto del trabajo: si el trabajo
  falla y se deshace, no se entrega. Cuando la transacción se confirma, la campana de todas las pestañas que el usuario
  tiene abiertas en el entorno se actualiza en el momento; un mensaje confirmado por otro proceso del servidor (un
  servidor de trabajos aparte, otra réplica) aparece en menos de un minuto.
- **Qué muestra al abrirlo.** `SendAsync(usuario, mensaje, registro)` abre el registro en su ficha. Con un
  `UserNotification`, `Page` elige la página: una lista con `Filters` (campo → filtro, como en su dirección) o una ficha
  del `Record`. Una página que no está instalada, una ficha sin un registro guardado o un filtro sobre un campo que la
  tabla de la página no tiene fallan con `DF0573`.
- **Textos.** `Message` tiene como mucho 500 caracteres y `Detail` como mucho 2.000 (`DF0572`). Se guardan tal cual:
  tradúcelos al idioma del destinatario si puede ser distinto del de quien envía.
- **Por entorno.** La bandeja es del entorno, no de la empresa: cada mensaje guarda la empresa desde la que se envió y se
  abre en esa empresa, cambiando a ella si hace falta.
- **Remitente.** El mensaje guarda quién lo envió: el código del usuario que actúa, el nombre de un cliente de la API, o
  nadie si es un trabajo que se ejecuta como el sistema.
- **Retención.** Un trabajo diario (`dotfoundry:notification-retention`, 2:00 UTC) borra los mensajes de más de
  `DotFoundry:Notifications:RetentionDays` días (90 por defecto; 0 los guarda todos; [Despliegue](../deployment.md)).

### La bandeja

La campana de la barra superior muestra el número de mensajes sin leer. Abre un panel a la derecha con los 50 últimos,
del más nuevo al más antiguo: cada uno con su mensaje, su detalle, cuándo se envió, quién lo envió y desde qué empresa.
**Open** lo marca como leído y abre su registro o su página; la marca de verificación lo marca como leído sin abrirlo, y
**Mark all as read** los marca todos.

## Pruebas

El kit de pruebas recoge los avisos que se muestran en una sesión y lee las bandejas
([Pruebas de extensiones](../extension-testing.md#notificaciones)):

```csharp
await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 15);
var notice = Assert.Single(session.Notifications);
await session.RunNotificationActionAsync(notice, "Raise the budget");

var inbox = await session.InboxAsync("EVA");
Assert.Equal("Ticket #12 is past its SLA: Printer down", inbox[0].Message);
```
