using Hangfire;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Debugging;
using DotFoundry.Reporting;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Extensions.Development;
using DotFoundry.Runtime.Extensions.Symbols;
using DotFoundry.Runtime.Mcp;
using DotFoundry.Security;
using DotFoundry.Security.Endpoints;
using DotFoundry.Security.Services;
using DotFoundry.UI;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
// The host only includes the system parts: extensions (the samples live in the DotFoundry-samples repository)
// are installed from the Extensions page or a NuGet feed, like any other.
builder.AddDotFoundryPlatform(_ => { });
// Public URL and trusted proxies: DotFoundry:PublicUrl and DotFoundry:Proxy:KnownNetworks.
builder.AddDotFoundryPublicAddress();
// Users, roles and permissions; OpenIddict for M2M clients. Goes after the platform because it replaces its fixed user.
builder.AddDotFoundrySecurity();
builder.Services.AddDotFoundryUi();
// Reports: PDF with PDFsharp-MigraDoc and Excel with ClosedXML.
builder.Services.AddDotFoundryReporting();

var app = builder.Build();
// Content security policy and other security headers; registered first so they are written last.
app.UseDotFoundrySecurityHeaders();
app.UseForwardedHeaders();
app.UseDotFoundryPublicAddress();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseHttpsRedirection();
// Request language and region: user cookie, browser or DotFoundry:Culture.
app.UseDotFoundryLocalization();
// Environments in their own container are forwarded to it, and each environment's requests per minute are limited by
// its plan when quotas are on; the rest go on here.
app.UseDotFoundryEnvironmentGateway();
// Tenant and environment in the URL: the prefix is recognized before routing; URLs without it are redirected below.
app.UseDotFoundryEnvironmentAddress();
app.UseDotFoundryEmbedding();
app.UseRouting();
app.UseDotFoundrySecurity();
// Rate limits: public pages per IP address and API per client; after security, which identifies the client.
app.UseRateLimiter();
// After security: OpenIddict answers its own endpoints (/.well-known/…) first, which the pages' catch-all route
// would also match.
app.UseDotFoundryLegacyAddresses();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapDefaultEndpoints();
app.MapDotFoundrySecurity();
app.MapDotFoundrySession();
app.MapDotFoundryFiles();
DotFoundry.UI.Branding.Favicon.MapDotFoundryFavicon(app);
app.MapDotFoundryApi().RequireAuthorization(SecurityDefaults.ApiPolicy);
// The environment's MCP server: the API pages as tools for agents, with the same API client tokens.
app.MapDotFoundryMcp().RequireAuthorization(SecurityDefaults.ApiPolicy);
app.MapDotFoundrySymbolFeed().RequireAuthorization(SecurityDefaults.SymbolFeedPolicy);
// Live debugging in sandboxes: a WebSocket authenticated by the debug session's own token.
app.MapDotFoundryLiveDebugging();
// Publishing from the developer's machine to a sandbox (dotnet dotfoundry publish): a super administrator's developer token.
app.MapDotFoundryDeveloperPublish().RequireAuthorization(SecurityDefaults.DeveloperPolicy);
// Jobs dashboard: administrators only (the cookie redirects to sign-in), read-only outside development.
app.MapHangfireDashboard("/jobs", JobsDashboard.Options(readOnly: !app.Environment.IsDevelopment(), SecurityDefaults.StaffRoles))
    .RequireAuthorization(SecurityDefaults.AdministratorPolicy);
app.MapRazorComponents<DotFoundry.Host.Web.App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(DotFoundry.UI.Routes).Assembly);
app.Run();
