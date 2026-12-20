using System.Collections.Concurrent;
using System.Text.Json;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Tests;

public sealed class FakeTrueNasClient : ITrueNasClient
{
    private readonly ConcurrentQueue<ApiCall> _calls = new();

    public IReadOnlyCollection<ApiCall> Calls => _calls.ToArray();

    public Func<string, JsonElement[], JsonElement>? Handler { get; set; }

    public Task<JsonElement> CallAsync(string method, JsonElement[] parameters, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _calls.Enqueue(new ApiCall(method, parameters));
        var result = Handler?.Invoke(method, parameters) ?? DefaultResult(method);
        return Task.FromResult(result);
    }

    private static JsonElement DefaultResult(string method)
    {
        return method switch
        {
            "system.info" => JsonElement.Parse("{\"hostname\":\"nas-test\",\"version\":\"TrueNAS-25.10\"}"),
            "system.ready" => JsonElement.Parse("true"),
            "alert.list" => JsonElement.Parse("[]"),
            "update.status" => JsonElement.Parse("{\"status\":\"UP_TO_DATE\"}"),
            "core.get_methods" => JsonElement.Parse("{\"pool.query\":{\"description\":\"Query pools\"},\"user.create\":{\"description\":\"Create a user\"}}"),
            _ => JsonElement.Parse("[]")
        };
    }
}

public sealed record ApiCall(string Method, JsonElement[] Parameters);
