namespace DotFoundry.Security;

/// <summary>
/// Security configuration (<c>Security</c> configuration section or <c>DOTFOUNDRY_*</c> variables, see
/// docs/despliegue.md).
/// </summary>
public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>
    /// Folder for the Data Protection keys (cookies, antiforgery, sign-in tickets) and the OpenIddict token signing and
    /// encryption certificates. In Docker it is a volume; without a value, Data Protection uses its default folder and
    /// OpenIddict uses development certificates.
    /// </summary>
    public string? KeysPath { get; set; }

    /// <summary>First administrator: created at startup if no user with that email exists.</summary>
    public AdminOptions Admin { get; set; } = new();

    public sealed class AdminOptions
    {
        public string? Email { get; set; }
        public string? Password { get; set; }
        public string? Name { get; set; }

        /// <summary>
        /// With external sign-in, the first administrator's identifier (<c>sub</c>) at the provider: links it without
        /// going through the email. Required if the provider does not verify emails.
        /// </summary>
        public string? Subject { get; set; }
    }
}
