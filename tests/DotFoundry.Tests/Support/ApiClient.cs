using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Api;

namespace DotFoundry.Tests.Support;

/// <summary>Una respuesta de la API en las pruebas: estado, texto y cabeceras.</summary>
public sealed record ApiResponse(int Status, string Text, IHeaderDictionary Headers)
{
    public JsonElement Json => JsonDocument.Parse(Text).RootElement;
}

/// <summary>
/// Llama a <see cref="ApiService"/> como lo haría el host (<c>/{tenant}/production/api/{ruta}/…</c>) sin servidor HTTP: un
/// <see cref="DefaultHttpContext"/> por petición, con su propio ámbito de servicios.
/// </summary>
public static class ApiClient
{
    public const string Route = "northwind/crm/v1.0";

    public static async Task<ApiResponse> SendAsync(ServiceProvider provider, string method, string path, object? body = null, string? ifMatch = null,
        string tenant = "default", ClaimsPrincipal? user = null, IDictionary<string, string>? headers = null, string? contentType = "application/json")
    {
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        if (user is not null) http.User = user;
        var query = path.IndexOf('?');
        var resource = query < 0 ? path : path[..query];
        http.Request.Method = method;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("erp.test");
        http.Request.Path = $"/{tenant}/production/api/{Route}/{resource}";
        if (query >= 0) http.Request.QueryString = new QueryString(path[query..]);
        if (body is not null)
        {
            if (contentType is not null) http.Request.ContentType = contentType;
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body as string ?? JsonSerializer.Serialize(body)));
        }
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            http.Request.Headers[name] = value;
        var output = new MemoryStream();
        http.Response.Body = output;
        var parts = Route.Split('/');
        await scope.ServiceProvider.GetRequiredService<ApiService>().HandleAsync(http, tenant, "production", parts[0], parts[1], parts[2], resource);
        return new ApiResponse(http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.Headers);
    }

    /// <summary>La empresa <c>Main</c> como tramo de dirección: <c>companies({id})</c>.</summary>
    public static async Task<string> MainCompanyAsync(ServiceProvider provider)
    {
        var companies = await SendAsync(provider, "GET", "companies");
        var main = companies.Json.GetProperty("value").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Main");
        return $"companies({main.GetProperty("id").GetString()})";
    }

    /// <summary>Cuántas filas tiene un conjunto (con un filtro opcional).</summary>
    public static async Task<int> CountAsync(ServiceProvider provider, string set, string? filter = null)
    {
        var response = await SendAsync(provider, "GET", $"{set}?$count=true&$top=0{(filter is null ? "" : "&$filter=" + filter)}");
        return response.Json.GetProperty("@odata.count").GetInt32();
    }
}
