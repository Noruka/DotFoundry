using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// A token that lets one super administrator publish extensions to one sandbox environment from the command line
/// (<c>dotnet dotfoundry publish</c>), issued when they approve it in the browser. Only its SHA-256 hash is stored.
/// </summary>
[Table("developer_token", DataPerCompany = false), Caption("Developer Token")]
public class DeveloperToken : TableEntity
{
    [MaxLength(100), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>The user id in <c>dotfoundry_security.user</c>: the token acts as this person.</summary>
    [Field("user_id"), Caption("User Id")]
    public Guid UserId { get; set; }

    [MaxLength(100), Field("user_name"), Caption("User")]
    public string UserName { get; set; } = string.Empty;

    /// <summary>The organization (customer code) of the environment.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string CustomerCode { get; set; } = string.Empty;

    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The first characters of the token, to recognize it in the list.</summary>
    [MaxLength(20), Field("prefix"), Caption("Starts with")]
    public string Prefix { get; set; } = string.Empty;

    /// <summary>SHA-256 of the token, lowercase hex.</summary>
    [MaxLength(64), Field("token_hash"), Caption("Token Hash")]
    public string TokenHash { get; set; } = string.Empty;

    [Field("expires_at"), Caption("Expires")]
    public DateTimeOffset ExpiresAt { get; set; }

    [Field("last_used_at"), Caption("Last used")]
    public DateTimeOffset? LastUsedAt { get; set; }

    /// <summary>
    /// The public key (ECDSA P-256, SubjectPublicKeyInfo in base64) of the computer the token was issued to: every request
    /// with the token carries a proof signed with its private key, so the token alone is not enough.
    /// </summary>
    [MaxLength(200), Field("public_key"), Caption("Public key")]
    public string? PublicKey { get; set; }
}
