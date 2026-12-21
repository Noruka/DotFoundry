using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Security.Services;

namespace DotFoundry.Tests;

/// <summary>Rejected machine credentials per address: which requests count, the limit and the window.</summary>
public class CredentialThrottleTests
{
    [Fact]
    public void An_address_that_keeps_failing_is_refused_until_the_window_passes()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var throttle = new CredentialThrottle(clock);
        for (var i = 0; i < CredentialThrottle.MaxFailures - 1; i++)
            throttle.Failed("203.0.113.7");
        Assert.True(throttle.IsAllowed("203.0.113.7"));
        throttle.Failed("203.0.113.7");
        Assert.False(throttle.IsAllowed("203.0.113.7"));
        Assert.True(throttle.IsAllowed("203.0.113.8"));
        clock.Advance(CredentialThrottle.Window + TimeSpan.FromSeconds(1));
        Assert.True(throttle.IsAllowed("203.0.113.7"));
    }

    [Fact]
    public void Only_requests_with_credentials_count_and_only_rejections()
    {
        static HttpContext Request(string path, string? header = null, int status = 200)
        {
            var http = new DefaultHttpContext();
            http.Request.Path = path;
            if (header is not null) http.Request.Headers[header] = "x";
            http.Response.StatusCode = status;
            return http;
        }

        Assert.True(CredentialThrottle.CarriesCredentials(Request("/connect/token").Request));
        Assert.True(CredentialThrottle.CarriesCredentials(Request("/default/production/api/x", "Authorization").Request));
        Assert.True(CredentialThrottle.CarriesCredentials(Request("/default/production/customers", DotFoundry.Runtime.Debugging.DebugSessionService.HeaderName).Request));
        Assert.False(CredentialThrottle.CarriesCredentials(Request("/default/production/customers").Request));

        Assert.True(CredentialThrottle.Rejected(Request("/default/production/api/x", "Authorization", 401)));
        Assert.True(CredentialThrottle.Rejected(Request("/connect/token", status: 400)));
        Assert.False(CredentialThrottle.Rejected(Request("/default/production/api/x", "Authorization", 400)));
        Assert.False(CredentialThrottle.Rejected(Request("/default/production/api/x", "Authorization", 403)));
    }
}
