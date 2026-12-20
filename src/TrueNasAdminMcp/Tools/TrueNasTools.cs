using System.ComponentModel;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Tools;

[McpServerToolType]
public sealed class TrueNasTools
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly ITrueNasClient _client;
    private readonly TrueNasOptionsProvider _optionsProvider;
    private readonly ILogger<TrueNasTools> _logger;

    public TrueNasTools(ITrueNasClient client, TrueNasOptionsProvider options, ILogger<TrueNasTools> logger)
    {
        _client = client;
        _optionsProvider = options;
        _logger = logger;
    }

    private TrueNasOptions Options => _optionsProvider.Current;

    [McpServerTool(Name = "truenas_system_overview")]
    [Description("Gets a read-only overview of this TrueNAS server: system information, readiness, active alerts, and update status. Start here when assessing the machine.")]
    public async Task<string> GetSystemOverview(CancellationToken cancellationToken = default)
    {
        var overview = new Dictionary<string, JsonElement>
        {
            ["system"] = await ExecuteAsync("system.info", Array.Empty<JsonElement>(), true, cancellationToken).ConfigureAwait(false),
            ["ready"] = await ExecuteAsync("system.ready", Array.Empty<JsonElement>(), true, cancellationToken).ConfigureAwait(false),
            ["alerts"] = await ExecuteAsync("alert.list", Array.Empty<JsonElement>(), true, cancellationToken).ConfigureAwait(false),
            ["updates"] = await ExecuteAsync("update.status", Array.Empty<JsonElement>(), true, cancellationToken).ConfigureAwait(false)
        };
        return JsonOutput.Format(ToElement(overview), Options);
    }

    [McpServerTool(Name = "truenas_list_methods")]
    [Description("Discovers available public TrueNAS API methods and their documentation summaries. Use a search term such as 'pool.dataset', 'sharing.smb', 'app.', or 'user.' before calling an unfamiliar method.")]
    public async Task<string> ListMethods(
        [Description("Optional case-insensitive text used to filter method names and descriptions.")] string? search = null,
        [Description("Maximum methods to return, from 1 to 500.")] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 500)
        {
            throw new McpException("The method limit must be between 1 and 500.");
        }

        var methods = await ExecuteAsync("core.get_methods", Array.Empty<JsonElement>(), true, cancellationToken).ConfigureAwait(false);
        if (methods.ValueKind != JsonValueKind.Object)
        {
            return JsonOutput.Format(methods, Options);
        }

        var items = methods.EnumerateObject()
            .Select(property => new
            {
                name = property.Name,
                description = GetDescription(property.Value)
            })
            .Where(item => string.IsNullOrWhiteSpace(search) ||
                item.name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (item.description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(item => item.name, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();

        return JsonOutput.Format(ToElement(new { count = items.Length, methods = items }), Options);
    }

    [McpServerTool(Name = "truenas_query")]
    [Description("Runs a read-only TrueNAS *.query method with standard query filters and options. Example: method='pool.dataset.query', filtersJson=[[\"pool\",\"=\",\"tank\"]], optionsJson={\"select\":[\"id\",\"used\",\"available\"],\"limit\":50}. A result limit is enforced.")]
    public Task<string> Query(
        [Description("A public TrueNAS query method, ending in '.query'.")] string method,
        [Description("JSON array of TrueNAS query filters. Use [] for no filters.")] string filtersJson = "[]",
        [Description("JSON object of query options such as select, limit, offset, order_by, or count.")] string optionsJson = "{}",
        CancellationToken cancellationToken = default)
    {
        TrueNasMethod.Validate(method);
        if (!method.EndsWith(".query", StringComparison.Ordinal))
        {
            throw new McpException("truenas_query only accepts method names ending in '.query'. Use truenas_call for other read methods.");
        }

        var filters = ParseArray(filtersJson, "filtersJson");
        var options = ParseObject(optionsJson, "optionsJson");
        EnforceQueryLimit(options);
        return ExecuteAndFormatAsync(method, new[] { filters, ToElement(options) }, true, cancellationToken);
    }

    [McpServerTool(Name = "truenas_call")]
    [Description("Calls a public TrueNAS JSON-RPC API method for administration. parametersJson must be an array of positional arguments. Read methods need no confirmation. Set confirmed=true for a write ONLY after the user explicitly approves that exact operation and parameters. Job methods may return a job ID; use truenas_list_jobs to inspect progress. Use truenas_query for *.query methods. Authentication session, one-time secret generation, and HTTP file-transfer methods are blocked.")]
    public Task<string> Call(
        [Description("The exact public method discovered with truenas_list_methods, for example 'pool.dataset.create'.")] string method,
        [Description("JSON array of positional arguments matching the TrueNAS API schema, for example [{\"name\":\"tank/data\",\"type\":\"FILESYSTEM\"}]. Use [] for no arguments.")] string parametersJson = "[]",
        [Description("Confirms that the user explicitly authorized this exact state-changing operation and its parameters.")] bool confirmed = false,
        CancellationToken cancellationToken = default)
    {
        TrueNasMethod.Validate(method);
        if (method.EndsWith(".query", StringComparison.Ordinal))
        {
            throw new McpException("Use truenas_query for '.query' methods so filters and result limits are enforced.");
        }

        if (method.StartsWith("auth.login", StringComparison.Ordinal) ||
            method is "auth.logout" or "auth.terminate_session" or "auth.terminate_other_sessions")
        {
            throw new McpException("Authentication session methods are blocked because they would interfere with the server's TrueNAS connection.");
        }

        if (method is "auth.generate_token" or "auth.generate_onetime_password")
        {
            throw new McpException("One-time secret-generating methods are blocked because their bare secret results cannot be redacted safely. Use the TrueNAS UI for this operation.");
        }

        if (method is "core.download" or "core.job_download_logs" or "config.upload" or "filesystem.put" or
            "support.attach_ticket" or "update.file" or "update.manual" or "audit.download_report" or "vm.log_file_download")
        {
            throw new McpException($"Method '{method}' requires the TrueNAS HTTP upload/download flow and is not supported by this JSON-RPC-only MCP server. No job was started.");
        }

        var parameters = ParseArray(parametersJson, "parametersJson").EnumerateArray()
            .Select(element => element.Clone())
            .ToArray();
        return ExecuteAndFormatAsync(method, parameters, confirmed, cancellationToken);
    }

    [McpServerTool(Name = "truenas_list_jobs")]
    [Description("Lists TrueNAS background jobs, newest first. Use the numeric id from a mutating call to check state, progress, errors, and results.")]
    public Task<string> ListJobs(
        [Description("Maximum jobs to return, from 1 to 200.")] int limit = 20,
        [Description("When true, return only WAITING or RUNNING jobs.")] bool runningOnly = false,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 200)
        {
            throw new McpException("The job limit must be between 1 and 200.");
        }

        var filters = runningOnly
            ? ToElement(new[] { new object[] { "state", "in", new[] { "WAITING", "RUNNING" } } })
            : ToElement(Array.Empty<object>());
        var options = ToElement(new { limit, order_by = new[] { "-id" } });
        return ExecuteAndFormatAsync("core.get_jobs", new[] { filters, options }, true, cancellationToken);
    }

    [McpServerTool(Name = "truenas_create_snapshot")]
    [Description("Creates a ZFS snapshot using pool.snapshot.create. The dataset is a path such as 'tank/data' and the snapshot name excludes '@'. Requires explicit user confirmation unless write confirmations are disabled.")]
    public Task<string> CreateSnapshot(
        [Description("Dataset path, for example 'tank/data'.")] string dataset,
        [Description("Snapshot name without the dataset or '@', for example 'before-upgrade-2026-12-20'.")] string name,
        [Description("Also snapshot all child datasets.")] bool recursive = false,
        [Description("Confirms explicit user authorization for this exact snapshot.")] bool confirmed = false,
        CancellationToken cancellationToken = default)
    {
        ValidateDatasetAndSnapshot(dataset, name);
        var data = ToElement(new { dataset, name, recursive });
        return ExecuteAndFormatAsync("pool.snapshot.create", new[] { data }, confirmed, cancellationToken);
    }

    [McpServerTool(Name = "truenas_delete_snapshot")]
    [Description("Permanently deletes a ZFS snapshot. The id includes both dataset and name, for example 'tank/data@before-upgrade'. This can destroy the only recoverable copy of data. Requires explicit user confirmation unless write confirmations are disabled.")]
    public Task<string> DeleteSnapshot(
        [Description("Full snapshot ID in dataset@snapshot form.")] string snapshotId,
        [Description("Also delete identically named snapshots of child datasets.")] bool recursive = false,
        [Description("Request deferred destruction even while the snapshot has holds or clones.")] bool defer = false,
        [Description("Confirms explicit user authorization to permanently delete this exact snapshot.")] bool confirmed = false,
        CancellationToken cancellationToken = default)
    {
        var separator = snapshotId.IndexOf('@');
        if (separator <= 0 || separator == snapshotId.Length - 1 || snapshotId.IndexOf('@', separator + 1) >= 0)
        {
            throw new McpException("snapshotId must be in 'dataset@snapshot' form.");
        }

        ValidateDatasetAndSnapshot(snapshotId[..separator], snapshotId[(separator + 1)..]);
        var id = ToElement(snapshotId);
        var options = ToElement(new { recursive, defer });
        return ExecuteAndFormatAsync("pool.snapshot.delete", new[] { id, options }, confirmed, cancellationToken);
    }

    [McpServerTool(Name = "truenas_control_service")]
    [Description("Starts, stops, restarts, or reloads a TrueNAS system service and optionally changes its enable-on-boot setting. Examples of service names are 'smb', 'nfs', 'ssh', and 'docker'. This method is a TrueNAS background job. Requires explicit user confirmation unless write confirmations are disabled.")]
    public async Task<string> ControlService(
        [Description("START, STOP, RESTART, or RELOAD.")] string verb,
        [Description("TrueNAS service name; discover names with truenas_query method='service.query'.")] string service,
        [Description("Optional enable-on-boot setting applied before the service operation.")] bool? enableOnBoot = null,
        [Description("Confirms explicit user authorization for this exact service operation.")] bool confirmed = false,
        CancellationToken cancellationToken = default)
    {
        verb = verb.ToUpperInvariant();
        if (verb is not ("START" or "STOP" or "RESTART" or "RELOAD"))
        {
            throw new McpException("verb must be START, STOP, RESTART, or RELOAD.");
        }

        if (string.IsNullOrWhiteSpace(service) || service.Length > 100)
        {
            throw new McpException("A valid service name is required.");
        }

        if (enableOnBoot.HasValue)
        {
            EnsureWriteAllowed(confirmed);
            var name = ToElement(service);
            var update = ToElement(new { enable = enableOnBoot.Value });
            await ExecuteAsync("service.update", new[] { name, update }, confirmed, cancellationToken).ConfigureAwait(false);
        }

        var operation = ToElement(verb);
        var serviceName = ToElement(service);
        var options = ToElement(new { silent = false });
        var result = await ExecuteAsync("service.control", new[] { operation, serviceName, options }, confirmed, cancellationToken).ConfigureAwait(false);
        return JsonOutput.Format(result, Options);
    }

    [McpServerTool(Name = "truenas_control_app")]
    [Description("Starts, stops, or redeploys a TrueNAS application. Redeploy recreates application containers and can interrupt service. These methods are TrueNAS background jobs. Requires explicit user confirmation unless write confirmations are disabled.")]
    public Task<string> ControlApp(
        [Description("Exact installed app name; discover names with truenas_query method='app.query'.")] string appName,
        [Description("START, STOP, or REDEPLOY.")] string action,
        [Description("Confirms explicit user authorization for this exact app operation.")] bool confirmed = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(appName) || appName.Length > 100)
        {
            throw new McpException("A valid app name is required.");
        }

        action = action.ToUpperInvariant();
        var method = action switch
        {
            "START" => "app.start",
            "STOP" => "app.stop",
            "REDEPLOY" => "app.redeploy",
            _ => throw new McpException("action must be START, STOP, or REDEPLOY.")
        };

        return ExecuteAndFormatAsync(method, new[] { ToElement(appName) }, confirmed, cancellationToken);
    }

    private async Task<string> ExecuteAndFormatAsync(
        string method,
        JsonElement[] parameters,
        bool confirmed,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteAsync(method, parameters, confirmed, cancellationToken).ConfigureAwait(false);
        return JsonOutput.Format(result, Options);
    }

    private async Task<JsonElement> ExecuteAsync(
        string method,
        JsonElement[] parameters,
        bool confirmed,
        CancellationToken cancellationToken)
    {
        var isReadOnly = TrueNasMethod.IsReadOnly(method);
        if (!isReadOnly)
        {
            EnsureWriteAllowed(confirmed);
            _logger.LogWarning("Executing authorized TrueNAS write method {Method}.", method);
        }
        else
        {
            _logger.LogInformation("Executing TrueNAS read method {Method}.", method);
        }

        try
        {
            return await _client.CallAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TrueNasApiException or UnauthorizedAccessException or IOException or TimeoutException or WebSocketException)
        {
            _logger.LogError(exception, "TrueNAS call {Method} failed.", method);
            throw new McpException(exception.Message);
        }
    }

    private void EnsureWriteAllowed(bool confirmed)
    {
        if (Options.ReadOnly)
        {
            throw new McpException("This server is configured as read-only. Set TrueNas:ReadOnly=false to permit state-changing methods.");
        }

        if (Options.RequireConfirmationForWrites && !confirmed)
        {
            throw new McpException("Write confirmation required. Explain the exact operation and impact to the user, obtain explicit approval, then repeat the call with confirmed=true.");
        }
    }

    private static string? GetDescription(JsonElement method)
    {
        if (method.ValueKind != JsonValueKind.Object || !method.TryGetProperty("description", out var description))
        {
            return null;
        }

        var text = description.ValueKind == JsonValueKind.String ? description.GetString() : description.GetRawText();
        return text is null or { Length: <= 2000 } ? text : text[..2000];
    }

    private void EnforceQueryLimit(JsonObject options)
    {
        if (options["limit"] is null ||
            !int.TryParse(options["limit"]!.ToJsonString(), out var limit) ||
            limit <= 0 ||
            limit > Options.MaxQueryResults)
        {
            options["limit"] = Options.MaxQueryResults;
        }
    }

    private static JsonElement ParseArray(string json, string parameterName)
    {
        var element = ParseJson(json, parameterName);
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new McpException($"{parameterName} must contain a JSON array.");
        }

        return element;
    }

    private static JsonObject ParseObject(string json, string parameterName)
    {
        var element = ParseJson(json, parameterName);
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new McpException($"{parameterName} must contain a JSON object.");
        }

        return JsonNode.Parse(element.GetRawText())!.AsObject();
    }

    private static JsonElement ParseJson(string json, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 1_000_000)
        {
            throw new McpException($"{parameterName} must contain between 1 and 1,000,000 characters of JSON.");
        }

        try
        {
            return JsonElement.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new McpException($"{parameterName} is not valid JSON: {exception.Message}");
        }
    }

    private static void ValidateDatasetAndSnapshot(string dataset, string name)
    {
        if (string.IsNullOrWhiteSpace(dataset) || dataset.Length > 512 || dataset.StartsWith('/') || dataset.Contains('@'))
        {
            throw new McpException("dataset must be a valid dataset path such as 'tank/data', without a leading slash or '@'.");
        }

        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Contains('@') || name.Contains('/'))
        {
            throw new McpException("The snapshot name cannot be empty and cannot contain '@' or '/'.");
        }
    }

    private static JsonElement ToElement<T>(T value)
    {
        return JsonSerializer.SerializeToElement(value, SerializerOptions);
    }
}
