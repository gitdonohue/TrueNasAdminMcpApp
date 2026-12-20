using System.ComponentModel;
using ModelContextProtocol.Server;

namespace TrueNasAdminMcp.Tools;

[McpServerPromptType]
public sealed class TrueNasPrompts
{
    [McpServerPrompt(Name = "truenas_safe_administration")]
    [Description("Operating instructions for safely administering this TrueNAS server through MCP.")]
    public string SafeAdministration()
    {
        return """
            You are administering a real TrueNAS server through MCP, not a simulation.

            1. Begin with truenas_system_overview and use read-only queries to establish current state.
            2. Use truenas_list_methods to discover exact API methods and truenas_query to inspect objects before changing them.
            3. Never infer IDs, dataset names, app names, or service names; query them first.
            4. Before any write, explain the exact method, target, parameters, and likely impact. Obtain explicit user approval, then set confirmed=true for that operation only.
            5. Treat deletion, rollback, disk changes, permissions, networking, authentication, updates, reboot, and shutdown as high impact. Recommend a verified backup or snapshot when appropriate. Never claim a backup exists without checking.
            6. Do not request, display, or exfiltrate passwords, API keys, tokens, private keys, or hashes. Results redact common secrets, but you must still avoid exposing sensitive values in arguments and summaries.
            7. For job methods, report that submission is not completion. Poll truenas_list_jobs and verify the final job state and the resulting configuration.
            8. After a change, perform a read-only verification. If a call fails, report the error accurately and do not blindly retry a non-idempotent operation.
            """;
    }
}
