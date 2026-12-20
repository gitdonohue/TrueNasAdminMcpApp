using System.Net;
using System.Text;
using System.Text.Json;
using TrueNasAdminMcp.Nginx;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class NginxProxyManagerClientTests
{
    [Fact]
    public async Task AddCustomLocationsAsync_PreservesOtherLocationsAndReplacesMcpPaths()
    {
        const string existingHost = """
            {
              "id": 7,
              "domain_names": ["apps.example.com"],
              "forward_scheme": "http",
              "forward_host": "192.168.1.10",
              "forward_port": 3000,
              "access_list_id": 2,
              "certificate_id": 4,
              "ssl_forced": true,
              "locations": [
                {
                  "id": 1,
                  "path": "/other",
                  "forward_scheme": "http",
                  "forward_host": "10.0.0.5",
                  "forward_port": 1234,
                  "forward_path": "/x",
                  "advanced_config": "",
                  "access_list_id": 0
                },
                {
                  "id": 2,
                  "path": "/mcp",
                  "forward_scheme": "http",
                  "forward_host": "10.0.0.9",
                  "forward_port": 9999,
                  "forward_path": "",
                  "advanced_config": "",
                  "access_list_id": 3
                }
              ],
              "meta": { "nginx_online": true, "nginx_err": null }
            }
            """;
        const string updatedHost = """
            {
              "id": 7,
              "domain_names": ["apps.example.com"],
              "forward_scheme": "http",
              "forward_host": "192.168.1.10",
              "forward_port": 3000,
              "access_list_id": 2,
              "certificate_id": 4,
              "ssl_forced": true,
              "locations": [
                { "path": "/other", "forward_scheme": "http", "forward_host": "10.0.0.5", "forward_port": 1234 },
                { "path": "/mcp", "forward_scheme": "http", "forward_host": "127.0.0.1", "forward_port": 8082 },
                { "path": "/mcp-admin", "forward_scheme": "http", "forward_host": "127.0.0.1", "forward_port": 8083 }
              ],
              "meta": { "nginx_online": true, "nginx_err": null }
            }
            """;
        var handler = new RecordingHandler((request, _) =>
        {
            return (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("POST", "/api/tokens") => JsonResponse("""{"token":"npm-token","expires":"2030-01-01T00:00:00.000Z"}"""),
                ("GET", "/api/nginx/proxy-hosts/7") => JsonResponse(existingHost),
                ("PUT", "/api/nginx/proxy-hosts/7") => JsonResponse(updatedHost),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        using var httpClient = new HttpClient(handler);
        var client = new NginxProxyManagerClient(httpClient);
        var locations = new[]
        {
            new NginxCustomLocation("/mcp", "http", "127.0.0.1", 8082, string.Empty, "proxy_buffering off;"),
            new NginxCustomLocation("/mcp-admin", "http", "127.0.0.1", 8083, string.Empty, "proxy_buffering off;")
        };

        var updated = await client.AddCustomLocationsAsync(
            "http://npm.local:81/",
            "admin@example.com",
            "npm-secret",
            7,
            locations,
            TestContext.Current.CancellationToken);

        Assert.Equal(7, updated.Id);
        Assert.Equal("apps.example.com", updated.PrimaryDomain);
        Assert.Equal("https", updated.ExternalScheme);
        Assert.Equal(new[] { "/other", "/mcp", "/mcp-admin" }, updated.LocationPaths);
        Assert.True(updated.NginxOnline);

        var login = Assert.Single(handler.Requests, request => request.Path == "/api/tokens");
        Assert.Equal(HttpMethod.Post, login.Method);
        Assert.Contains("\"identity\":\"admin@example.com\"", login.Body, StringComparison.Ordinal);
        Assert.Contains("\"secret\":\"npm-secret\"", login.Body, StringComparison.Ordinal);
        Assert.Null(login.Authorization);

        var getHost = Assert.Single(handler.Requests, request => request.Path == "/api/nginx/proxy-hosts/7" && request.Method == HttpMethod.Get);
        Assert.Equal("Bearer npm-token", getHost.Authorization);

        var put = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Put);
        Assert.Equal("Bearer npm-token", put.Authorization);
        using var putDocument = JsonDocument.Parse(put.Body);
        var putLocations = putDocument.RootElement.GetProperty("locations").EnumerateArray().ToArray();
        Assert.Equal(3, putLocations.Length);
        Assert.Contains(putLocations, location => location.GetProperty("path").GetString() == "/other" && location.GetProperty("forward_port").GetInt32() == 1234);

        var mcp = Assert.Single(putLocations, location => location.GetProperty("path").GetString() == "/mcp");
        Assert.Equal("http", mcp.GetProperty("forward_scheme").GetString());
        Assert.Equal("127.0.0.1", mcp.GetProperty("forward_host").GetString());
        Assert.Equal(8082, mcp.GetProperty("forward_port").GetInt32());
        Assert.Equal(3, mcp.GetProperty("access_list_id").GetInt32());
        Assert.Contains("proxy_buffering off", mcp.GetProperty("advanced_config").GetString(), StringComparison.Ordinal);

        var admin = Assert.Single(putLocations, location => location.GetProperty("path").GetString() == "/mcp-admin");
        Assert.Equal(8083, admin.GetProperty("forward_port").GetInt32());
        Assert.Equal(2, admin.GetProperty("access_list_id").GetInt32());
    }

    [Fact]
    public async Task AddCustomLocationsAsync_WhenNginxRejectsConfiguration_Throws()
    {
        const string host = """
            {
              "id": 7,
              "domain_names": ["apps.example.com"],
              "forward_scheme": "http",
              "forward_host": "192.168.1.10",
              "forward_port": 3000,
              "locations": [],
              "meta": { "nginx_online": false, "nginx_err": "nginx: configuration file test failed" }
            }
            """;
        const string updatedHost = """
            {
              "id": 7,
              "domain_names": ["apps.example.com"],
              "forward_scheme": "http",
              "forward_host": "192.168.1.10",
              "forward_port": 3000,
              "locations": [
                { "path": "/mcp", "forward_scheme": "http", "forward_host": "127.0.0.1", "forward_port": 8082 },
                { "path": "/mcp-admin", "forward_scheme": "http", "forward_host": "127.0.0.1", "forward_port": 8083 }
              ],
              "meta": { "nginx_online": false, "nginx_err": "nginx: configuration file test failed" }
            }
            """;
        var handler = new RecordingHandler((request, _) =>
        {
            return (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("POST", "/api/tokens") => JsonResponse("""{"token":"npm-token","expires":"2030-01-01T00:00:00.000Z"}"""),
                ("GET", "/api/nginx/proxy-hosts/7") => JsonResponse(host),
                ("PUT", "/api/nginx/proxy-hosts/7") => JsonResponse(updatedHost),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        using var httpClient = new HttpClient(handler);
        var client = new NginxProxyManagerClient(httpClient);

        var exception = await Assert.ThrowsAsync<NginxProxyManagerException>(() =>
            client.AddCustomLocationsAsync(
                "http://npm.local:81",
                "admin@example.com",
                "npm-secret",
                7,
                new[]
                {
                    new NginxCustomLocation("/mcp", "http", "127.0.0.1", 8082, string.Empty, string.Empty),
                    new NginxCustomLocation("/mcp-admin", "http", "127.0.0.1", 8083, string.Empty, string.Empty)
                },
                TestContext.Current.CancellationToken));

        Assert.Contains("rejected the configuration", exception.Message, StringComparison.Ordinal);
        Assert.Contains("configuration file test failed", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetProxyHostsAsync_ReturnsHostSummariesAndSendsBearerToken()
    {
        const string hosts = """
            [
              {
                "id": 9,
                "domain_names": ["second.example.com"],
                "forward_scheme": "https",
                "forward_host": "10.0.0.9",
                "forward_port": 8443,
                "certificate_id": 0,
                "ssl_forced": false,
                "locations": [{ "path": "/mcp" }],
                "meta": { "nginx_online": true, "nginx_err": null }
              },
              {
                "id": 3,
                "domain_names": ["first.example.com", "alias.example.com"],
                "forward_scheme": "http",
                "forward_host": "10.0.0.3",
                "forward_port": 8080,
                "certificate_id": 12,
                "ssl_forced": false,
                "locations": [],
                "meta": { "nginx_online": true, "nginx_err": null }
              }
            ]
            """;
        var handler = new RecordingHandler((request, _) =>
        {
            return (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("POST", "/api/tokens") => JsonResponse("""{"token":"npm-token","expires":"2030-01-01T00:00:00.000Z"}"""),
                ("GET", "/api/nginx/proxy-hosts") => JsonResponse(hosts),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        using var httpClient = new HttpClient(handler);
        var client = new NginxProxyManagerClient(httpClient);

        var result = await client.GetProxyHostsAsync(
            "http://npm.local:81",
            "admin@example.com",
            "npm-secret",
            TestContext.Current.CancellationToken);

        Assert.Equal(new[] { 3, 9 }, result.Select(host => host.Id));
        Assert.Equal(new[] { "first.example.com", "alias.example.com" }, result[0].DomainNames);
        Assert.Equal("https", result[0].ExternalScheme);
        Assert.Equal("http", result[1].ExternalScheme);
        Assert.Equal(new[] { "/mcp" }, result[1].LocationPaths);
        var listRequest = Assert.Single(handler.Requests, request => request.Path == "/api/nginx/proxy-hosts");
        Assert.Equal("Bearer npm-token", listRequest.Authorization);
    }

    [Fact]
    public async Task GetProxyHostsAsync_WhenTwoFactorChallenge_ExplainsUnsupportedLogin()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            return (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("POST", "/api/tokens") => JsonResponse("""{"challenge_token":"challenge"}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        using var httpClient = new HttpClient(handler);
        var client = new NginxProxyManagerClient(httpClient);

        var exception = await Assert.ThrowsAsync<NginxProxyManagerException>(() =>
            client.GetProxyHostsAsync(
                "http://npm.local:81",
                "admin@example.com",
                "npm-secret",
                TestContext.Current.CancellationToken));

        Assert.Contains("two-factor", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetProxyHostsAsync_WhenLoginFails_ReportsServerMessageWithoutSecret()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            return (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("POST", "/api/tokens") => JsonResponse("""{"error":{"message":"Invalid email or password"}}""", HttpStatusCode.Unauthorized),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        using var httpClient = new HttpClient(handler);
        var client = new NginxProxyManagerClient(httpClient);

        var exception = await Assert.ThrowsAsync<NginxProxyManagerException>(() =>
            client.GetProxyHostsAsync(
                "http://npm.local:81",
                "admin@example.com",
                "super-secret-password",
                TestContext.Current.CancellationToken));

        Assert.Contains("Invalid email or password", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-password", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetProxyHostsAsync_RejectsInvalidBaseUrl()
    {
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK));
        using var httpClient = new HttpClient(handler);
        var client = new NginxProxyManagerClient(httpClient);

        var exception = await Assert.ThrowsAsync<NginxProxyManagerException>(() =>
            client.GetProxyHostsAsync("ftp://npm.local", "admin@example.com", "npm-secret", TestContext.Current.CancellationToken));

        Assert.Contains("http:// or https://", exception.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private sealed record RecordedRequest(HttpMethod Method, string Path, string? Authorization, string Body);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;

        public RecordingHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!.AbsolutePath,
                request.Headers.Authorization?.ToString(),
                body));
            return _responder(request, body);
        }
    }
}
