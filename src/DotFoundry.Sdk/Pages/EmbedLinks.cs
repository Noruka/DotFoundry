using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Enlaces para abrir una página incrustada en otra aplicación (13/11/2026):
/// una ficha con un registro o un diagrama filtrado, sin sesión. El enlace va firmado (no se puede cambiar el registro ni
/// el filtro), dura poco (<see cref="EmbedLinkDefaults.Lifetime"/>, como mucho <see cref="EmbedLinkDefaults.MaxLifetime"/>)
/// y solo vale en el entorno y la empresa de quien lo pide. Lo pide un cliente de la API (una acción <c>[ServiceEnabled]</c>
/// o un job que actúa por él); la página incrustada es de solo lectura y ve lo que dejan leer los roles de ese cliente.
/// Se pide por inyección, como <c>IFileStorage</c>.
/// </summary>
public interface IEmbedLinks
{
    /// <summary>La dirección absoluta de la ficha <typeparamref name="TPage"/> (<c>PageAccess.Embedded</c>) con el registro.</summary>
    string Create<TPage>(TableEntity record, TimeSpan? lifetime = null) where TPage : PageDefinition;

    /// <summary>
    /// La dirección absoluta del diagrama <typeparamref name="TPage"/> (<c>PageAccess.Embedded</c>) con estos filtros, por
    /// nombre de propiedad y con la sintaxis de filtros (<c>["DocumentNo"] = "D0001"</c>).
    /// </summary>
    string Create<TPage>(IReadOnlyDictionary<string, string> filters, TimeSpan? lifetime = null) where TPage : PageDefinition;
}

/// <summary>Duración de los enlaces incrustados.</summary>
public static class EmbedLinkDefaults
{
    /// <summary>Lo que dura un enlace si no se dice: 10 minutos.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>Lo más que puede durar: una hora.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(1);
}
