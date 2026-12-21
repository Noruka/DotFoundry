# Eventos

[English](../../sdk/events.md) · **Español**

Los eventos permiten que el código reaccione a lo que pasa en otro sitio sin cambiarlo: cuando se inserta, modifica,
borra o valida una fila de una tabla, cuando se ejecuta una acción de página o cuando otra extensión publica un evento de
integración. Un suscriptor es un método con `[EventSubscriber]`; se ejecuta en la misma transacción que lo que lanzó el
evento, así que lanzar una excepción lo deshace todo. Una regla que pertenece a la propia tabla va en sus ganchos
([Acceso a datos](data-access.md)).

```csharp
public class CustomerEvents
{
    [EventSubscriber<Customer>(TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithVehicles(Customer customer, IDataContext data)
    {
        if (data.Query<Vehicle>().Any(v => v.CustomerNo == customer.No))
            throw new PlatformException($"Customer {customer.No} still has vehicles.");
    }

    [EventSubscriber<Customer>(TableEvent.OnAfterValidate, Field = nameof(CustomerFleet.FleetDiscount))]
    public void RequireManager(Customer customer) { /* al aceptar el valor en la ficha */ }
}

public sealed record VehicleRetired(string Plate) : IIntegrationEvent;

public class VehicleRetiredHandler
{
    [EventSubscriber] public void OnRetired(VehicleRetired retired, IDataContext data) { /* … */ }
}
```

- **Eventos de tabla** (`TableEvent`): `OnBeforeInsert/Modify/Delete` corren dentro de `SaveChanges`, después de los
  ganchos propios de la fila y antes de escribir; `OnAfterInsert/Modify/Delete`, después de escribir, en la misma
  transacción (lo que cambien se guarda también; si los suscriptores «después» siguen cambiando filas tras 10 vueltas
  seguidas, la transacción se deshace con `DF0380`, para que dos suscriptores que se disparan entre sí no la cuelguen). `OnAfterValidate` corre cuando la ficha acepta un valor
  (pasan sus [reglas de validación](validations.md)), con `Field` para un campo concreto (propio o de una extensión). Un
  suscriptor que lanza revierte todo y su mensaje llega al usuario. Suscribirse a `TableEntity` escucha todas las tablas.
- **Eventos de integración**: un `record` que implementa `IIntegrationEvent`, publicado con `IEventPublisher.PublishAsync`
  (inyectable en acciones, jobs, suscriptores y servicios); los suscriptores lo reciben en la misma transacción.
- **Firma** (`DF0052`): método público de una clase concreta (o estático) que devuelve `void`, `Task` o `ValueTask`;
  parámetros en cualquier orden: la fila (el tipo de la tabla o una base), el evento, `string` (nombre del campo en
  `OnBeforeValidate` y `OnAfterValidate`), `IDataContext`, `ICurrentUser`, `CancellationToken` y cualquier servicio (propio
  o de la plataforma). La clase se instancia por inyección cada vez.

## Antes de validar un campo (`OnBeforeValidate`) y validar desde código

`TableEvent.OnBeforeValidate` corre con el valor nuevo ya asignado y antes de las reglas de la tabla; con `Field` se
limita a un campo, como `OnAfterValidate`. El orden completo al validar es: asignar el valor, suscriptores de
`OnBeforeValidate`, las reglas de la tabla, de sus extensiones y de la página, las reacciones `OnChange`, suscriptores de
`OnAfterValidate` y las reacciones de la página ([Reglas de validación](validations.md#al-cambiar-un-campo)). Si
cualquiera lanza, el
campo recupera su valor anterior y el error sale junto a él. Lo usan la ficha, la lista editable, la API, la planificación,
Excel y el código:

```csharp
[EventSubscriber<Customer>(TableEvent.OnBeforeValidate, Field = nameof(Customer.CreditLimit))]
public async Task CheckLimit(Customer customer, IDataContext data)
{
    if (customer.CreditLimit > 100_000 && !await data.Query<Manager>().AnyAsync())
        throw new FieldValidationException(nameof(Customer.CreditLimit), T("Only a manager can set a limit over 100,000."));
}

// Desde el código, el mismo camino que la ficha, en la transacción de quien llama:
await data.ValidateAsync(customer, c => c.CreditLimit, 5000m);
```

`data.ValidateAsync(fila, x => x.Campo, valor)` comprueba el tipo del valor al compilar y aplica antes las propiedades del
campo (`[MaxLength]`, `[NotBlank]`, mínimos y máximos, decimales) y la comprobación de los campos de usuario. Sin él, asignar
la propiedad no ejecuta nada.

## Eventos de acción

Una extensión se engancha a una acción de página de otra, propia de la página o añadida con `[ExtendsPage]`:

```csharp
public class CustomerCardActions
{
    [EventSubscriber<CustomerCard>(nameof(CustomerCard.ToggleBlocked), ActionEvent.OnBefore)]
    public void WarnAboutVehicles(Customer customer, ActionContext<Customer> context, IDataContext data)
    {
        if (customer.Blocked) return;
        var vehicles = data.Query<Vehicle>().Count(v => v.CustomerNo == customer.No);
        if (vehicles > 0) context.Message(T("{0} vehicle(s) of {1} will be released.", vehicles, customer.Name));
    }
}
```

- El suscriptor recibe, en el orden que quiera, lo mismo que la acción (la fila, `IQueryable<T>` con la selección,
  `ActionContext<T>`, `IDataContext`, `ICurrentUser`, `CancellationToken`, servicios) y `PageActionEvent`, con la página,
  el nombre de la acción y `Handled`. Una página que no está instalada, una acción que no existe en ella o un parámetro que
  no se puede dar es `DF0190`.
- Orden en `PageActionRunner`: permiso, `Enabled`/`Visible`, suscriptores `OnBefore`, el método de la acción, suscriptores
  `OnAfter` y la confirmación. Todo en la misma transacción, también desde la API (`[ServiceEnabled]`); un suscriptor que
  lanza revierte todo.
- Un `OnBefore` que pone `e.Handled = true` **sustituye la acción**: su método no corre, los siguientes `OnBefore`
  tampoco, y los `OnAfter` sí (con `Handled` a `true`).
- Sin suscriptores no cuesta nada: los metadatos ya dicen quién escucha cada acción.

## Eventos que se pueden resolver (`HandledEvent`)

Un evento de integración que hereda de `HandledEvent` lleva `Handled`. El primer suscriptor que lo pone a `true` corta la
cadena: el despachador no llama a los siguientes y el publicador lo mira para no hacer lo suyo. Es una clase, no un
`record struct`, para que el publicador vea lo que cambian los suscriptores.

```csharp
public sealed class OnBeforeCalcDiscount : HandledEvent
{
    public required SalesLine Line { get; init; }
    public decimal Discount { get; set; }
}

var e = new OnBeforeCalcDiscount { Line = line };
await events.PublishAsync(e);
if (!e.Handled) e.Discount = StandardDiscount(line);

[EventSubscriber]
public void VipDiscount(OnBeforeCalcDiscount e)
{
    if (e.Line.CustomerGroup != "VIP") return;
    e.Discount = 15;
    e.Handled = true;
}
```

Los eventos de tabla y `OnBeforeValidate` no tienen `Handled`: ahí se rechaza lanzando.

## Suscriptores aislados

Un suscriptor cuyo trabajo no debe parar al usuario, como avisar a otro sistema o actualizar una estadística, se ejecuta
aislado:

```csharp
[EventSubscriber<Customer>(TableEvent.OnAfterModify, Isolated = true)]
public async Task UpdateStatistics(Customer customer, IDataContext data)
{
    var stats = await data.Query<CustomerStats>().FirstOrDefaultAsync(s => s.CustomerNo == customer.No);
    if (stats is not null) stats.LastChange = DateTime.UtcNow;
}
```

- Se ejecuta protegido ([Errores y trabajo protegido](protected-work-errors.md#trabajo-protegido-tryrunasync)): si lanza
  una excepción, lo que hizo se deshace, el fallo se escribe en el log como aviso con `DF0603`, el suscriptor y su
  extensión, y el guardado o la acción que lanzó el evento sigue. Una cancelación y un fallo pasajero de la base de datos
  se siguen propagando.
- Se permite en `OnAfterInsert`, `OnAfterModify`, `OnAfterDelete`, `OnAfterRename`, `ActionEvent.OnAfter` y los eventos
  de integración. En los eventos "antes" y en `OnAfterValidate` lanzar una excepción es la forma de rechazar de un
  suscriptor, así que `Isolated` ahí no compila (`DF0600`).
- Al insertar, modificar y borrar, los suscriptores aislados se ejecutan después de los demás, cuando ya están escritos el guardado y
  lo que cambiaron los otros suscriptores "después". Lo que cambian se guarda en una ronda más, dentro del mismo límite de
  10 rondas (`DF0380`).
- Sigue ejecutándose en la transacción de quien lo llama: si quien lo llama falla después, el trabajo del suscriptor se
  deshace con él.
