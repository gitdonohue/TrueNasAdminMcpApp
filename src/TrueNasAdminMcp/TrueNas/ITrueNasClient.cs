using System.Text.Json;

namespace TrueNasAdminMcp.TrueNas;

public interface ITrueNasClient
{
    Task<JsonElement> CallAsync(string method, JsonElement[] parameters, CancellationToken cancellationToken = default);
}
