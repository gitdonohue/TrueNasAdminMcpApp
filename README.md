# TrueNAS Admin MCP

**Give your AI assistant a secure, revocable way to inspect and administer TrueNAS SCALE.**

TrueNAS Admin MCP is a .NET 10 web service that runs alongside your TrueNAS SCALE machine and exposes an authenticated [Model Context Protocol](https://modelcontextprotocol.io/) endpoint at `/mcp`. Connect it to an MCP-compatible AI client such as Claude Desktop, Cursor, or VS Code, and you can ask your assistant to check NAS health, inspect pools and datasets, create snapshots, restart services or apps, and call supported TrueNAS API methods. A built-in web console handles first-run setup, scoped access keys, lockdown, and an activity log.

- **Container image:** `ghcr.io/gitdonohue/truenas-admin-mcp` (`linux/amd64`, `linux/arm64`)
- **MCP endpoint:** `http://NAS_HOST:8081/mcp` (HTTP only; terminate HTTPS with an external reverse proxy such as Nginx)
- **Admin page:** `http://NAS_HOST:8081/Admin/Keys`
- **Runtime:** .NET 10, with the project language version pinned to C# 11
- **TrueNAS compatibility:** TrueNAS SCALE **25.04 and later** via the versioned `wss://NAS_HOST/api/current` WebSocket API

> **High-impact service:** A TrueNAS API key with full administrator privileges can delete data, change access controls, disrupt networking, and reboot the server. Keep this app on a trusted LAN or VPN, grant the TrueNAS key only the roles you need (use read-only mode for monitoring), and do not expose the plain HTTP listener to the internet. Put the app behind an HTTPS reverse proxy such as Nginx and enable **Host-only access** for MCP once the proxy works.

**Jump to:** [Quick start](#quick-start-truenas-scale) · [What you can ask](#what-you-can-ask-your-assistant) · [Admin UI](#using-the-web-admin-ui) · [Security & networking](#security-and-network-setup) · [Deployment options](#deployment-options) · [Configuration](#configuration-reference) · [MCP tools](#mcp-tools-reference) · [Troubleshooting](#troubleshooting) · [Local development](#local-development)

## Highlights

- **Guided first-run setup in the browser** — enter the TrueNAS IP and a user-linked API key; no token files or API-key environment variables are required.
- **Purpose-built tools plus the full API** — read-only discovery/query tools and purpose-built snapshot, job, service, and app tools, plus `truenas_call` for supported public TrueNAS API methods.
- **Safety guardrails** — write confirmation (`confirmed=true`), optional server-enforced read-only mode, secret redaction, bounded query/result sizes, request-size limits, rate limiting, and host filtering.
- **Access control in one place** — TrueNAS administrator sign-in, scoped expiring/revocable MCP keys, optional anonymous MCP access, host-only MCP access, manual lockdown, and an auto-lockdown timer.
- **Visibility** — persistent activity history for MCP calls, sign-ins, and key-management changes, with search, category filters, and optional 30-second refresh.
- **Simple, hardened packaging** — a single HTTP listener on port `8081` serves both `/mcp` and the admin UI; health probes, non-root container, and hardened Compose settings in the supplied manifests.

## Quick start (TrueNAS SCALE)

Complete these steps in order. You will need:

- TrueNAS SCALE **25.04 or later**
- An MCP-compatible AI client
- Access to the TrueNAS web UI and app logs

*Screenshots below are from a demo instance using example addresses and generated keys.*

### 1. Create a TrueNAS API key

In TrueNAS, create or choose a dedicated user with the roles the assistant needs:

- **Full administration** (snapshots, service/app control, updates) requires the corresponding write privileges.
- **Read-only monitoring** can use a read-only administrator role together with read-only mode.

Create a **user-linked API key** from **Credentials → API Keys** (the exact menu varies by SCALE release) and copy it immediately. The app identifies the API-key owner automatically; you do not need to enter a TrueNAS username during setup.

### 2. Install the app

1. Open [`deploy/truenas-app.yaml`](deploy/truenas-app.yaml) and change the **three top-level variables** near the top of the file:
   - `x-truenas-public-ip` — the reachable LAN/public IP of your TrueNAS box (example `192.168.0.1`)
   - `x-truenas-hostname` — your TrueNAS hostname or mDNS name (example `truenas.local`)
   - `x-truenas-allowed-domain` — your external reverse-proxy domain/wildcard for `AllowedHosts` (example `*.yourdomain.com`)

   Everything else derives from these values: `AllowedHosts`, the container's `extra_hosts` mapping, the public setup URL, and the TrueNAS WebSocket URI.
2. In TrueNAS, open **Apps → Discover Apps → Custom App → Install via YAML**, paste the edited manifest, and save/start the app.
3. The manifest creates the `truenas-admin-mcp-data` named volume automatically in the TrueNAS Apps pool. The app serves HTTP only on port `8081` for both `/mcp` and the admin UI. If port `8081` is already in use, remove that port mapping or map another host port and set `Mcp__HttpPort` to the external port used in URLs.
4. The manifest maps `truenas.local` (and `host.docker.internal`) to the Docker host gateway via `extra_hosts`, so the container can resolve the NAS's mDNS name when connecting to `/api/current`.

> The quick-start manifest is intended for a trusted LAN. Before exposing access beyond your LAN, follow [Security and network setup](#security-and-network-setup) and enable **Host-only access** for MCP.

### 3. Open the setup wizard

1. Open the app logs in the TrueNAS UI. While setup is pending, the container prints a setup URL containing a one-time code as a `code` query parameter:

   ```text
   ================================================================================
   FIRST-RUN SETUP REQUIRED
   Open this setup URL: http://203.0.113.10:8081/Setup?code=setup-…
   ================================================================================
   ```

   The quick-start manifest derives this URL from `x-truenas-public-ip` (shown as `203.0.113.10`), so the wizard opens with that address prefilled. Set `Mcp__PublicBaseUrl` to override the printed URL when using a different hostname or proxy.

2. Open the setup URL. Enter your NAS's IP address and the user-linked TrueNAS API key. The app connects to `wss://ADDRESS/api/current` automatically; include a custom TrueNAS port as `ADDRESS:PORT` (for example `192.168.0.10:4443`).

   ![Guided first-run setup wizard](docs/screenshots/setup-wizard.png)

   *The first-run wizard. Expand **Advanced** to confirm the prefilled setup code, choose the auto-lockdown timer (default **1 hour**, or **Infinite**), allow a self-signed TrueNAS certificate, or enable read-only monitoring mode.*

   Leave **Allow a self-signed TrueNAS certificate** enabled if your NAS uses its own certificate, or disable it when using a trusted CA. Choose **Read-only monitoring mode** if this installation should never change state.

3. Submit the form. The app validates the settings, connects to TrueNAS, and displays the generated **app administrator recovery key** once. Copy it immediately and store it safely: it is stored only as a hash and works for recovery when TrueNAS is unreachable, as well as for MCP administration.
4. Select **Continue to administration**.

> While setup is incomplete, MCP requests and `/health/ready` return HTTP 503. When setup finishes, the one-time setup code file is deleted and `/Setup` redirects to the admin sign-in page. The wizard is served over HTTP only while setup is pending, so complete it promptly and keep the setup code and logs private.

### 4. Sign in to the admin page

Open `http://NAS_HOST:8081/Admin/Keys` (or `https://your-proxy-host/Admin/Keys` behind an HTTPS reverse proxy).

![Administrator sign-in](docs/screenshots/admin-sign-in.png)

*Sign in with a TrueNAS system administrator username and password. Expand **Advanced** for a TrueNAS user API key or an app recovery key.*

- **TrueNAS username and password:** verified live against TrueNAS on each sign-in; the account must include the `FULL_ADMIN` role. The password is never stored by this app.
- **TrueNAS user API key** (under **Advanced**): for accounts with two-factor authentication or when you prefer key sign-in. Enter the key owner's username if your TrueNAS release requires it; the key is never stored.
- **App recovery key** (under **Advanced**): sign in with a managed administrator key, including the app recovery key shown during setup. This remains available when TrueNAS is unreachable; client-only keys cannot access the admin UI.

Sessions expire after 8 hours of inactivity. If TrueNAS cannot be reached, use the **Can't reach TrueNAS?** panel on the sign-in page to update the NAS IP address (for example `192.168.0.10` or `192.168.0.10:4443`). Changes take effect on the next connection without restarting the container.

### 5. Create an MCP key

On the **Access keys** page, find **Create a key**:

1. Enter a descriptive **Key name** (for example `Claude Desktop on laptop`).
2. Choose an **Access level**: **MCP client — tools only** (recommended for AI clients) or **Administrator — tools and this UI**.
3. Choose **Expires after**: 1 day, 30 days, 90 days, 1 year, or never (keys support 1–3650 days).
4. Select **Generate bearer key** and copy the token immediately.

![Key created — copy token shown once](docs/screenshots/key-created.png)

*The full token is displayed only once. Only its prefix and SHA-256 hash are stored, so it cannot be recovered later.*

The **Access keys** page also shows copyable **MCP endpoint** and **Admin page** URLs derived from the address you used to open the page, the auto-lockdown countdown, access controls, and the managed key list. See [Access keys](#access-keys) for a full tour.

### 6. Connect an MCP client

Point your MCP client at the MCP endpoint with the key in the `Authorization` header:

```json
{
  "mcpServers": {
    "truenas": {
      "url": "http://NAS_HOST:8081/mcp",
      "headers": {
        "Authorization": "Bearer YOUR_MCP_CLIENT_TOKEN"
      }
    }
  }
}
```

- Replace `NAS_HOST` with your NAS address (for example `192.168.0.10`) and paste the complete `tmcp_…` token.
- Through an HTTPS reverse proxy, use the proxy URL instead (for example `https://mcp.example.com/mcp`).
- This server uses a pre-shared bearer token, **not** an OAuth login flow. Enable static/custom HTTP headers in your client if it does not send `Authorization` by default.
- When using an external HTTPS proxy, the client must trust the proxy's certificate.
- The endpoint uses stateless Streamable HTTP transport built on the official MCP C# SDK.

### 7. Test it

Ask your assistant something simple:

> Use `truenas_system_overview` to check my TrueNAS server and summarize its status and alerts.

If your client supports MCP prompts, `truenas_safe_administration` gives the model a read-before-write workflow and explicit safety instructions. Open **Activity** in the admin page after your first request to confirm it was recorded with an **Accepted** result.

## What you can ask your assistant

Once connected, talk to your NAS in plain language. The assistant picks the right tool for the request:

| Ask something like… | What happens |
| --- | --- |
| “How is my NAS doing? Any alerts or pending updates?” | `truenas_system_overview` returns system info, readiness, alerts, and update status |
| “List my pools and how much free space each has.” | `truenas_list_methods` discovers methods, then `truenas_query` runs `pool.query` |
| “Which datasets are under `tank` and how full are they?” | `truenas_query` runs `pool.dataset.query` with bounded results |
| “Snapshot `tank/documents` as `before-upgrade`.” | `truenas_create_snapshot`; the assistant asks for approval before writing |
| “What jobs are running right now?” | `truenas_list_jobs` lists active background jobs |
| “Restart the SMB service and keep it enabled at boot.” | `truenas_control_service` submits the TrueNAS job |
| “Redeploy the Plex app.” | `truenas_control_app` starts, stops, or redeploys an installed app |
| “Find the API method for creating a share and use it.” | `truenas_list_methods` plus `truenas_call` for supported public API methods |

**Write safety in practice:** state-changing calls require `confirmed=true` by default, which the assistant should set only after explaining the exact operation and getting your explicit approval. Deletion, rollback, disk changes, permissions, networking, authentication, updates, reboot, and shutdown are high impact—review the proposed method and arguments carefully. Read-only mode blocks writes entirely.

## Using the web admin UI

### Access keys

![Access keys page](docs/screenshots/access-keys.png)

*The **Access keys** page brings MCP endpoints, access controls, key creation, and key management together. The yellow banner reminds you to enable host-only access after setting up HTTPS.*

**Auto-lockdown timer (top bar).** A live countdown shows when MCP will automatically lock down. At first-run setup the default is **1 hour**; choose any preset from 15 minutes to 7 days, or **Infinite** to keep MCP on until you lock it down manually. The countdown starts when MCP is unlocked, restarts whenever you lift lockdown or change the timer, and persists across restarts. **Lock down now** stops all MCP access immediately. **Add time** extends the current deadline (for example `+15 minutes`) without changing the saved timer duration.

**MCP connection.** Copy the **MCP endpoint** and **Admin page** URLs. The URLs use the address you opened the admin UI with, so behind an HTTPS reverse proxy they show the proxy URL. The endpoint card is labeled **Available**, **Host-only**, or **Locked down**.

**Access controls:**

- **MCP lockdown** — rejects every MCP request, including valid-key and anonymous requests, with HTTP 503 and the message `MCP access is locked down. Lift the lockdown in the TrueNAS Admin MCP admin page at /Admin/Keys before retrying.` The admin UI remains available so you can lift it. Lockdown stays active until lifted manually, and the auto-lockdown timer is paused while locked down.
- **Auto-lockdown timer** — change the saved timer duration here (15 minutes through 7 days, or **Infinite**). Choosing **Infinite** keeps MCP on until you lock it down manually.
- **Host-only access** — accepts MCP requests only from this host, loopback, or the Docker host gateway. The admin interface is not restricted by this option. It is **off by default**; while off, the page shows a reminder to put MCP behind an HTTPS reverse proxy and enable it. After confirming your HTTPS proxy works, turn this on so direct MCP requests from other machines are rejected with HTTP 403.
- **Allow MCP without a bearer token** — when enabled, requests with no `Authorization` header use the server's configured TrueNAS permissions. Requests with an invalid, expired, or revoked token are still rejected. Leave disabled unless network isolation provides the access control you need.

Host-only access, anonymous access, lockdown, and timer settings are persisted in `/data/mcp-access.json` with owner-only permissions.

**Create and manage keys:**

- Keys are cryptographically random `tmcp_` tokens. Set a name, role (**MCP client** or **Administrator**), and expiration from 1 to 3,650 days (presets include 1 day, 30 days, 90 days, 1 year, or never).
- Each token is displayed **once**; only its SHA-256 hash and prefix are persisted. The **Managed keys** table shows key name/prefix, access level, creation date, expiration, last-used time, and status (**Active**, **Expired**, or **Revoked**).
- **Revoke** invalidates a key immediately. Revoking an administrator key also invalidates that key's existing web sessions; rotating the bootstrap key invalidates bootstrap web sessions; changing local fallback administrator credentials invalidates that login's older sessions.
- The bootstrap/recovery key supplied through `Mcp__BearerToken` (or `Mcp__BearerTokenFile`) remains an administrator credential for recovery and automation; rotate it in configuration because it cannot be revoked from the page.

**Sign-in options:**

- **TrueNAS system administrator** — username/password or a user-linked TrueNAS API key, verified live against TrueNAS through the configured WebSocket connection. Only accounts whose TrueNAS privilege includes `FULL_ADMIN` are accepted. Credentials are never stored. Accounts with two-factor authentication should use a TrueNAS API key or app recovery key because the password form does not complete OTP challenges.
- **App recovery key** — managed administrator keys and bootstrap tokens remain available for recovery and automation when TrueNAS is unreachable. Client-only keys cannot sign in to the admin UI.
- **Optional local fallback password** — pre-provision `Mcp__AdminUsername` with `Mcp__AdminPassword` or `Mcp__AdminPasswordFile` for an app-only admin-page password when TrueNAS is unreachable. Configuration-managed credentials are PBKDF2-hashed in memory and never written to disk; when absent, TrueNAS credentials and app recovery keys are used.

The admin UI is also served under the `/mcp-admin` path prefix.

### Activity

![Activity monitoring page](docs/screenshots/activity.png)

*The **Activity** page shows MCP requests, sign-ins, and key-management operations with outcomes and durations. Arguments, results, passwords, API keys, bearer tokens, and TrueNAS secrets are never recorded.*

The **Activity** view provides searchable, filterable history for:

- **MCP requests** — method, tool name, target TrueNAS API method, HTTP status, duration, and source IP.
- **Web sign-ins** — TrueNAS username/password, TrueNAS API key, local fallback password, and app recovery key sign-ins.
- **Key management** — key creation, revocation, lockdown, timer, and access-setting changes.

Use the search box and category filter (**MCP requests**, **Web sign-ins**, **Key management**), and optionally enable **Refresh every 30s**. Events record timestamps (UTC), key identity, source IP, MCP/tool/target method, HTTP result, and duration; request arguments, results, passwords, API keys, bearer tokens, and TrueNAS secrets are not recorded. Activity history is bounded to 5,000 events by default and compacted periodically.

## Security and network setup

The app is designed for a trusted LAN or VPN, with an HTTPS reverse proxy in front when you need encrypted remote access.

### Put it behind an HTTPS reverse proxy

The app serves **HTTP only** on a single port (`8081` by default, `Mcp__HttpPort`) for `/mcp`, the admin UI (`/Admin/...`, `/mcp-admin`), `/Setup`, `/`, `/admin`, and health probes. `GET /` redirects to `/Admin/Login`; `GET /admin` redirects to `/Admin/Keys` after sign-in.

When an HTTPS-terminating reverse proxy such as Nginx runs on the same host, publish port `8081` only on loopback:

```yaml
ports:
  - "127.0.0.1:8081:8081"
```

When running natively, bind Kestrel directly to loopback (`http://127.0.0.1:8081`). **Never publish port 8081 on a LAN/WAN interface when using this loopback-proxy setup** — it serves plain HTTP and would expose MCP tokens or administrative traffic unencrypted if reached directly. The hardened manifest [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml) already binds `127.0.0.1:8081` only; the quick-start manifest publishes port `8081` directly and relies on you to add an HTTPS proxy and enable host-only access.

Configure the proxy to preserve the `Authorization` and `Host` headers, send `X-Forwarded-For` and `X-Forwarded-Proto`, and support long-lived streaming responses without buffering. Add the external proxy domain/wildcard to `AllowedHosts` or `AllowedHostsAdditional__N` (the quick-start manifest uses `x-truenas-allowed-domain`, for example `*.yourdomain.com`). Forwarding headers are trusted only from loopback and local Docker host gateway addresses. For example, Nginx:

```nginx
# MCP + admin: https://mcp.example.com/mcp and /Admin/Keys -> local-only HTTP 127.0.0.1:8081
server {
    listen 443 ssl;
    server_name mcp.example.com admin.example.com;
    ssl_certificate     /etc/nginx/certs/mcp.example.com.crt;
    ssl_certificate_key /etc/nginx/certs/mcp.example.com.key;

    location / {
        proxy_pass http://127.0.0.1:8081;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Authorization $http_authorization;
        proxy_buffering off;
        proxy_read_timeout 3600s;
    }
}
```

After confirming the proxy works:

1. Open the admin UI through the proxy (`https://mcp.example.com/Admin/Keys`) and sign in.
2. Enable **Host-only access** under **Access keys**. Direct MCP requests from other machines are then rejected; the admin interface is not restricted by this option, so protect it with your proxy or firewall too.
3. Point MCP clients at `https://mcp.example.com/mcp` with their bearer token. Admin pages are available at `https://mcp.example.com/Admin/Keys` (or `https://admin.example.com/Admin/Keys`, or under the `/mcp-admin` prefix).

Admin session cookies follow the request scheme, so they are marked `Secure` when the proxy sends `X-Forwarded-Proto: https`. A local health probe checks the HTTP loopback URL configured by `HEALTHCHECK_URL` (default `http://127.0.0.1:8081/health/live`).

### TrueNAS certificate trust

The upstream TrueNAS connection validates TLS certificates by default. For a NAS with a private CA:

1. Mount the CA certificate (PEM) read-only into the container.
2. Set `TrueNas__CertificateAuthorityPath=/path/in/container/ca.pem`.
3. Ensure the URI host matches the NAS certificate SAN.

`TrueNas__AllowInsecureCertificate=true` disables upstream certificate verification and `TrueNas__AllowInsecureTransport=true` permits `ws://`; both are intended only for a controlled lab and are discouraged. These settings only affect the upstream TrueNAS connection.

### Safety semantics

- Read-only classification is conservative: known read methods are allowed, and other methods are treated as writes.
- `truenas_query` only accepts names ending in `.query` and enforces a result limit; `truenas_call` rejects those methods so the limit cannot be bypassed.
- Authentication login/logout/session-termination calls are blocked so a model cannot break the app's own upstream session. Bare-secret generators and unsupported HTTP file-transfer methods are also blocked.
- `confirmed=true` is an LLM-facing guardrail, **not cryptographic proof of human approval**. Use read-only mode, API-key roles, network controls, backups, and external change approval for stronger enforcement.
- Redaction covers common secret field names but cannot guarantee that every TrueNAS response is free of sensitive information. Avoid requesting unneeded fields with `select` options.
- Logs include method names and errors and never intentionally include API parameters, tokens, or results.

## Deployment options

### Store data in a host dataset (optional)

The quick-start manifest keeps persistent data in the TrueNAS-managed `truenas-admin-mcp-data` Docker named volume in the Apps pool. To use a visible host dataset instead, create the directory and ownership first:

```bash
install -d -m 700 -o 1000 -g 1000 /mnt/tank/apps/truenas-admin-mcp/data
```

Then replace the service's `volumes:` entry with:

```yaml
    volumes:
      - /mnt/tank/apps/truenas-admin-mcp/data:/data:rw
```

Remove the trailing top-level `volumes:` block.

### Hardened pre-provisioned deployment

For production, use [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml), which binds HTTP to NAS loopback only, mounts pre-provisioned secret files and persistent data, and skips interactive setup. Put it behind an HTTPS reverse proxy on the same NAS and enable **Host-only access** for MCP in the admin UI.

Expected file layout on a persistent dataset:

```text
/mnt/POOL/apps/truenas-admin-mcp/
├── secrets/
│   ├── mcp_token          # independent random token, at least 32 UTF-8 bytes
│   └── truenas_api_key    # user-linked TrueNAS API key
└── data/                  # hashed keys, optional local fallback hash, and activity history; writable only by UID 1000
```

Restrict secret files to container UID `1000` with no group/other access (for example owner `1000:1000` and mode `0400` where host ACLs permit), and make `data/` writable only by UID 1000 (mode `0700`). Replace every `CHANGE_ME` value in the hardened manifest and update `x-truenas-allowed-domain` to your external proxy domain/wildcard. Never put real tokens or API keys directly in the Compose definition. See [`deploy/README.md`](deploy/README.md) for the full walkthrough.

When `Mcp__BearerTokenFile` or `Mcp__BearerToken` is configured, that token is the bootstrap administrator key. `Mcp__AdminUsername` with `Mcp__AdminPassword` / `Mcp__AdminPasswordFile` optionally adds an app-only local fallback password; configuration-managed credentials take precedence and are not written to disk. The hardened manifest also sets `TrueNas__AllowInsecureTransport=false`, `TrueNas__AllowInsecureCertificate=false`, `TrueNas__RequireConfirmationForWrites=true`, and `TrueNas__RedactSecrets=true`.

### Data and backup

Persistence lives in `Mcp__DataDirectory` (`/data` in the supplied containers):

| File | Purpose |
| --- | --- |
| `truenas-settings.json` | Connection settings saved by the setup wizard or the sign-in page's TrueNAS IP update |
| `truenas_api_key` | TrueNAS API key saved by setup; written owner-only |
| `keys.json` | Managed key hashes and metadata; protect and back up this file |
| `admin-credentials.json` | Optional local fallback administrator username, PBKDF2-SHA256 password hash/salt, and session stamp when present; written owner-only; never contains the plaintext password |
| `activity.jsonl` | Bounded activity history, compacted periodically to the configured retention |
| `setup.code` | One-time setup code while setup is pending; deleted after completion |
| `mcp-access.json` | Persisted host-only, anonymous-MCP, lockdown, and auto-lockdown timer settings; written owner-only |
| `dataprotection-keys/` | ASP.NET Core Data Protection keys for admin session and antiforgery cookies, persisted so sign-ins and forms survive container restarts and kept owner-only |

The quick-start manifest keeps these files in the TrueNAS-managed `truenas-admin-mcp-data` named volume under the Apps pool. Protect and back up the Apps pool accordingly. The hardened manifests mount an explicit host dataset at `/data`; keep it restricted to container UID `1000`. The default activity history limit is 5,000 events (configurable from 100 to 100,000).

## Configuration reference

ASP.NET configuration environment variables use double underscores for nested keys.

| Environment variable | Default | Description |
| --- | --- | --- |
| `Mcp__BearerToken` | none | Optional bootstrap administrator token (at least 32 UTF-8 bytes). Leave unset to use first-run web setup. |
| `Mcp__BearerTokenFile` | none | Read the bootstrap token from a file instead of inline; do not set both |
| `Mcp__AdminUsername` | none | Optional app-only local fallback administrator username for admin-page password sign-in when TrueNAS is unreachable; set with `Mcp__AdminPassword` or `Mcp__AdminPasswordFile` |
| `Mcp__AdminPassword` | none | Optional local fallback administrator password (8–256 characters) for admin-page sign-in; hashed in memory and never persisted when supplied through configuration |
| `Mcp__AdminPasswordFile` | none | Read the local fallback administrator password from a file instead of inline; do not set both |
| `Mcp__DataDirectory` | `data` (`/data` in Docker) | Writable storage for saved configuration, credential hashes, and activity history |
| `Mcp__ActivityRetention` | `5000` | Maximum retained activity events, from 100 to 100000 |
| `Mcp__HttpPort` | `8081` | HTTP port shown in setup and admin UI URLs |
| `Mcp__PublicBaseUrl` | empty | Optional public base URL (for example `https://truenas.example.com` behind an HTTPS reverse proxy) used to print the full first-run setup URL in logs. When empty, the first concrete host in the combined `AllowedHosts` list is used with `Mcp__HttpPort` (the quick manifest puts your NAS public IP there) |
| `TrueNas__Uri` | `wss://localhost/api/current` | Target JSON-RPC WebSocket URI when not saved through web setup |
| `TrueNas__Username` | none | Optional API-key owner username for TrueNAS releases that require `auth.login_ex` with a username; leave empty to authenticate with the API key alone |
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
| `AllowedHostsAdditional__0`, `AllowedHostsAdditional__1`, … | none | Additional allowed hostnames/IPs merged ahead of `AllowedHosts`; the quick-start manifest anchors these to its top-level public IP, hostname, and allowed domain (example `*.yourdomain.com`) variables. |
| `ASPNETCORE_URLS` | `http://+:8081` | HTTP listener URL; the app serves both `/admin` and `/mcp` on this single port |
| `HEALTHCHECK_URL` | `http://127.0.0.1:8081/health/live` | Loopback URL used by the container health check |

The quick-start manifest uses the first-run wizard, which writes `truenas-settings.json` and an owner-only `truenas_api_key` into `/data`. The hardened pre-provisioned manifest instead uses file-based `Mcp__BearerTokenFile` and `TrueNas__ApiKeyFile` settings so pre-provisioned credentials are not embedded in the Compose definition and interactive setup is skipped. Inline settings remain available for local development and orchestrators with suitable secret injection.

## MCP tools reference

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

The app targets TrueNAS SCALE **25.04 and later** and the versioned `wss://HOST/api/current` endpoint. When a TrueNAS username is configured it authenticates with `auth.login_ex` using `API_KEY_PLAIN`; with the default setup (API key only) it authenticates with `auth.login_with_api_key`, which resolves the key owner automatically. It falls back to the legacy API-key method only when `auth.login_ex` does not exist when a username is configured. TLS is required by default because API-key authentication relies on the encrypted connection. TrueNAS 26+ SCRAM authentication is not currently implemented.

Administrator web sign-in also uses `auth.login_ex` (`PASSWORD_PLAIN` for username/password or `API_KEY_PLAIN` for username plus API key). For key-only sign-in, the app calls `auth.login_with_api_key` and `auth.me` on releases that still expose it and otherwise asks for the API key owner's username. Only TrueNAS accounts whose composed privilege includes the `FULL_ADMIN` role are accepted, and the supplied password or API key is never stored by this app.

The client keeps a persistent, multiplexed TrueNAS WebSocket connection with timeouts and automatic reconnection after a disconnect. Use API versions and method schemas appropriate to the NAS release: `truenas_list_methods` reads the method catalog from the target machine rather than relying on a hard-coded API version.

### Tool call examples

Inspect pools through `truenas_query`:

```json
{
  "method": "pool.query",
  "filtersJson": "[]",
  "optionsJson": "{\"select\":[\"name\",\"status\",\"healthy\"],\"limit\":20}"
}
```

Create a snapshot after explicitly approving the operation:

```json
{
  "dataset": "tank/documents",
  "name": "before-permission-change",
  "recursive": false,
  "confirmed": true
}
```

For an API not covered by a purpose-built tool, discover its schema with `truenas_list_methods` and use `truenas_call`. Its `parametersJson` is always a JSON **array of positional arguments**:

```json
{
  "method": "pool.dataset.update",
  "parametersJson": "[\"tank/documents\",{\"comments\":\"Managed after approved change\"}]",
  "confirmed": true
}
```

Use `truenas_query` rather than `truenas_call` for every `*.query` method so result limits cannot be bypassed. One-time secret generators and methods requiring the separate TrueNAS HTTP upload/download transport are rejected with an explanatory error; use the TrueNAS UI for those operations.

Many service, app, and update operations are TrueNAS jobs. A returned job ID means the work was submitted, not completed. Use `truenas_list_jobs` and then query the affected resource to verify the result.

## Troubleshooting

| Symptom | What to do |
| --- | --- |
| MCP requests or `/health/ready` return **503** before setup | Complete first-run setup at `/Setup`; MCP stays unavailable until setup finishes. |
| MCP returns **503** with “MCP access is locked down” | Lockdown is active manually or because the auto-lockdown timer expired. Open **Access keys** and select **Lift lockdown** (or adjust the timer). The top bar shows the live countdown. |
| MCP returns **401** “A valid MCP bearer token is required.” | The token is missing, invalid, expired, or revoked. Create a fresh key under **Access keys** and update the client's `Authorization` header. |
| MCP returns **403** | **Host-only access** is enabled and the request did not come from the host, loopback, or local Docker host gateway. Connect through your local HTTPS reverse proxy (or temporarily disable host-only while testing from another machine). |
| Setup URL shows the wrong host or `localhost` | Set `Mcp__PublicBaseUrl` to the correct public base URL, or check `x-truenas-public-ip` in the quick manifest, then open the setup URL printed in the app logs. |
| “Unable to connect to TrueNAS”, “Name or service not known”, or sign-in fails | Open the **Can't reach TrueNAS?** panel on the sign-in page and save the correct NAS IP address (for example `192.168.0.10`). Changes take effect on the next connection without restarting the container. The app runs inside its container, where ordinary Docker DNS may not resolve mDNS `.local` names; use the NAS IP or the manifest's `extra_hosts` mapping. |
| First-run connection fails or the wrong port is detected | Include the custom TrueNAS HTTPS port as `ADDRESS:PORT` (for example `192.168.0.10:4443`), and verify `x-truenas-public-ip` is reachable from the container. |
| Request rejected with **400** and an invalid-host message | Add the hostname or wildcard domain you use to `AllowedHosts` or `AllowedHostsAdditional__N` (or `x-truenas-allowed-domain` in the quick manifest). |
| Account with two-factor authentication cannot sign in | Use a TrueNAS user API key or an app recovery key under **Advanced** on the sign-in page. |
| Self-signed or private-CA certificate errors | Allow a self-signed TrueNAS certificate in the setup wizard, or mount the CA and set `TrueNas__CertificateAuthorityPath`. `TrueNas__AllowInsecureCertificate=true` is for controlled labs only. |
| Port `8081` is already in use | Change the container port mapping and set `Mcp__HttpPort` to the external port used in URLs. |
| TrueNAS 26+ SCRAM authentication | SCRAM authentication is not currently implemented; see [TrueNAS compatibility](#truenas-compatibility). |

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

Readiness verifies validated configuration, not a continuous NAS connection; an actual tool call verifies upstream connectivity and credentials. MCP requests are limited to 120 per source IP per minute (web pages to 60 per minute), and request bodies to 1 MiB. The test suite covers unit tests, authenticated MCP protocol tests, web administration tests, and first-run setup integration tests.

## CI and GHCR publishing

`.github/workflows/ci.yml` restores locked dependencies, builds, tests, then publishes multi-architecture images to GHCR on `main` and version tags. Tags include `latest`, semantic versions, major/minor versions, and commit SHA. Builds include an SBOM and provenance attestation.

Repository: <https://github.com/gitdonohue/TrueNasAdminMcpApp>

Image: <https://ghcr.io/gitdonohue/truenas-admin-mcp>

If the GHCR package is private, authenticate Docker with a GitHub PAT that has `read:packages`, or change the package visibility to public in GitHub.

## License

MIT — see [LICENSE](LICENSE).
