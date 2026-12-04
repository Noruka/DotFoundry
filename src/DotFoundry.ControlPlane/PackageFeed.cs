using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// Una galería de paquetes NuGet de la que se instalan extensiones (03/12/2026): nuget.org o un feed privado con
/// credenciales (Azure DevOps Artifacts, GitHub Packages…). Es de la plataforma: sin organización la ven todos los entornos;
/// con organización, solo los entornos de esa organización. La contraseña o el token se guardan cifrados con Data
/// Protection y nunca se devuelven a la interfaz.
/// </summary>
[Table("package_feed", DataPerCompany = false), Caption("Package Feed")]
public class PackageFeed : TableEntity
{
    /// <summary>Nombre único en la plataforma (<c>nuget.org</c>, <c>dynasoft</c>): es el origen que se guarda en cada paquete instalado desde ella.</summary>
    [Key, MaxLength(50), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>El índice de servicios de NuGet v3 (<c>…/v3/index.json</c>).</summary>
    [MaxLength(500), Field("url"), Caption("Address")]
    public string Url { get; set; } = string.Empty;

    /// <summary>La organización que la usa; vacía, todas.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string? CustomerCode { get; set; }

    [Field("enabled"), Caption("Enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>El usuario de la autenticación básica; con un token de Azure DevOps vale cualquiera que no esté vacío.</summary>
    [MaxLength(200), Field("user_name"), Caption("User name")]
    public string? UserName { get; set; }

    /// <summary>La contraseña o el token, cifrado (Data Protection). Vacío, la galería es pública.</summary>
    [Field("protected_secret"), Caption("Secret")]
    public string? ProtectedSecret { get; set; }

    /// <summary>
    /// Lo que se busca en la galería para listar extensiones (sintaxis de búsqueda de NuGet: <c>tags:dotfoundry-extension</c>).
    /// Vacío, todos los paquetes del feed (lo normal en un feed privado). De lo encontrado solo se ofrecen los que dependen de DotFoundry.Sdk.
    /// </summary>
    [MaxLength(200), Field("search_query"), Caption("Search")]
    public string? SearchQuery { get; set; }

    [Field("include_prerelease"), Caption("Include prerelease")]
    public bool IncludePrerelease { get; set; }

    public override void OnInsert()
    {
        TestField(Name, nameof(Name));
        TestField(Url, nameof(Url));
    }
}
