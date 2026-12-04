using Hangfire;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api;
using DotFoundry.Reporting;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Security;
using DotFoundry.Security.Endpoints;
using DotFoundry.Security.Services;
using DotFoundry.UI;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
// El host solo trae lo del sistema (Shiruka, 25/11/2026): las extensiones (las de ejemplo están en el repositorio
// DotFoundry-samples) se instalan desde la página Extensions o una galería NuGet, como cualquier otra.
builder.AddDotFoundryPlatform(_ => { });
// La dirección pública y los proxies de confianza (03/12/2026): DotFoundry:PublicUrl y DotFoundry:Proxy:KnownNetworks.
builder.AddDotFoundryPublicAddress();
// Usuarios, roles y permisos; OpenIddict para clientes M2M. Va después de la plataforma porque sustituye su usuario fijo.
builder.AddDotFoundrySecurity();
#if DOTFOUNDRY_HUB
// Dynasoft Hub (24/11/2026): solo con DotFoundry__Identity__Mode=Hub; si no, todo sigue siendo local.
DotFoundry.Hub.HubServiceCollectionExtensions.AddDotFoundryHub(builder);
#endif
builder.Services.AddDotFoundryUi();
// Informes (13/11/2026): PDF con PDFsharp-MigraDoc y Excel con ClosedXML.
builder.Services.AddDotFoundryReporting();

var app = builder.Build();
// Política de contenido y demás cabeceras de seguridad (03/12/2026); la primera, para escribirse la última.
app.UseDotFoundrySecurityHeaders();
app.UseForwardedHeaders();
app.UseDotFoundryPublicAddress();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseHttpsRedirection();
// Idioma y región de la petición (punto 17): cookie del usuario, navegador o DotFoundry:Culture.
app.UseDotFoundryLocalization();
// Tenant y entorno en la dirección: el prefijo se reconoce antes de enrutar; las direcciones sin él redirigen más abajo.
app.UseDotFoundryEnvironmentAddress();
app.UseDotFoundryEmbedding();
app.UseRouting();
app.UseDotFoundrySecurity();
// Límites de peticiones: páginas públicas por dirección IP y API por cliente; después de la seguridad, que da el cliente.
app.UseRateLimiter();
// Después de la seguridad: OpenIddict responde antes sus propias direcciones (/.well-known/…), que la ruta comodín de
// las páginas también casaría.
app.UseDotFoundryLegacyAddresses();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapDefaultEndpoints();
app.MapDotFoundrySecurity();
app.MapDotFoundrySession();
app.MapDotFoundryFiles();
DotFoundry.UI.Branding.Favicon.MapDotFoundryFavicon(app);
#if DOTFOUNDRY_HUB
DotFoundry.Hub.HubServiceCollectionExtensions.MapDotFoundryHub(app);
#endif
app.MapDotFoundryApi().RequireAuthorization(SecurityDefaults.ApiPolicy);
// Panel de trabajos: solo administradores (la cookie manda a iniciar sesión) y de solo lectura fuera de desarrollo.
app.MapHangfireDashboard("/jobs", JobsDashboard.Options(readOnly: !app.Environment.IsDevelopment(), SecurityDefaults.StaffRoles))
    .RequireAuthorization(SecurityDefaults.AdministratorPolicy);
app.MapRazorComponents<DotFoundry.Host.Web.App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(DotFoundry.UI.Routes).Assembly);
app.Run();
