namespace DotFoundry.Security;

/// <summary>
/// Configuración de la seguridad (sección <c>Security</c> de la configuración o variables <c>DOTFOUNDRY_*</c>, ver
/// docs/despliegue.md).
/// </summary>
public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>
    /// Carpeta donde se guardan las claves de Data Protection (cookies, antiforgery, tickets de inicio de sesión) y
    /// los certificados de firma y cifrado de los tokens de OpenIddict. En Docker es un volumen; sin valor, Data
    /// Protection usa su carpeta por defecto y OpenIddict certificados de desarrollo.
    /// </summary>
    public string? KeysPath { get; set; }

    /// <summary>Primer administrador: se crea al arrancar si no existe ningún usuario con ese correo.</summary>
    public AdminOptions Admin { get; set; } = new();

    public sealed class AdminOptions
    {
        public string? Email { get; set; }
        public string? Password { get; set; }
        public string? Name { get; set; }

        /// <summary>
        /// Con inicio de sesión externo, el identificador (<c>sub</c>) del primer administrador en el proveedor: lo enlaza
        /// sin pasar por el correo (auditoría S-15, 03/12/2026). Hace falta si el proveedor no verifica correos.
        /// </summary>
        public string? Subject { get; set; }
    }
}
