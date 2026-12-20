# TrueNAS Admin MCP

A C# 11 / ASP.NET Core application that lets an MCP-compatible LLM administer the TrueNAS SCALE machine on which the app runs. It exposes an authenticated **Streamable HTTP MCP endpoint** and connects to TrueNAS through the supported **JSON-RPC 2.0 WebSocket API** (`/api/current`), not the deprecated REST API.

- Container image: `ghcr.io/gitdonohue/truenas-admin-mcp`
- MCP endpoint: `http(s)://HOST:PORT/mcp`
- Runtime: .NET 10, with the project language version pinned to C# 11
- Platforms: `linux/amd64` and `linux/arm64`

> **High-impact service:** a full-admin TrueNAS API key can delete data, change access controls, disrupt networking, and reboot the server. Keep this app on a trusted LAN or VPN, use least-privilege credentials where possible, and do not expose the unencrypted HTTP endpoint to the internet.

## Features

- Stateless Streamable HTTP transport using the official MCP C# SDK.
- Separate secrets for MCP client authentication and the upstream TrueNAS connection.
- Administrator web UI for hashed, expiring, revocable MCP keys and persistent activity monitoring.
- Persistent, multiplexed TrueNAS WebSocket connection with timeouts and automatic reconnection on the next call after a disconnect.
- Read-only discovery/query tools plus unrestricted public TrueNAS API calls for full administration.
- Write confirmation and optional server-enforced read-only mode.
- Purpose-built tools for snapshots, jobs, services, and TrueNAS apps.
- Secret redaction, bounded query/result sizes, request-size limits, rate limiting, and host filtering.
- Native HTTPS or loopback-only HTTP for a local TLS proxy, health probes, non-root container, and hardened Compose settings.
- Unit tests and an authenticated MCP protocol integration test.

## MCP tools

| Tool | Purpose |
| --- | --- |
| `truenas_system_overview` | System information, readiness, alerts, and update status |
| `truenas_list_methods` | Discover and search public TrueNAS API methods |
| `truenas_query` | Run bounded, read-only `*.query` methods with filters/options |
| `truenas_call` | Call supported public non-query administration methods with positional JSON arguments |
| `truenas_list_jobs` | Inspect all or currently running background jobs |
| `truenas_create_snapshot` | Create a dataset or recursive ZFS snapshot |
| `truenas_delete_snapshot` | Delete a specific snapshot, with optional recursive/deferred behavior |
| `truenas_control_service` | Start/stop/restart/reload a service and optionally set enable-on-boot |
| `truenas_control_app` | Start, stop, or redeploy an installed app |

The `truenas_safe_administration` prompt gives the model a read-before-write workflow and explicit safety instructions.

### TrueNAS compatibility

The app targets TrueNAS SCALE **25.04 and later** and the versioned `wss://HOST/api/current` endpoint. It authenticates with `auth.login_ex` using `API_KEY_PLAIN`, falling back to the legacy API-key method only when `auth.login_ex` does not exist. TLS is required by default because `API_KEY_PLAIN` sends the key through the encrypted connection. TrueNAS 26+ SCRAM authentication is not currently implemented.

Use API versions/method schemas appropriate to the NAS release. `truenas_list_methods` reads the method catalog from the target machine rather than relying on a hard-coded API version.

## Deploy on TrueNAS SCALE (recommended HTTPS)

### 1. Create credentials and secret files

1. In TrueNAS, create or select a dedicated user with only the roles this integration needs. Full arbitrary administration requires corresponding write privileges; monitoring can use a read-only administrator role.
2. Create a user-linked API key from **Credentials / API Keys** (the exact menu varies by SCALE release), and copy it immediately.
3. Generate an independent MCP bearer token, for example:

   ```bash
   openssl rand -base64 48
   ```

   Do not reuse the TrueNAS API key as the MCP token.
4. On a persistent dataset, create `secrets/mcp_token` and `secrets/truenas_api_key` containing the respective values. See [`deploy/README.md`](deploy/README.md) for the expected layout. Restrict both files to container UID `1000` with no group/other access (mode `0400` where host ACLs permit).
5. Create a **passwordless** PKCS#12/PFX server certificate whose SAN matches the MCP DNS name. Store it as `tls/server.pfx` beside `secrets/` and restrict it to UID `1000` as well; it contains a private key. A passwordless PFX avoids storing a PFX password in Compose.

### 2. Install the custom app

1. Open **Apps → Discover Apps → Custom App → Install via YAML**.
2. Copy [`deploy/truenas-app.yaml`](deploy/truenas-app.yaml) into the custom configuration. The identical `deploy/truenas-app-https.yaml` name is also retained for convenience.
3. Replace every `CHANGE_ME` value, including the pool, certificate/secret paths, NAS address, and public hosts. The application deliberately refuses known credential placeholders.
4. Set `TrueNas__Uri` to the NAS's **actual IP or DNS name**, not `localhost` (that would be the container itself).
5. Set `AllowedHosts` to a semicolon-separated list of the exact names/IPs clients will use in the MCP URL, without schemes or ports. Include both DNS and IP if both will be used.
6. Save and start the app. Kestrel serves HTTPS directly; no reverse proxy is required.

The MCP URL is then `https://DNS_NAME:8443/mcp`.

### 3. Connect an MCP client

Configuration varies by client. The common remote-server shape is:

```json
{
  "mcpServers": {
    "truenas": {
      "url": "https://DNS_NAME:8443/mcp",
      "headers": {
        "Authorization": "Bearer YOUR_LONG_RANDOM_MCP_TOKEN"
      }
    }
  }
}
```

This server uses a pre-shared bearer token, not an OAuth login flow; enable static/custom HTTP headers in the client.

## Web key management and activity monitoring

Open `https://DNS_NAME:8443/Admin/Keys` and sign in with an **administrator** bearer key. The original `Mcp__BearerToken`/`Mcp__BearerTokenFile` value is the bootstrap administrator and remains available for recovery. Client-only keys can call MCP but cannot sign into the web interface.

The **Keys** view can:

- Generate cryptographically random `tmcp_` tokens for MCP clients or administrators.
- Set optional expiration from 1 to 3650 days and revoke managed keys immediately.
- Show each new token once; only its SHA-256 hash and prefix are persisted.
- Display creation, expiration, last-use, role, and status metadata.

The **Activity** view provides searchable, filterable history for MCP requests, administrator sign-ins, and key-management operations, with optional 30-second refresh. It records timestamps, key identity, source IP, MCP/tool/target method, HTTP result, and duration. Request arguments, results, bearer tokens, and TrueNAS secrets are not recorded. Revoking an administrator key also invalidates its existing web sessions; rotating the bootstrap key invalidates bootstrap web sessions.

Persistence is stored in `Mcp__DataDirectory` (`/data` in the supplied containers):

- `keys.json` — managed key hashes and metadata; protect and back up this file.
- `activity.jsonl` — bounded activity history, compacted periodically to the configured retention.

The supplied manifests mount a persistent host dataset at `/data`, writable only by container UID `1000`. Do not make this directory publicly readable or writable. The default history limit is 5000 events.

### HTTP only behind a local TLS reverse proxy

If a reverse proxy on the same NAS terminates TLS, use [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml). Its container port is bound **only to `127.0.0.1`** and is not reachable from the LAN. Configure the proxy to preserve the `Authorization` and `Host` headers, send `X-Forwarded-For` and `X-Forwarded-Proto`, and support long-lived streaming responses without buffering. Forwarding headers are trusted only from loopback proxies. Do not republish port 8080 on another interface: the bearer token and administrative traffic would otherwise cross the network unencrypted.

A local health probe accepts the container's own HTTPS certificate because it only connects to loopback. This does not relax TrueNAS or remote client certificate validation.

## TrueNAS certificate trust

The upstream connection validates TLS certificates by default. For a NAS with a private CA:

1. Mount the CA certificate (PEM) read-only into the container.
2. Set `TrueNas__CertificateAuthorityPath=/path/in/container/ca.pem`.
3. Ensure the URI host matches the NAS certificate SAN.

`TrueNas__AllowInsecureCertificate=true` disables upstream certificate verification and is intended only for a controlled lab. `TrueNas__AllowInsecureTransport=true` permits `ws://` and is also discouraged. These are independent of the MCP listener's HTTPS settings.

## Example operations

Inspect pools:

```json
{
  "method": "pool.query",
  "filtersJson": "[]",
  "optionsJson": "{\"select\":[\"name\",\"status\",\"healthy\"],\"limit\":20}"
}
```

Call this through `truenas_query`. Create a snapshot after explicitly approving the operation:

```json
{
  "dataset": "tank/documents",
  "name": "before-permission-change",
  "recursive": false,
  "confirmed": true
}
```

For an API not covered by a purpose-built tool, discover its schema and use `truenas_call`. Its `parametersJson` is always a JSON **array of positional arguments**. For example:

```json
{
  "method": "pool.dataset.update",
  "parametersJson": "[\"tank/documents\",{\"comments\":\"Managed after approved change\"}]",
  "confirmed": true
}
```

Use `truenas_query` rather than `truenas_call` for every `*.query` method so result limits cannot be bypassed. One-time secret generators and methods requiring the separate TrueNAS HTTP upload/download transport are rejected with an explanatory error; use the TrueNAS UI for those operations.

Many service/app/update operations are TrueNAS jobs. A returned job ID means the work was submitted, not completed. Use `truenas_list_jobs` and then query the affected resource to verify the result.

## Configuration

ASP.NET configuration environment variables use double underscores for nested keys.

| Environment variable | Default | Description |
| --- | --- | --- |
| `Mcp__BearerToken` | none | Required MCP bearer token; at least 32 UTF-8 bytes |
| `Mcp__BearerTokenFile` | none | Read the MCP token from a file instead of inline; do not set both |
| `Mcp__DataDirectory` | `data` (`/data` in Docker) | Writable storage for key hashes and activity history |
| `Mcp__ActivityRetention` | `5000` | Maximum retained activity events, from 100 to 100000 |
| `Mcp__AllowInsecureWebCookies` | `false` | Development only: allow non-Secure cookies over direct HTTP |
| `TrueNas__Uri` | `wss://localhost/api/current` | Required target JSON-RPC WebSocket URI |
| `TrueNas__Username` | none | User linked to the TrueNAS API key |
| `TrueNas__ApiKey` | none | TrueNAS API key |
| `TrueNas__ApiKeyFile` | none | Read the TrueNAS key from a file instead of inline; do not set both |
| `TrueNas__AllowInsecureTransport` | `false` | Allow plaintext `ws://` upstream |
| `TrueNas__AllowInsecureCertificate` | `false` | Disable upstream certificate verification |
| `TrueNas__CertificateAuthorityPath` | none | PEM private CA trusted for the upstream connection |
| `TrueNas__ReadOnly` | `false` | Block all methods classified as writes |
| `TrueNas__RequireConfirmationForWrites` | `true` | Require `confirmed=true` for writes |
| `TrueNas__RedactSecrets` | `true` | Redact common password/key/token/hash fields in results |
| `TrueNas__ConnectTimeoutSeconds` | `15` | Connect and authentication timeout |
| `TrueNas__RequestTimeoutSeconds` | `120` | Individual API call timeout |
| `TrueNas__MaxMessageBytes` | `10485760` | Maximum incoming WebSocket message size |
| `TrueNas__MaxQueryResults` | `200` | Maximum default/enforced query limit |
| `TrueNas__MaxResultCharacters` | `250000` | Truncate larger tool results with guidance to narrow the query |
| `AllowedHosts` | loopback only | Semicolon-separated MCP listener host names/IPs |
| `ASPNETCORE_URLS` | `http://+:8080` | Listener URL(s), or `https://+:8443` with certificate settings |
| `HEALTHCHECK_URL` | `http://127.0.0.1:8080/health/live` | Loopback URL used by the container health check |

The supplied production manifests require file secrets so credentials are not embedded in the TrueNAS app/Compose definition. Mount files read-only and set `Mcp__BearerTokenFile` and `TrueNas__ApiKeyFile`; inline settings exist for local development and other orchestrators with suitable secret injection.

### Safety semantics

- Read-only classification is conservative: known read methods are allowed and other methods are treated as writes.
- `truenas_query` only accepts names ending in `.query` and enforces a result limit; `truenas_call` rejects those methods to prevent bypassing the bound.
- Authentication login/logout/session-termination calls are blocked so a model cannot break the app's own upstream session. Bare-secret generators and unsupported HTTP file-transfer methods are also blocked.
- `confirmed=true` is an LLM-facing guardrail, **not cryptographic proof of human approval**. Use read-only mode, API-key roles, network controls, backups, and external change approval for stronger enforcement.
- Redaction covers common secret field names but cannot guarantee that every TrueNAS response is free of sensitive information. Avoid returning unneeded fields with query `select` options.
- Logs include method names and errors, never intentionally include API parameters, tokens, or results.

## Local development

Prerequisites: .NET 10 SDK (the code uses C# 11) and optionally Docker.

```bash
dotnet restore TrueNasAdminMcp.slnx
dotnet build TrueNasAdminMcp.slnx --configuration Release
dotnet test TrueNasAdminMcp.slnx --configuration Release
```

To run locally, copy `.env.example` to `.env`, fill in real values, then:

```bash
docker compose up --build
```

Or export the corresponding `Mcp__*` and `TrueNas__*` variables and run:

```bash
dotnet run --project src/TrueNasAdminMcp
```

Health endpoints are unauthenticated and reveal only status:

- `GET /health/live`
- `GET /health/ready`

Readiness verifies validated configuration, not a continuous NAS connection; an actual tool call verifies upstream connectivity and credentials. MCP requests are limited to 120 per source IP per minute and request bodies to 1 MiB.

## CI and GHCR publishing

`.github/workflows/ci.yml` restores locked dependencies, builds, tests, then publishes multi-architecture images to GHCR on `main` and version tags. Tags include `latest`, semantic versions, major/minor versions, and commit SHA. Builds include an SBOM and provenance attestation.

Repository: <https://github.com/gitdonohue/TrueNasAdminMcpApp>

Image: <https://ghcr.io/gitdonohue/truenas-admin-mcp>

If the GHCR package is private, authenticate Docker with a GitHub PAT that has `read:packages`, or change the package visibility to public in GitHub.

## License

MIT — see [LICENSE](LICENSE).
