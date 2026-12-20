using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TrueNasAdminMcp.Nginx;

public sealed class NginxProxyManagerClient : INginxProxyManagerClient
{
    private readonly HttpClient _httpClient;

    public NginxProxyManagerClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<IReadOnlyList<NginxProxyHost>> GetProxyHostsAsync(
        string baseUrl,
        string identity,
        string secret,
        CancellationToken cancellationToken = default)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(baseUrl);
        try
        {
            var token = await AuthenticateAsync(normalizedBaseUrl, identity, secret, cancellationToken).ConfigureAwait(false);
            var (status, body) = await SendAsync(
                HttpMethod.Get,
                normalizedBaseUrl + "/api/nginx/proxy-hosts",
                token,
                null,
                cancellationToken).ConfigureAwait(false);

            if (status != HttpStatusCode.OK)
            {
                throw new NginxProxyManagerException(
                    $"Nginx Proxy Manager could not list proxy hosts (HTTP {(int)status}): {ExtractErrorMessage(body, "Check the admin account permissions.")}");
            }

            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new NginxProxyManagerException("Nginx Proxy Manager returned an unexpected proxy-host list.");
            }

            return document.RootElement.EnumerateArray()
                .Select(ParseProxyHost)
                .OrderBy(host => host.Id)
                .ToArray();
        }
        catch (NginxProxyManagerException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw WrapTransportException(normalizedBaseUrl, exception, cancellationToken);
        }
    }

    public async Task<NginxProxyHost> AddCustomLocationsAsync(
        string baseUrl,
        string identity,
        string secret,
        int proxyHostId,
        IReadOnlyList<NginxCustomLocation> locations,
        CancellationToken cancellationToken = default)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(baseUrl);
        if (proxyHostId <= 0)
        {
            throw new NginxProxyManagerException("Select a valid Nginx Proxy Manager proxy host.");
        }

        try
        {
            var token = await AuthenticateAsync(normalizedBaseUrl, identity, secret, cancellationToken).ConfigureAwait(false);
            var hostUrl = normalizedBaseUrl + "/api/nginx/proxy-hosts/" + proxyHostId.ToString(CultureInfo.InvariantCulture);
            var (getStatus, getBody) = await SendAsync(HttpMethod.Get, hostUrl, token, null, cancellationToken).ConfigureAwait(false);
            if (getStatus != HttpStatusCode.OK)
            {
                throw new NginxProxyManagerException(
                    $"Nginx Proxy Manager could not load proxy host {proxyHostId} (HTTP {(int)getStatus}): {ExtractErrorMessage(getBody, "The proxy host may have been removed.")}");
            }

            using var hostDocument = JsonDocument.Parse(getBody);
            var host = hostDocument.RootElement;
            if (host.ValueKind != JsonValueKind.Object)
            {
                throw new NginxProxyManagerException("Nginx Proxy Manager returned an unexpected proxy-host response.");
            }

            var existingLocations = BuildUpdatedLocations(host, locations);
            var payload = new JsonObject { ["locations"] = existingLocations };
            var (putStatus, putBody) = await SendAsync(HttpMethod.Put, hostUrl, token, payload.ToJsonString(), cancellationToken).ConfigureAwait(false);
            if (putStatus != HttpStatusCode.OK)
            {
                throw new NginxProxyManagerException(
                    $"Nginx Proxy Manager could not update proxy host {proxyHostId} (HTTP {(int)putStatus}): {ExtractErrorMessage(putBody, "Check the custom locations and try again.")}");
            }

            using var updatedDocument = JsonDocument.Parse(putBody);
            var updatedRoot = updatedDocument.RootElement;
            var updated = ParseProxyHost(updatedRoot);
            if (updated.NginxOnline == false)
            {
                var detail = string.IsNullOrWhiteSpace(updated.NginxError) ? "unknown Nginx configuration error" : updated.NginxError;
                throw new NginxProxyManagerException(
                    $"Nginx Proxy Manager saved proxy host {proxyHostId}, but Nginx rejected the configuration: {detail}");
            }

            if (updatedRoot.TryGetProperty("locations", out var updatedLocations) && updatedLocations.ValueKind == JsonValueKind.Array)
            {
                var updatedPaths = new HashSet<string>(updated.LocationPaths, StringComparer.Ordinal);
                foreach (var location in locations)
                {
                    if (!updatedPaths.Contains(location.Path))
                    {
                        throw new NginxProxyManagerException(
                            $"Nginx Proxy Manager did not confirm the {location.Path} custom location on proxy host {proxyHostId}.");
                    }
                }
            }

            return updated;
        }
        catch (NginxProxyManagerException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw WrapTransportException(normalizedBaseUrl, exception, cancellationToken);
        }
    }

    private async Task<string> AuthenticateAsync(
        string normalizedBaseUrl,
        string identity,
        string secret,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(identity) || string.IsNullOrEmpty(secret))
        {
            throw new NginxProxyManagerException("Enter the Nginx Proxy Manager admin email and password.");
        }

        var payload = new JsonObject
        {
            ["identity"] = identity,
            ["secret"] = secret
        };
        var (status, body) = await SendAsync(
            HttpMethod.Post,
            normalizedBaseUrl + "/api/tokens",
            null,
            payload.ToJsonString(),
            cancellationToken).ConfigureAwait(false);

        if (status != HttpStatusCode.OK)
        {
            var detail = ExtractErrorMessage(body, status == HttpStatusCode.Unauthorized
                ? "Check the Nginx Proxy Manager admin email and password."
                : "Check the Nginx Proxy Manager URL and admin account.");
            throw new NginxProxyManagerException($"Nginx Proxy Manager login failed (HTTP {(int)status}): {detail}");
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("token", out var tokenElement) &&
                tokenElement.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(tokenElement.GetString()))
            {
                return tokenElement.GetString()!;
            }

            if (root.TryGetProperty("challenge_token", out _))
            {
                throw new NginxProxyManagerException(
                    "This Nginx Proxy Manager account requires two-factor verification, which is not supported here. Use an account without 2FA or add the custom locations in the Nginx Proxy Manager UI.");
            }
        }

        throw new NginxProxyManagerException("Nginx Proxy Manager did not return an access token.");
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(
        HttpMethod method,
        string url,
        string? bearerToken,
        string? jsonBody,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(url));
        if (!string.IsNullOrEmpty(bearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    private static JsonArray BuildUpdatedLocations(JsonElement host, IReadOnlyList<NginxCustomLocation> locations)
    {
        var existing = new JsonArray();
        if (host.TryGetProperty("locations", out var existingElement) && existingElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var locationElement in existingElement.EnumerateArray())
            {
                var node = JsonNode.Parse(locationElement.GetRawText());
                if (node is not null)
                {
                    existing.Add(node);
                }
            }
        }

        var hostAccessListId = TryGetInt(host, "access_list_id") ?? 0;
        foreach (var location in locations)
        {
            int? replacedAccessListId = null;
            for (var index = existing.Count - 1; index >= 0; index--)
            {
                if (existing[index] is JsonObject existingObject &&
                    string.Equals(GetNodeString(existingObject["path"]), location.Path, StringComparison.Ordinal))
                {
                    replacedAccessListId ??= GetNodeInt(existingObject["access_list_id"]);
                    existing.RemoveAt(index);
                }
            }

            existing.Add(new JsonObject
            {
                ["path"] = location.Path,
                ["forward_scheme"] = location.ForwardScheme,
                ["forward_host"] = location.ForwardHost,
                ["forward_port"] = location.ForwardPort,
                ["forward_path"] = location.ForwardPath,
                ["advanced_config"] = location.AdvancedConfig,
                ["access_list_id"] = replacedAccessListId ?? hostAccessListId
            });
        }

        return existing;
    }

    private static NginxProxyHost ParseProxyHost(JsonElement host)
    {
        if (host.ValueKind != JsonValueKind.Object)
        {
            throw new NginxProxyManagerException("Nginx Proxy Manager returned an unexpected proxy-host entry.");
        }

        var id = TryGetInt(host, "id") ?? 0;
        var domains = new List<string>();
        if (host.TryGetProperty("domain_names", out var domainElement) && domainElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var domain in domainElement.EnumerateArray())
            {
                if (domain.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(domain.GetString()))
                {
                    domains.Add(domain.GetString()!);
                }
            }
        }

        var locationPaths = new List<string>();
        if (host.TryGetProperty("locations", out var locationsElement) && locationsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var location in locationsElement.EnumerateArray())
            {
                if (location.ValueKind == JsonValueKind.Object &&
                    location.TryGetProperty("path", out var pathElement) &&
                    pathElement.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(pathElement.GetString()))
                {
                    locationPaths.Add(pathElement.GetString()!);
                }
            }
        }

        bool? nginxOnline = null;
        string? nginxError = null;
        if (host.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            if (meta.TryGetProperty("nginx_online", out _))
            {
                nginxOnline = TryGetBool(meta, "nginx_online");
            }

            if (meta.TryGetProperty("nginx_err", out var errorElement) && errorElement.ValueKind == JsonValueKind.String)
            {
                var errorText = errorElement.GetString();
                nginxError = string.IsNullOrWhiteSpace(errorText) ? null : errorText;
            }
        }

        return new NginxProxyHost(
            id,
            domains,
            TryGetString(host, "forward_scheme") ?? "http",
            TryGetString(host, "forward_host") ?? string.Empty,
            TryGetInt(host, "forward_port") ?? 80,
            TryGetInt(host, "certificate_id") ?? 0,
            TryGetBool(host, "ssl_forced") ?? false,
            nginxOnline,
            nginxError,
            locationPaths);
    }

    private static string NormalizeBaseUrl(string baseUrl)
    {
        var trimmed = baseUrl?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new NginxProxyManagerException(
                "Enter an absolute http:// or https:// URL for the Nginx Proxy Manager admin interface, without credentials, a query string, or a fragment.");
        }

        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
    }

    private static NginxProxyManagerException WrapTransportException(string normalizedBaseUrl, Exception exception, CancellationToken cancellationToken)
    {
        var authority = new Uri(normalizedBaseUrl).GetLeftPart(UriPartial.Authority);
        if (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new NginxProxyManagerException($"The request to Nginx Proxy Manager at {authority} timed out. Verify the admin URL and that Nginx Proxy Manager is running.", exception);
        }

        if (exception is JsonException)
        {
            return new NginxProxyManagerException($"Nginx Proxy Manager at {authority} returned an unreadable response. Verify that the URL points to the Nginx Proxy Manager admin interface.", exception);
        }

        return new NginxProxyManagerException(
            $"Unable to connect to Nginx Proxy Manager at {authority}: {exception.Message}. Verify the admin URL is reachable from this app container.",
            exception);
    }

    private static string ExtractErrorMessage(string body, string fallback)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return fallback;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.Object &&
                        error.TryGetProperty("message", out var nestedMessage) &&
                        nestedMessage.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(nestedMessage.GetString()))
                    {
                        return nestedMessage.GetString()!;
                    }

                    if (error.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(error.GetString()))
                    {
                        return error.GetString()!;
                    }
                }

                if (root.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(message.GetString()))
                {
                    return message.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            // Fall back to the caller-provided hint when the server did not return JSON.
        }

        return fallback;
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static int? TryGetInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number))
        {
            return number;
        }

        return property.ValueKind == JsonValueKind.String &&
            int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static bool? TryGetBool(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when property.TryGetInt32(out var number) => number != 0,
            JsonValueKind.String when bool.TryParse(property.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    private static string? GetNodeString(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private static int? GetNodeInt(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }
}
