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
- Guided first-run web setup with automatic self-signed HTTPS certificate creation, no token files or PFX required.
- Admin-controlled HTTPS/HTTP MCP endpoints, optional HTTP and anonymous MCP toggles, MCP lockdown, and copyable endpoint URLs.
- Let's Encrypt domain certificates requested from the admin page, served via SNI on the existing HTTPS port, with automatic renewal.
- Native HTTPS or loopback-only HTTP for a local TLS proxy, health probes, non-root container, and hardened Compose settings.
- Unit tests, authenticated MCP protocol tests, web administration tests, and first-run setup integration tests.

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

## Deploy on TrueNAS SCALE (simple first-run setup)

The quick-start manifest has **no placeholders to edit**, no shell setup, no token files, no API-key files, and no PFX certificate. Paste it into TrueNAS, start the app, and configure everything from the browser. Persistent data uses a TrueNAS-managed Docker named volume in the Apps pool.

### 1. Create a TrueNAS API key

In TrueNAS, create or select a dedicated user with the roles the integration needs. Full administration requires corresponding write privileges; monitoring can use a read-only administrator role. Create a user-linked API key from **Credentials → API Keys** (the exact menu varies by SCALE release), and copy it immediately.

### 2. Install the custom app

1. Open **Apps → Discover Apps → Custom App → Install via YAML**.
2. Paste [`deploy/truenas-app.yaml`](deploy/truenas-app.yaml) **as-is** into the custom configuration. Do not edit any values.
3. Save and start the app. The manifest creates the `truenas-admin-mcp-data` named volume automatically in the TrueNAS Apps pool. It publishes HTTPS on `8443` and the optional plain-HTTP MCP listener on `8081`; HTTP MCP requests are rejected until enabled in the admin UI. If port 8081 is already used, remove that port mapping or map another host port and set `Mcp__HttpPort` to the external port used in URLs.

### 3. Complete setup in the browser

1. Open the app logs in the TrueNAS UI. While setup is pending, the container prints clickable HTTP and HTTPS setup URLs, both containing the one-time code as a `code` query parameter:

   ```text
   First-run setup is required. Open this HTTP setup URL (available only until setup completes): http://truenas.local:8081/Setup?code=setup-…
   Or open this HTTPS setup URL: https://truenas.local:8443/Setup?code=setup-…
   ```

   The quick-start manifest sets `Mcp__PublicBaseUrl` to `https://truenas.local:8443` so these URLs are directly usable on the default TrueNAS mDNS name. If your NAS uses another hostname or IP, change `Mcp__PublicBaseUrl` to match, or use `YOUR_NAS_HOST` with port `8081` for HTTP or `8443` for HTTPS in place of `truenas.local`.

2. Open either setup URL. Opening `http://NAS_HOST:8081/Setup?code=…` runs the wizard over plain HTTP; this is allowed **only while first-run setup is incomplete** and the page displays an unencrypted-connection warning. Prefer the HTTPS URL outside a trusted LAN. When using HTTPS, accept the browser warning for the self-signed certificate; when using an IP address, the browser may also note a certificate name mismatch. Both setup URLs prefill the one-time setup code.

3. In the wizard, enter the API-key owner's username and the API key. The setup code and TrueNAS URI (`wss://NAS_HOST/api/current`) are prefilled; adjust them if needed. Leave **Allow a self-signed TrueNAS certificate** enabled if your NAS uses its own self-signed certificate, or disable it when using a trusted CA. Choose read-only mode if this installation is monitoring-only.
4. Submit the form. The app validates the settings, stores the connection configuration, and displays the generated administrator token **once**.
5. Copy the administrator token immediately, then use **Continue to secure administration**. If you completed setup over HTTP, that link switches to the HTTPS admin URL automatically. The **Access keys** page shows copyable HTTPS and HTTP MCP URLs, lets you enable optional non-HTTPS or anonymous MCP access, lets you lock down MCP, and lets you create separate MCP client keys (including 1-day keys).

MCP requests and readiness return HTTP 503 until setup is complete. After setup finishes, the one-time setup code file is deleted, HTTP `/Setup` and `/Admin` pages return 404, and `/Setup` over HTTPS redirects to the administrator sign-in page. The MCP endpoints are `https://NAS_HOST:8443/mcp` and—when non-HTTPS access is enabled—`http://NAS_HOST:8081/mcp`. The HTTP listener serves only `/mcp` after setup, and only when non-HTTPS MCP access is enabled.

> The zero-edit quick-start manifest uses `AllowedHosts: "*"` and an auto-generated self-signed certificate (`*.local` plus loopback) so it works without knowing the NAS address in advance. It is intended for encrypted initial setup on a trusted LAN. For production or access beyond a trusted LAN, use the hardened manifest with a trusted PFX and explicit host names as described below.

### 4. Optional: use a host dataset instead of a named volume

The quick-start manifest stores data in the `truenas-admin-mcp-data` Docker named volume managed by TrueNAS under the Apps pool. To store data in a visible host dataset instead, create the directory and ownership first:

```bash
install -d -m 700 -o 1000 -g 1000 /mnt/tank/apps/truenas-admin-mcp/data
```

Then replace the service's `volumes:` entry with:

```yaml
    volumes:
      - /mnt/tank/apps/truenas-admin-mcp/data:/data:rw
```

Remove the trailing top-level `volumes:` block. For production with a trusted certificate and pre-provisioned secrets, use [`deploy/truenas-app-https.yaml`](deploy/truenas-app-https.yaml) instead.

### 5. Connect an MCP client

Create an MCP client key in **Access keys**, then configure the client:

```json
{
  "mcpServers": {
    "truenas": {
      "url": "https://NAS_HOST:8443/mcp",
      "headers": {
        "Authorization": "Bearer YOUR_MCP_CLIENT_TOKEN"
      }
    }
  }
}
```

This server uses a pre-shared bearer token, not an OAuth login flow; enable static/custom HTTP headers in the client. The client must trust the HTTPS certificate.

## Web key management and activity monitoring

After first-run setup, open `https://NAS_HOST:8443/Admin/Keys` and sign in with an administrator token. In hardened pre-provisioned deployments, the original `Mcp__BearerToken`/`Mcp__BearerTokenFile` value is the bootstrap administrator and remains available for recovery. Client-only keys can call MCP but cannot sign into the web interface.

The **Keys** view can:

- Show copyable **HTTPS** and **HTTP** MCP URLs derived from the address used to open the admin UI.
- Toggle **non-HTTPS MCP access**: plain HTTP `/mcp` requests are rejected until enabled. When enabled, bearer tokens and tool traffic are unencrypted; use only on a trusted LAN.
- Toggle **anonymous MCP access**: when enabled, MCP requests with no `Authorization` header use the server's configured TrueNAS permissions. Requests that present an invalid, expired, or revoked token are still rejected.
- Toggle **MCP lockdown**: when enabled, every MCP request over HTTP or HTTPS is rejected with HTTP 503 and the message `MCP access is locked down. Lift the lockdown in the TrueNAS Admin MCP admin page at /Admin/Keys before retrying.` The admin UI remains available so the lockdown can be lifted. HTTP, anonymous, and lockdown toggles are off by default and persist in `/data/mcp-access.json` with owner-only permissions.
- Generate cryptographically random `tmcp_` tokens for MCP clients or administrators.
- Set optional expiration from 1 to 3650 days (presets include **1 day**, 30 days, 90 days, 1 year, or never) and revoke managed keys immediately.
- Show each new token once; only its SHA-256 hash and prefix are persisted.
- Display creation, expiration, last-use, role, and status metadata.

The **Activity** view provides searchable, filterable history for MCP requests, administrator sign-ins, and key-management operations, with optional 30-second refresh. It records timestamps, key identity, source IP, MCP/tool/target method, HTTP result, and duration. Request arguments, results, bearer tokens, and TrueNAS secrets are not recorded. Revoking an administrator key also invalidates its existing web sessions; rotating the bootstrap key invalidates bootstrap web sessions.

Persistence is stored in `Mcp__DataDirectory` (`/data` in the supplied containers):

- `truenas-settings.json` — connection settings saved by the setup wizard.
- `truenas_api_key` — TrueNAS API key saved by the setup wizard; written owner-only.
- `keys.json` — managed key hashes and metadata; protect and back up this file.
- `activity.jsonl` — bounded activity history, compacted periodically to the configured retention.
- `untrusted-setup.pfx` — auto-generated self-signed HTTPS certificate when no trusted PFX is configured.
- `setup.code` — one-time setup code while setup is pending; deleted after completion.
- `mcp-access.json` — persisted HTTP-access, anonymous-MCP, and lockdown toggles; written owner-only.
- `acme/` — Let's Encrypt account key, settings, and issued certificate (`account-key.pem`, `settings.json`, `certificate.pfx`); written owner-only.

The quick-start manifest keeps these files in the TrueNAS-managed `truenas-admin-mcp-data` Docker named volume under the Apps pool. Protect and back up the Apps pool accordingly. The hardened manifests mount an explicit host dataset at `/data`; keep that directory restricted to container UID `1000`. The default history limit is 5000 events.

### Let's Encrypt certificate and custom domain

You can request a trusted Let's Encrypt certificate from the admin page without changing the HTTPS port.

1. Point the domain's public DNS `A`/`AAAA` record at the network that forwards to this NAS.
2. Forward public TCP port `80` to this NAS's HTTP port `8081` (or map host port `80` to container port `8081` if port 80 is free on the NAS). Let's Encrypt performs HTTP-01 validation by requesting `http://DOMAIN/.well-known/acme-challenge/…`; this app serves that challenge on its HTTP listener. Public TCP port `8443` must also reach this NAS on port `8443` for MCP and admin access.
3. Open `/Admin/Keys` and find **Let's Encrypt HTTPS certificate** in the MCP connection panel. Enter the domain, a contact email, agree to the Let's Encrypt Subscriber Agreement, and select **Request certificate**.
4. After validation succeeds, the certificate is stored under `/data/acme/` and served with SNI on port `8443` for that domain. The self-signed setup certificate remains the fallback for IP addresses and other hostnames.
5. The admin page then shows the domain URLs using the same ports:
   - HTTPS MCP: `https://DOMAIN:8443/mcp`
   - HTTP MCP: `http://DOMAIN:8081/mcp`
   - Admin page: `https://DOMAIN:8443/Admin/Keys`

The quick-start manifest uses `AllowedHosts: "*"`, so the domain works immediately. If you use a hardened manifest with restricted `AllowedHosts`, add the domain to that list.

Renewal runs automatically in the background, starting 30 days before expiry and checking every 12 hours by default. Renewal also uses the HTTP-01 challenge, so keep DNS pointing to this network and public TCP port `80` forwarded to port `8081`. If validation fails, the last error appears on the admin page and the existing certificate remains active until it expires or renewal succeeds. Domain, email, account key, and certificate state are stored owner-only in `/data/acme/` (`settings.json`, `account-key.pem`, `certificate.pfx`); back up this directory with the rest of `/data`.

For testing against the Let's Encrypt staging environment, override `LetsEncrypt__DirectoryUri` with `https://acme-staging-v02.api.letsencrypt.org/directory`.

### Trusted certificate and pre-provisioned production deployment

For production, provide a trusted PFX and override Kestrel's certificate configuration, or use [`deploy/truenas-app-https.yaml`](deploy/truenas-app-https.yaml), which mounts pre-provisioned token/API-key files, a passwordless trusted PFX, and persistent data. See [`deploy/README.md`](deploy/README.md) for the expected file layout.

When supplying a custom certificate, keep `AllowedHosts` and the certificate SAN aligned with the hostname clients use. The auto-generated setup certificate covers loopback and `*.local`; delete `data/untrusted-setup.pfx` only if you intentionally want it regenerated.

### HTTP only behind a local TLS reverse proxy

If a reverse proxy on the same NAS terminates TLS, use [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml). Its container port is bound **only to `127.0.0.1`** and is not reachable from the LAN. Configure the proxy to preserve the `Authorization` and `Host` headers, send `X-Forwarded-For` and `X-Forwarded-Proto`, and support long-lived streaming responses without buffering. Forwarding headers are trusted only from loopback proxies. Do not republish port 8081 on another interface: the bearer token and administrative traffic would otherwise cross the network unencrypted.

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
| `Mcp__BearerToken` | none | Optional bootstrap administrator token (at least 32 UTF-8 bytes). Leave unset to use first-run web setup. |
| `Mcp__BearerTokenFile` | none | Read the bootstrap token from a file instead of inline; do not set both |
| `Mcp__DataDirectory` | `data` (`/data` in Docker) | Writable storage for saved configuration, key hashes, and activity history |
| `Mcp__ActivityRetention` | `5000` | Maximum retained activity events, from 100 to 100000 |
| `Mcp__AllowInsecureWebCookies` | `false` | Development only: allow non-Secure cookies and non-MCP HTTP pages over direct HTTP |
| `Mcp__HttpPort` | `8081` | External HTTP port shown in the admin UI URLs |
| `Mcp__HttpsPort` | `8443` | HTTPS port used for the displayed URL when administered over HTTP (dev only) |
| `Mcp__PublicBaseUrl` | empty | Optional HTTPS base URL (for example `https://truenas.local:8443`) used to print the full HTTP and HTTPS first-run setup URLs in logs; the HTTP URL uses `Mcp__HttpPort` on the same host |
| `LetsEncrypt__DirectoryUri` | `https://acme-v02.api.letsencrypt.org/directory` | ACME directory URL; set to the Let's Encrypt staging directory for testing |
| `LetsEncrypt__RenewalDaysBeforeExpiry` | `30` | Start automatic renewal when the active certificate has this many days or fewer remaining (1–90) |
| `LetsEncrypt__RenewalCheckHours` | `12` | Hours between background renewal checks (1–168) |
| `TrueNas__Uri` | `wss://localhost/api/current` | Target JSON-RPC WebSocket URI when not saved through web setup |
| `TrueNas__Username` | none | User linked to the TrueNAS API key; can be supplied by first-run setup |
| `TrueNas__ApiKey` | none | TrueNAS API key; can be supplied by first-run setup |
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
| `ASPNETCORE_URLS` | `http://+:8081` | Listener URL(s); the simple manifest sets `https://+:8443` |
| `HEALTHCHECK_URL` | `http://127.0.0.1:8081/health/live` | Loopback URL used by the container health check |

The simple manifest uses the first-run wizard, which writes `truenas-settings.json` and an owner-only `truenas_api_key` into `/data`. The hardened production manifests instead use file-based `Mcp__BearerTokenFile` and `TrueNas__ApiKeyFile` settings so pre-provisioned credentials are not embedded in the Compose definition and interactive setup is skipped. Inline settings remain available for local development and orchestrators with suitable secret injection.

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
