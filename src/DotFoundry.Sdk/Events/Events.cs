using DotFoundry.Tables;

namespace DotFoundry.Events;

/// <summary>Los eventos de tabla que publica la plataforma y a los que se suscribe un <see cref="EventSubscriberAttribute"/>.</summary>
public enum TableEvent
{
    /// <summary>Antes de insertar, después de <c>OnInsert</c> de la propia tabla; la fila aún se puede cambiar.</summary>
    OnBeforeInsert,
    /// <summary>Después de insertar, dentro de la misma transacción.</summary>
    OnAfterInsert,
    OnBeforeModify,
    OnAfterModify,
    OnBeforeDelete,
    OnAfterDelete,
    /// <summary>Después de que el usuario cambie un campo en la ficha y la tabla lo haya validado (<c>OnValidate</c>). El suscriptor recibe el nombre del campo.</summary>
    OnAfterValidate,
    /// <summary>
    /// Con el valor nuevo ya asignado, antes de <c>OnValidate</c> de la tabla (03/12/2026). Un suscriptor que lanza rechaza el
    /// cambio: el campo recupera su valor y el error sale junto a él. Recibe el nombre del campo como <c>OnAfterValidate</c>.
    /// </summary>
    OnBeforeValidate,
    /// <summary>
    /// Antes de renombrar una fila (cambiar su clave; 03/12/2026), con la clave nueva ya puesta en la fila; la anterior se lee con
    /// <see cref="IDataContext.OriginalAsync{TEntity}"/>. Un suscriptor que lanza impide el cambio.
    /// </summary>
    OnBeforeRename,
    /// <summary>Después de renombrar, dentro de la misma transacción: las filas que la referenciaban ya llevan la clave nueva.</summary>
    OnAfterRename,
}

/// <summary>Cuándo corre un suscriptor de una acción de página (03/12/2026).</summary>
public enum ActionEvent
{
    /// <summary>Antes del método de la acción, ya comprobados el permiso y la disponibilidad. Puede sustituirla con <see cref="HandledEvent.Handled"/>.</summary>
    OnBefore,
    /// <summary>Después del método de la acción (también si un suscriptor la sustituyó), antes de confirmar.</summary>
    OnAfter,
}

/// <summary>
/// Un evento que un suscriptor puede dar por resuelto (03/12/2026): pone <see cref="Handled"/> a <c>true</c> y el
/// despachador no llama a los siguientes suscriptores; el publicador lo mira para no hacer lo suyo. Es una clase para que
/// el publicador vea lo que cambian los suscriptores.
/// <code>
/// var e = new OnBeforeCalcDiscount { Line = line };
/// await events.PublishAsync(e);
/// if (!e.Handled) e.Discount = StandardDiscount(line);
/// </code>
/// </summary>
public abstract class HandledEvent : IIntegrationEvent
{
    public bool Handled { get; set; }
}

/// <summary>
/// Lo que recibe un suscriptor de una acción de página (<see cref="ActionEvent"/>): la página, la acción y
/// <see cref="HandledEvent.Handled"/>. En <see cref="ActionEvent.OnBefore"/>, marcarlo sustituye la acción: su método no
/// corre, los suscriptores <see cref="ActionEvent.OnAfter"/> sí.
/// </summary>
public sealed class PageActionEvent(Type pageType, string actionName, ActionEvent when) : HandledEvent
{
    public Type PageType { get; } = pageType;
    public string ActionName { get; } = actionName;
    public ActionEvent When { get; } = when;
}

/// <summary>
/// Marca un método como suscriptor de un evento. El método es público, de instancia
/// (la clase se crea por inyección de dependencias en cada evento) o estático, devuelve <c>void</c>, <c>Task</c> o
/// <c>ValueTask</c>, y recibe en el orden que quiera: la fila (del tipo de la tabla, o <see cref="TableEntity"/>), el
/// objeto del evento (<see cref="IIntegrationEvent"/>), <c>string fieldName</c> en <see cref="TableEvent.OnAfterValidate"/>,
/// <see cref="IDataContext"/>, <c>ICurrentUser</c>, <c>CancellationToken</c> o cualquier servicio registrado por una
/// extensión. Corre dentro de la transacción del publicador: si lanza, se revierte todo y el error llega al usuario.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = true)]
public sealed class EventSubscriberAttribute : Attribute
{
    /// <summary>Suscribe un evento de tabla.</summary>
    public EventSubscriberAttribute(Type tableType, TableEvent tableEvent)
    {
        TableType = tableType;
        Event = tableEvent;
    }

    /// <summary>Suscribe un evento de integración: el tipo del evento es el del parámetro <see cref="IIntegrationEvent"/> del método.</summary>
    public EventSubscriberAttribute() { }

    /// <summary>
    /// Suscribe una acción de página (03/12/2026): <c>[EventSubscriber(typeof(CustomerCard), nameof(CustomerCard.Block), ActionEvent.OnBefore)]</c>.
    /// Vale para las acciones de la página y las que le añade una clase con <c>[ExtendsPage]</c> de cualquier extensión. El
    /// método recibe, en el orden que quiera, lo mismo que la acción (la fila, <c>IQueryable&lt;T&gt;</c> con la selección,
    /// <c>ActionContext&lt;T&gt;</c>, <c>IDataContext</c>, <c>ICurrentUser</c>, <c>CancellationToken</c>, servicios) y
    /// <see cref="PageActionEvent"/>. Corre en la transacción de la acción.
    /// </summary>
    public EventSubscriberAttribute(Type pageType, string actionName, ActionEvent actionEvent)
    {
        PageType = pageType;
        ActionName = actionName;
        ActionEvent = actionEvent;
    }

    public Type? TableType { get; }
    public TableEvent? Event { get; }

    /// <summary>La página de la acción suscrita, o null.</summary>
    public Type? PageType { get; }

    /// <summary>El nombre del método de la acción suscrita (<c>nameof</c>), o null.</summary>
    public string? ActionName { get; }

    /// <summary>Antes o después de la acción suscrita, o null.</summary>
    public ActionEvent? ActionEvent { get; }

    /// <summary>En <see cref="TableEvent.OnBeforeValidate"/> y <see cref="TableEvent.OnAfterValidate"/>, solo cuando cambia este campo (nombre de la propiedad); null, cualquiera.</summary>
    public string? Field { get; init; }
}

/// <summary>
/// Un evento de integración propio de una extensión: un record o clase con los datos
/// que ve el suscriptor. El publicador lo lanza con <see cref="IEventPublisher.PublishAsync{TEvent}"/>; los suscriptores de
/// cualquier extensión instalada lo reciben en orden de dependencias y dentro de la misma transacción.
/// </summary>
public interface IIntegrationEvent
{
}

/// <summary>Publica eventos de integración. Se recibe por inyección en acciones, suscriptores, jobs y servicios.</summary>
public interface IEventPublisher
{
    /// <summary>
    /// Llama a los suscriptores del evento, uno a uno, en la transacción actual. Con un <see cref="HandledEvent"/>, se
    /// detiene en el primero que lo marca como resuelto.
    /// </summary>
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent;
}

/// <summary>
/// Se publica al terminar «Copy company» (20/11/2026): los datos de
/// <see cref="Source"/> ya están en <see cref="Target"/> (en su misma transacción). Los pasos de instalación por empresa
/// no se ejecutan en una copia; un suscriptor ajusta lo suyo aquí (vaciar un contador, quitar algo que no debe copiarse).
/// Se suscribe con <c>[EventSubscriber] Task M(CompanyCopied e, IDataContext data)</c>; <c>data</c> trabaja en la empresa nueva.
/// </summary>
public sealed record CompanyCopied(string Source, string Target) : IIntegrationEvent;
