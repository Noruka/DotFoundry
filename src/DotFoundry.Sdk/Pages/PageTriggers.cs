using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Dialogs;
using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Lo que reciben los triggers de una página (03/12/2026, punto 3.2 del repaso): los datos, quién la usa, la hora, la
/// cancelación y las preguntas al usuario (<see cref="IUserDialogs"/>, también por <see cref="Dialogs"/>).
/// </summary>
public class PageContext(IDataContext data, ICurrentUser user, DateTimeOffset now, IUserDialogs dialogs, CancellationToken cancellationToken) : IUserDialogs
{
    /// <summary>Consultas y cambios. Si se guardan o se revierten depende del trigger (ver cada interfaz).</summary>
    public IDataContext Data { get; } = data;

    public ICurrentUser User { get; } = user;

    /// <summary>Ahora, del reloj de la plataforma, en UTC.</summary>
    public DateTimeOffset Now { get; } = now;

    /// <summary>La fecha de hoy.</summary>
    public DateOnly Today { get; } = DateOnly.FromDateTime(now.UtcDateTime);

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Las preguntas al usuario.</summary>
    public IUserDialogs Dialogs { get; } = dialogs;

    public bool GuiAllowed => Dialogs.GuiAllowed;

    public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => Dialogs.ConfirmAsync(question, defaultAnswer);

    public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null) => Dialogs.StrMenuAsync(options, defaultOption, instruction);

    public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum => Dialogs.StrMenuAsync(instruction, defaultValue);
}

/// <summary>
/// El contexto de <see cref="IOnOpenPage"/>: además de lo de <see cref="PageContext"/>, los filtros con los que se abre una
/// lista. <see cref="SetFilter{TEntity}"/> la limita sin que el usuario lo vea ni lo pueda quitar (solo las oportunidades del
/// comercial); <see cref="SetDefaultFilter{TEntity}"/> la abre filtrada, pero el filtro se ve en la columna y se quita.
/// En una ficha los filtros no se usan.
/// </summary>
public sealed class OpenPageContext(IDataContext data, ICurrentUser user, DateTimeOffset now, IUserDialogs dialogs, CancellationToken cancellationToken)
    : PageContext(data, user, now, dialogs, cancellationToken)
{
    private readonly List<PageFilter> _filters = [];

    /// <summary>Un filtro que el usuario no ve ni puede quitar, con la sintaxis de filtros (<c>"&gt;100"</c>, <c>"A*|B*"</c>).</summary>
    public void SetFilter<TEntity>(Expression<Func<TEntity, object?>> field, string filter) where TEntity : TableEntity
        => _filters.Add(new PageFilter(ExpressionHelper.Property(field).Name, filter, Hidden: true));

    /// <summary>
    /// Un filtro con el que la lista se abre, que el usuario ve y puede quitar. No se aplica si la dirección ya trae filtros o
    /// la lista vuelve como se dejó.
    /// </summary>
    public void SetDefaultFilter<TEntity>(Expression<Func<TEntity, object?>> field, string filter) where TEntity : TableEntity
        => _filters.Add(new PageFilter(ExpressionHelper.Property(field).Name, filter, Hidden: false));

    /// <summary>Los filtros pedidos, en orden.</summary>
    public IReadOnlyList<PageFilter> Filters => _filters;
}

/// <summary>Un filtro pedido por <see cref="IOnOpenPage"/>: el campo (nombre de propiedad), el texto del filtro y si está oculto.</summary>
public sealed record PageFilter(string Field, string Filter, bool Hidden);

/// <summary>
/// Al abrir la página (lista o ficha), una vez y antes de leer filas. Para fijar filtros (<see cref="OpenPageContext"/>),
/// preparar el estado de la página (<see cref="PageStateAttribute"/>) o negarse a abrir lanzando un error, que el usuario ve
/// en lugar de la página. Lo que escriba se confirma.
/// </summary>
public interface IOnOpenPage
{
    Task OnOpenPageAsync(OpenPageContext context);
}

/// <summary>
/// Al crear una fila nueva desde la página, antes de que el usuario escriba: rellena valores por defecto que dependen de
/// algo más que la tabla. <c>previous</c> es la fila de encima en una lista editable o una subpágina de líneas
/// (para copiar de ella la fecha o el tipo), null en una ficha. Lo que escriba en la base de datos se revierte: solo cuenta
/// lo que deja en <c>record</c>. Un error se enseña en la ficha o la fila.
/// </summary>
public interface IOnNewRecord<in TEntity> where TEntity : TableEntity
{
    Task OnNewRecordAsync(TEntity record, TEntity? previous, PageContext context);
}

/// <summary>
/// Al salir de la página dentro de la aplicación (Back, una miga, Ctrl+K, el inicio, atrás del navegador), después de
/// escribir lo pendiente: false deja al usuario en la página (por ejemplo, tras preguntarle con
/// <see cref="PageContext.ConfirmAsync"/>). No se llama al abrir una página hija desde esta ni al cerrar la pestaña. Lo que
/// escriba se confirma. <c>record</c> es la fila de la ficha o la seleccionada en la lista, o null.
/// </summary>
public interface IOnQueryClosePage<in TEntity> where TEntity : TableEntity
{
    Task<bool> OnQueryClosePageAsync(TEntity? record, PageContext context);
}

/// <summary>
/// Estado de la página (03/12/2026): una propiedad pública de la clase de la página que sobrevive entre llamadas. El runtime
/// crea una instancia nueva para cada trigger, acción, condición <c>Visible</c>/<c>Editable</c> o <c>IAfterGetRecord</c>; el
/// valor de estas propiedades se copia de una a otra mientras la página está abierta. Se guarda después de cada trigger y
/// cada acción de la página (no después de <c>IAfterGetRecord</c>, que calcula por fila) y vuelve a su valor inicial al
/// abrirse otra vez (<see cref="IOnOpenPage"/>). Para un valor por fila, <see cref="PageVariableAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class PageStateAttribute : Attribute;

/// <summary>
/// Las condiciones <c>Visible("Método")</c> y <c>Editable("Método")</c> de campos, grupos y subpáginas, y el estado que se
/// les pasa. Lo usan los constructores mientras se construye la página y el runtime al evaluar.
/// </summary>
internal static class PageConditions
{
    [ThreadStatic] private static Type? _building;

    /// <summary>La clase de página (o de extensión de página) cuyo <c>Build</c> corre en este hilo.</summary>
    internal static Type? Building => _building;

    /// <summary>Marca la clase cuyo <c>Build</c> va a correr; se cierra con <c>Dispose</c>.</summary>
    internal static IDisposable Enter(Type type)
    {
        var previous = _building;
        _building = type;
        return new Exit(previous);
    }

    private sealed class Exit(Type? previous) : IDisposable
    {
        public void Dispose() => _building = previous;
    }

    /// <summary>La clave del estado de <paramref name="type"/> guardado junto a una fila.</summary>
    internal static string StateKey(Type type) => "$state:" + type.FullName;

    /// <summary>
    /// Una condición por nombre de método de la clase que se está construyendo: <c>bool M()</c> o <c>bool M(T)</c>. Si el
    /// método no existe o no encaja, el compilador lo dice (<c>DF0203</c>) y aquí la condición deja ver y editar.
    /// </summary>
    internal static Func<object, bool> For(string method, string where)
    {
        var owner = _building ?? throw new InvalidOperationException($"{where}(\"{method}\") can only be used inside the Build of a page or a page extension.");
        return entity => Evaluate(owner, method, entity);
    }

    /// <summary>Busca el método de la condición: público o no, de instancia, que devuelve bool, sin parámetros o con la fila.</summary>
    internal static MethodInfo? Find(Type owner, string method, Type? entity)
        => owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name == method && m.ReturnType == typeof(bool) && !m.IsGenericMethodDefinition)
            .FirstOrDefault(m => m.GetParameters() is var p && (p.Length == 0 || (p.Length == 1 && entity is not null && p[0].ParameterType.IsAssignableFrom(entity))));

    internal static bool Evaluate(Type owner, string method, object entity)
    {
        var target = Find(owner, method, entity.GetType());
        if (target is null) return true;
        var instance = Activator.CreateInstance(owner)!;
        if (entity is TableEntity row) RestoreState(instance, row);
        try
        {
            return (bool)target.Invoke(instance, target.GetParameters().Length == 0 ? [] : [entity])!;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    /// <summary>Las propiedades <see cref="PageStateAttribute"/> de una clase de página.</summary>
    internal static IEnumerable<PropertyInfo> StateProperties(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<PageStateAttribute>() is not null && p.CanRead && p.CanWrite);

    /// <summary>Pone en <paramref name="instance"/> el estado guardado junto a la fila, si lo hay.</summary>
    internal static void RestoreState(object instance, TableEntity row)
    {
        if (row.PageVariable(StateKey(instance.GetType())) is IReadOnlyDictionary<string, object?> state)
            Restore(instance, state);
    }

    /// <summary>Pone el estado en la instancia (lo que no esté, se deja con su valor inicial).</summary>
    internal static void Restore(object instance, IReadOnlyDictionary<string, object?> state)
    {
        foreach (var property in StateProperties(instance.GetType()))
            if (state.TryGetValue(property.Name, out var value))
                property.SetValue(instance, value);
    }

    /// <summary>El estado de la instancia ahora.</summary>
    internal static Dictionary<string, object?> Capture(object instance)
        => StateProperties(instance.GetType()).ToDictionary(p => p.Name, p => p.GetValue(instance), StringComparer.Ordinal);
}
