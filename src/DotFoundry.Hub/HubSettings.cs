namespace DotFoundry.Hub;

/// <summary>
/// <c>DotFoundry:Hub</c> section: what DotFoundry needs from the Hub besides the SDK's <c>Hub</c> section. It holds
/// no URLs or client id: the SDK finds the Hub, its authority and its project through
/// Discovery, and the web client id is requested from the Hub by application name.
/// </summary>
public sealed class HubSettings
{
    public const string Section = "DotFoundry:Hub";

    /// <summary>The product used if there is no <c>Hub:ProductKey</c> or <c>DotFoundry:Licensing:BaseProduct</c>.</summary>
    public const string DefaultProduct = "dotfoundry";

    /// <summary>
    /// The name of the DotFoundry web application in the Hub (Blazor Server with a secret, registered manually in the
    /// product). <c>IHubApplications</c> supplies its client id; the secret goes in <see cref="ClientSecret"/>.
    /// </summary>
    public string WebApplication { get; set; } = "DotFoundry Web";

    /// <summary>The web application secret (user-secrets locally, a secret variable in deployment).</summary>
    public string? ClientSecret { get; set; }

    /// <summary>The scopes the web requests at sign-in, in addition to the Hub project's audience scope.</summary>
    public string[] Scopes { get; set; } = ["openid", "profile", "email"];

    /// <summary>The event type of an environment heartbeat; empty means <c>{base product}.environment</c>.</summary>
    public string? EnvironmentEventType { get; set; }

    /// <summary>Where the Hub webhooks are received.</summary>
    public string WebhooksPath { get; set; } = "/hub/webhooks";

    /// <summary>How long a person's organizations read from the Hub are cached in memory.</summary>
    public TimeSpan OrganizationCache { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The scope that makes the access token carry the Hub project's audience.</summary>
    public static string ProjectAudienceScope(string projectId) => $"urn:zitadel:iam:org:project:id:{projectId}:aud";

    /// <summary>The heartbeat type for a base product.</summary>
    public string EventTypeFor(string product) => string.IsNullOrWhiteSpace(EnvironmentEventType) ? $"{product}.environment" : EnvironmentEventType;
}

/// <summary>The claims the Hub puts in its tokens.</summary>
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
