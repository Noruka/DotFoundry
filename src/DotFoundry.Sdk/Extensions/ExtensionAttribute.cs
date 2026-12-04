namespace DotFoundry.Extensions;

/// <summary>
/// Declara el ensamblado como extensión de la plataforma: su identidad, nombre y dependencias. El <paramref name="id"/>
/// coincide con el id del paquete NuGet. Cada extensión tiene su propio esquema en PostgreSQL, por defecto el id con los
/// puntos cambiados por guiones bajos (<c>acme.customers</c> → <c>acme_customers</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class ExtensionAttribute(string id) : Attribute
{
    public string Id { get; } = id;

    /// <summary>Nombre visible de la extensión; por defecto el id.</summary>
    public string? Name { get; init; }

    /// <summary>Esquema de PostgreSQL de sus tablas; por defecto el id en snake_case.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// Las extensiones de las que depende (además de la plataforma): su id y, si hace falta, la versión mínima con
    /// <c>"acme.customers&gt;=1.2"</c> (<see cref="ExtensionDependency"/>). Se comprueba al compilar el modelo (<c>DF0290</c>–<c>DF0292</c>),
    /// al validar e instalar un paquete y al arrancar.
    /// </summary>
    public string[] Dependencies { get; init; } = [];

    /// <summary>
    /// La clave del producto con el que se vende la extensión (<c>"helpdesk"</c>): la extensión pregunta al gestor
    /// de licencias por su propio producto. Texto libre: la plataforma no sabe quién lo licencia.
    /// Sin licenciamiento activo (lo normal en una instalación propia) se ignora; con él, el estado del producto en el
    /// entorno decide si la extensión se puede usar (<see cref="Licensing.IEntitlements"/>). Null: la extensión es libre.
    /// </summary>
    public string? LicenseProduct { get; init; }
}
