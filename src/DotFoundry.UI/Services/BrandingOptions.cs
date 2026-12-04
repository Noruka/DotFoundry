namespace DotFoundry.UI.Services;

/// <summary>
/// La marca de la aplicación que se construye con DotFoundry (sección <c>DotFoundry:Branding</c>; en un despliegue,
/// <c>DotFoundry__Branding__AppName</c>…; 25/11/2026): quien vende su app con DotFoundry pone aquí su nombre y la cabecera,
/// la pantalla de inicio de sesión y el título de la pestaña lo enseñan. «Made with DotFoundry» queda en el pie de las
/// pantallas de cuenta.
/// </summary>
public sealed class BrandingOptions
{
    public const string Section = "DotFoundry:Branding";

    /// <summary>Nombre de la aplicación en la cabecera y en el título del navegador.</summary>
    public string AppName { get; set; } = "DotFoundry";

    /// <summary>Línea pequeña bajo el nombre; vacía, no se pinta. Por defecto, «Platform» traducido.</summary>
    public string? Subtitle { get; set; }

    /// <summary>El icono de Lucide de DotFoundry.</summary>
    public const string DefaultIcon = "anvil";

    /// <summary>Icono de Lucide (nombre de <c>LucideIcon</c>) sobre el color primario del tema; también dibuja <c>/favicon.svg</c>.</summary>
    public string Icon { get; set; } = DefaultIcon;

    /// <summary>
    /// Icono propio de la pestaña (25/11/2026): dirección de un archivo <c>.svg</c>, <c>.png</c> o <c>.ico</c> (en el
    /// <c>wwwroot</c> del host, con barra delante, o una URL completa). Vacío, se dibuja con <see cref="Icon"/>.
    /// </summary>
    public string? Favicon { get; set; }

    /// <summary>Icono de 180×180 para la pantalla de inicio de iOS; vacío, el de <see cref="Favicon"/> o el de DotFoundry.</summary>
    public string? AppleTouchIcon { get; set; }

    /// <summary>Fondo del icono dibujado y color de la barra del navegador en el móvil: el primario del tema Ember.</summary>
    public string IconBackground { get; set; } = "#b45000";

    /// <summary>Color del trazo del icono dibujado: el texto sobre el primario del tema.</summary>
    public string IconForeground { get; set; } = "#fcfaf7";

    /// <summary>Si el icono es el de DotFoundry: solo entonces valen el <c>.ico</c> y los PNG que vienen hechos.</summary>
    public bool UsesDefaultIcon => string.Equals(Icon, DefaultIcon, StringComparison.OrdinalIgnoreCase)
        && string.Equals(IconBackground, "#b45000", StringComparison.OrdinalIgnoreCase)
        && string.Equals(IconForeground, "#fcfaf7", StringComparison.OrdinalIgnoreCase);
}
