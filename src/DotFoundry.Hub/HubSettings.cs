namespace DotFoundry.Hub;

/// <summary>
/// Sección <c>DotFoundry:Hub</c>: lo que DotFoundry necesita del Hub además de la sección <c>Hub</c> del SDK. Desde la guía
/// del Hub (26/11/2026) no lleva direcciones ni client id: el SDK encuentra el Hub, su autoridad y su proyecto por el
/// Discovery, y el client id de la web se pide al Hub por el nombre de la aplicación.
/// </summary>
public sealed class HubSettings
{
    public const string Section = "DotFoundry:Hub";

    /// <summary>El producto que se usa si no hay <c>Hub:ProductKey</c> ni <c>DotFoundry:Licensing:BaseProduct</c>.</summary>
    public const string DefaultProduct = "dotfoundry";

    /// <summary>
    /// El nombre de la aplicación web de DotFoundry en el Hub (Blazor Server con secreto, dada de alta a mano en el
    /// producto). Su client id lo da <c>IHubApplications</c>; el secreto va en <see cref="ClientSecret"/>.
    /// </summary>
    public string WebApplication { get; set; } = "DotFoundry Web";

    /// <summary>El secreto de la aplicación web (user-secrets en local, variable secreta en el despliegue).</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Los ámbitos que pide la web al iniciar sesión, además del de la audiencia del proyecto del Hub.</summary>
    public string[] Scopes { get; set; } = ["openid", "profile", "email"];

    /// <summary>El tipo de evento del latido de un entorno; vacío, <c>{producto base}.environment</c>.</summary>
    public string? EnvironmentEventType { get; set; }

    /// <summary>Dónde recibe los avisos del Hub.</summary>
    public string WebhooksPath { get; set; } = "/hub/webhooks";

    /// <summary>Lo que se guardan en memoria las organizaciones de una persona leídas del Hub.</summary>
    public TimeSpan OrganizationCache { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>El ámbito que hace que el token de acceso lleve la audiencia del proyecto del Hub.</summary>
    public static string ProjectAudienceScope(string projectId) => $"urn:zitadel:iam:org:project:id:{projectId}:aud";

    /// <summary>El tipo del latido para un producto base.</summary>
    public string EventTypeFor(string product) => string.IsNullOrWhiteSpace(EnvironmentEventType) ? $"{product}.environment" : EnvironmentEventType;
}

/// <summary>Los claims que pone el Hub en sus tokens.</summary>
public static class HubClaims
{
    public const string Subject = "sub";
    public const string Email = "email";
    public const string EmailVerified = "email_verified";
    public const string Name = "name";
    public const string Organization = "org";
    public const string OrganizationRole = "org_role";
    public const string Licenses = "licenses";
}
