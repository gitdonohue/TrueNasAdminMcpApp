# TrueNAS Admin MCP

A C# 11 / ASP.NET Core application that lets an MCP-compatible LLM administer the TrueNAS SCALE machine on which the app runs. It exposes an authenticated **Streamable HTTP MCP endpoint** and connects to TrueNAS through the supported **JSON-RPC 2.0 WebSocket API** (`/api/current`), not the deprecated REST API.

- Container image: `ghcr.io/gitdonohue/truenas-admin-mcp`
- MCP endpoint: `http://HOST:PORT/mcp` (the app serves HTTP only; terminate HTTPS with an external reverse proxy such as Nginx)
- Runtime: .NET 10, with the project language version pinned to C# 11
- Platforms: `linux/amd64` and `linux/arm64`

> **High-impact service:** a full-admin TrueNAS API key can delete data, change access controls, disrupt networking, and reboot the server. Keep this app on a trusted LAN or VPN, use least-privilege credentials where possible, and do not expose the unencrypted HTTP endpoints to the internet. Put the app behind an HTTPS reverse proxy such as Nginx and enable host-only access for MCP so direct MCP requests can only come through the local proxy.

## Features

- Stateless Streamable HTTP transport using the official MCP C# SDK.
- Separate secrets for MCP client authentication and the upstream TrueNAS connection.
- Administrator web UI with TrueNAS system administrator sign-in (TrueNAS username/password or a user-linked TrueNAS API key, verified live against TrueNAS with `FULL_ADMIN` required), an optional local fallback password (PBKDF2-hashed), and app administrator recovery bearer keys, plus hashed, expiring, revocable MCP keys and persistent activity monitoring.
- Persistent, multiplexed TrueNAS WebSocket connection with timeouts, automatic reconnection after a disconnect, and editable connection settings in the admin UI.
- Read-only discovery/query tools plus unrestricted public TrueNAS API calls for full administration.
- Write confirmation and optional server-enforced read-only mode.
- Purpose-built tools for snapshots, jobs, services, and TrueNAS apps.
- Secret redaction, bounded query/result sizes, request-size limits, rate limiting, and host filtering.
- Guided first-run web setup, no token files required.
- Admin-controlled HTTP MCP endpoint, host-only access option for MCP, optional anonymous MCP access, MCP lockdown with an auto-lockdown timer (1 hour by default, or stay on indefinitely), dynamically managed allowed hostnames, and copyable endpoint URLs.
- HTTP-only listeners with dedicated loopback-only ports for MCP and the admin UI behind an HTTPS reverse proxy such as Nginx, host-only MCP access mode, health probes, non-root container, and hardened Compose settings.
- Optional Nginx Proxy Manager integration: when Nginx is detected running on the TrueNAS box, add `/mcp` and `/mcp-admin` custom locations to an existing proxy host and display the resulting endpoint URLs.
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

The app targets TrueNAS SCALE **25.04 and later** and the versioned `wss://HOST/api/current` endpoint. When a TrueNAS username is configured it authenticates with `auth.login_ex` using `API_KEY_PLAIN`; with the default setup (API key only) it authenticates with `auth.login_with_api_key`, which resolves the key owner automatically. It falls back to the legacy API-key method only when `auth.login_ex` does not exist when a username is configured. TLS is required by default because API-key authentication relies on the encrypted connection. TrueNAS 26+ SCRAM authentication is not currently implemented.

Administrator web sign-in also uses `auth.login_ex` (`PASSWORD_PLAIN` for username/password or `API_KEY_PLAIN` for username plus API key). For key-only sign-in, the app calls `auth.login_with_api_key` and `auth.me` on releases that still expose it and otherwise asks for the API key owner's username. Only TrueNAS accounts whose composed privilege includes the `FULL_ADMIN` role are accepted, and the supplied password or API key is never stored by this app.

Use API versions/method schemas appropriate to the NAS release. `truenas_list_methods` reads the method catalog from the target machine rather than relying on a hard-coded API version.

## Deploy on TrueNAS SCALE (simple first-run setup)

The quick-start manifest needs **two edits** near the top of the file: change `x-truenas-public-ip` to the actual LAN/public IP address of your TrueNAS box, and change `x-truenas-hostname` to your TrueNAS hostname or mDNS name. Both anchors feed `AllowedHosts`, the container's `extra_hosts` mapping, the public setup URL, and the TrueNAS WebSocket URI automatically. It needs no shell setup, no token files, and no TLS certificate files. Paste it into TrueNAS, start the app, and finish setup from the browser. The app itself serves HTTP only: for encrypted remote access, put MCP behind an HTTPS reverse proxy such as Nginx and enable **Host-only access** for MCP in the admin UI. Persistent data uses a TrueNAS-managed Docker named volume in the Apps pool.

### 1. Create a TrueNAS API key

In TrueNAS, create or select a dedicated user with the roles the integration needs. Full administration requires corresponding write privileges; monitoring can use a read-only administrator role. Create a user-linked API key from **Credentials → API Keys** (the exact menu varies by SCALE release), and copy it immediately.

### 2. Install the custom app

1. Open **Apps → Discover Apps → Custom App → Install via YAML**.
2. In [`deploy/truenas-app.yaml`](deploy/truenas-app.yaml), change the two clearly marked variables near the top—`x-truenas-public-ip` (actual NAS IP address) and `x-truenas-hostname` (actual NAS hostname/mDNS name)—then paste the manifest into the custom configuration. These are the only values you need to edit; all dependent settings use them automatically.
3. Save and start the app. The manifest creates the `truenas-admin-mcp-data` named volume automatically in the TrueNAS Apps pool. The app serves HTTP only and publishes the general HTTP listener on `8081` for MCP and the admin UI. If port 8081 is already used, remove that port mapping or map another host port and set `Mcp__HttpPort` to the external port used in URLs. The manifest also publishes dedicated local-only HTTP ports on `127.0.0.1`: `8082` (MCP-only) and `8083` (admin-only) for a reverse proxy such as Nginx on the same host; they are not reachable from the LAN. Put it behind an HTTPS reverse proxy and enable **Host-only access** in the admin UI so direct MCP requests from other machines are rejected. If host port 8082 or 8083 is already used, change or remove only the host side of that loopback mapping (for example `127.0.0.1:18082:8082`); keep `Mcp__LocalMcpHttpPort`/`Mcp__LocalAdminHttpPort` and the matching `ASPNETCORE_URLS` entry on the container-side port unless you change both together. The manifest also maps `truenas.local` (and `host.docker.internal`) to the Docker host gateway via `extra_hosts`, so the container can resolve the NAS's mDNS name when connecting to `/api/current`. If you need a different TrueNAS address later, set it in **Access keys → TrueNAS connection**.

### 3. Complete setup in the browser

1. Open the app logs in the TrueNAS UI. While setup is pending, the container prints a clickable HTTP setup URL containing the one-time code as a `code` query parameter:

   ```text
   ================================================================================
   FIRST-RUN SETUP REQUIRED
   Open this setup URL: http://203.0.113.10:8081/Setup?code=setup-…
   ================================================================================
   ```

   The quick-start manifest derives the setup URL from `x-truenas-public-ip` (shown above as `203.0.113.10`), so it opens the wizard with that IP prefilled as the TrueNAS connection address.

2. Open the setup URL. The wizard is served over HTTP only while first-run setup is incomplete; the page notes that the app serves HTTP only and recommends putting it behind an HTTPS reverse proxy and enabling **Host-only access** for MCP in the admin UI. The setup link prefills the one-time setup code.

3. In the wizard, enter the TrueNAS API key. The app identifies the API-key owner automatically; no TrueNAS or local username is required. You sign in to this app's admin page with a TrueNAS system administrator username and password, or a TrueNAS user API key linked to a full administrator account. The **auto-lockdown timer** defaults to **1 hour**; keep it, pick another duration, or choose **Infinite** to let MCP stay on until you lock it down manually. The setup code and NAS public IP are prefilled (the app auto-detects the reachable TrueNAS API port where possible), and the app connects to `wss://ADDRESS/api/current` automatically (include a custom TrueNAS port as `ADDRESS:PORT`). The app connects from inside its container, where ordinary Docker DNS does not resolve mDNS `.local` names; the public IP is the reliable choice, and the quick manifest's `extra_hosts` entry also handles `truenas.local`. Leave **Allow a self-signed TrueNAS certificate** enabled if your NAS uses its own self-signed certificate, or disable it when using a trusted CA. Choose read-only mode if this installation is monitoring-only.
4. Submit the form. The app validates the settings, stores the connection configuration, and displays the generated app administrator recovery token **once** as a recovery and MCP credential.
5. Copy the app recovery token immediately, then use **Continue to administration**. Sign in with your TrueNAS administrator username and password, a TrueNAS user API key, or the app recovery token, then open **Access keys**. That page shows a copyable MCP URL, lets you enable **Host-only access** for MCP (recommended after setting up an HTTPS reverse proxy such as Nginx on the same host), lets you enable optional anonymous MCP access, lets you lock down MCP or change the auto-lockdown timer, and lets you create separate MCP client keys (including 1-day keys).

MCP requests and readiness return HTTP 503 until setup is complete. After setup finishes, the one-time setup code file is deleted and `/Setup` redirects to the administrator sign-in page. The MCP endpoint is `http://NAS_HOST:8081/mcp`; the app serves HTTP only, so place MCP behind an HTTPS reverse proxy such as Nginx for encrypted remote access and enable **Host-only access** so direct MCP requests from other machines are rejected. For a reverse proxy on the same NAS, the dedicated loopback-only ports expose `http://127.0.0.1:8082/mcp` (MCP only) and `http://127.0.0.1:8083/Admin/Keys` (admin only); see [HTTP-only behind an HTTPS reverse proxy](#http-only-behind-an-https-reverse-proxy).

> The quick-start manifest exposes your TrueNAS IP and hostname as two top-level variables plus loopback fallbacks. The app serves HTTP only and is intended for a trusted LAN; put MCP behind an HTTPS reverse proxy such as Nginx and enable **Host-only access** for MCP before exposing it beyond a trusted LAN. For a hardened pre-provisioned deployment, use [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml) behind a local HTTPS reverse proxy as described below.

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

Remove the trailing top-level `volumes:` block. For a hardened pre-provisioned deployment bound to loopback behind an HTTPS reverse proxy on the same NAS, use [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml) instead.

### 5. Connect an MCP client

Create an MCP client key in **Access keys**, then configure the client:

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

Through an HTTPS reverse proxy, use the proxy URL instead (for example `https://mcp.example.com/mcp`). This server uses a pre-shared bearer token, not an OAuth login flow; enable static/custom HTTP headers in the client. When using an external HTTPS proxy, the client must trust the proxy's certificate.

If sign-in or tool calls fail with a connection error such as `Name or service not known` or `Unable to connect to TrueNAS`, update the NAS's IP address in the **Can’t reach TrueNAS?** panel on the sign-in page (or later under **Access keys → TrueNAS connection**), for example `203.0.113.10`; the app builds `wss://ADDRESS/api/current` automatically. You can also update the app with a quick manifest that includes the `extra_hosts` mapping. Changes take effect on the next connection without restarting the container.

## Web key management and activity monitoring

After first-run setup, open `http://NAS_HOST:8081/Admin/Keys` (or `https://your-proxy-host/Admin/Keys` behind an HTTPS reverse proxy) and sign in with a TrueNAS system administrator account: enter the TrueNAS username and password, or use a TrueNAS user API key from **Credentials → API Keys** linked to a user with full administrator privileges. TrueNAS credentials are verified live over the configured TrueNAS WebSocket connection and are never stored by this app. Only accounts whose TrueNAS privilege includes `FULL_ADMIN` are accepted. Accounts that require a one-time password (two-factor authentication) should use a TrueNAS API key, because the password form does not complete OTP challenges. You can also sign in with an app administrator bearer key (managed administrator keys or the bootstrap token), which remains available for recovery and automation when TrueNAS is unreachable. In hardened pre-provisioned deployments, the original `Mcp__BearerToken`/`Mcp__BearerTokenFile` value is the bootstrap administrator. An optional app-only local fallback password can also be pre-provisioned with `Mcp__AdminUsername` and `Mcp__AdminPassword` or `Mcp__AdminPasswordFile`; configuration-managed credentials take precedence and are not written to disk. Client-only keys can call MCP but cannot sign into the web interface.

The **Keys** view can:

- Sign in with **TrueNAS system administrator** credentials: TrueNAS username and password, or a TrueNAS user API key (with the key owner's username when required by the NAS release). The app checks the account against TrueNAS on each sign-in, requires `FULL_ADMIN`, and never stores the password or API key. Accounts with two-factor authentication should use a TrueNAS API key.
- Optionally set or rotate an app-only **local fallback** username and password for use when TrueNAS is unreachable. Passwords are hashed with PBKDF2-SHA256 (600,000 iterations and a per-credential salt) in `/data/admin-credentials.json`; changing the username or password invalidates that login's older web sessions. Administrator bearer keys and bootstrap tokens remain available for recovery and automation.
- Show a copyable **MCP URL** derived from the address used to open the admin UI (through an HTTPS reverse proxy it shows the proxy URL).
- Toggle **host-only access for MCP**: when enabled, MCP requests are accepted only from the host, loopback, or the Docker host gateway. The admin interface is not restricted by this option. Put MCP behind an HTTPS reverse proxy such as Nginx on the same host, then enable this option so direct MCP requests from other machines are rejected. It is off by default; while it is off, the admin page suggests setting up an HTTPS reverse proxy and enabling it. Host-only access persists in `/data/mcp-access.json`.
- Manage **additional allowed hostnames**: add external reverse-proxy or domain names (for example `truenas-mcp.nanopyro.com`, or wildcards such as `*.example.com`) for the HTTP `Host` header filter. Changes take effect immediately without restarting the app and persist in `/data/allowed-hosts.json`. Hostnames supplied through `AllowedHosts` and `AllowedHostsAdditional__N` remain accepted alongside them.
- Toggle **anonymous MCP access**: when enabled, MCP requests with no `Authorization` header use the server's configured TrueNAS permissions. Requests that present an invalid, expired, or revoked token are still rejected.
- Toggle **MCP lockdown**: when enabled, every MCP request is rejected with HTTP 503 and the message `MCP access is locked down. Lift the lockdown in the TrueNAS Admin MCP admin page at /Admin/Keys before retrying.` The admin UI remains available so the lockdown can be lifted. Lockdown stays active until lifted manually.
- Set the **auto-lockdown timer**: MCP automatically locks down after the selected time unlocked (default **1 hour** at first-run setup; presets from 15 minutes to 7 days, or **Infinite** to let MCP stay on until you lock it down manually). A prominent bar at the top of the page shows the live countdown with **Lock down now** and **Add time** buttons; adding time extends the current deadline without changing the saved timer duration. The countdown starts when MCP is unlocked, restarts whenever you lift lockdown or change the timer, and is persisted across restarts. Host-only, anonymous, and lockdown toggles are off by default and persist in `/data/mcp-access.json` with owner-only permissions.
- Edit the **TrueNAS connection** live: WebSocket URI, replacement API key (leave blank to keep the stored key), self-signed certificate trust, and read-only mode. The API key alone identifies its owner; no username is needed. The stored API key is never displayed. Settings are written owner-only to `/data/truenas-settings.json` and `/data/truenas_api_key`, and new MCP calls reconnect using the updated settings without a container restart.
- Generate cryptographically random `tmcp_` tokens for MCP clients or administrators.
- Set optional expiration from 1 to 3650 days (presets include **1 day**, 30 days, 90 days, 1 year, or never) and revoke managed keys immediately.
- Show each new token once; only its SHA-256 hash and prefix are persisted.
- Display creation, expiration, last-use, role, and status metadata.

The **Activity** view provides searchable, filterable history for MCP requests, administrator sign-ins (TrueNAS username/password, TrueNAS API key, local fallback password, and app recovery key sign-ins), and key-management operations, with optional 30-second refresh. It records timestamps, key identity, source IP, MCP/tool/target method, HTTP result, and duration. Request arguments, results, passwords, API keys, bearer tokens, and TrueNAS secrets are not recorded. Revoking an administrator key also invalidates its existing web sessions; rotating the bootstrap key invalidates bootstrap web sessions; changing the local fallback administrator credentials invalidates that login's older sessions.

Persistence is stored in `Mcp__DataDirectory` (`/data` in the supplied containers):

- `truenas-settings.json` - connection settings saved by the setup wizard or the TrueNAS connection panel.
- `truenas_api_key` - TrueNAS API key saved by setup or the TrueNAS connection panel; written owner-only.
- `keys.json` - managed key hashes and metadata; protect and back up this file.
- `admin-credentials.json` - optional local fallback administrator username, PBKDF2-SHA256 password hash/salt, and session stamp; written owner-only. Never contains the plaintext password.
- `activity.jsonl` - bounded activity history, compacted periodically to the configured retention.
- `setup.code` - one-time setup code while setup is pending; deleted after completion.
- `mcp-access.json` - persisted host-only, anonymous-MCP, lockdown, and auto-lockdown timer settings; written owner-only.
- `allowed-hosts.json` - additional allowed HTTP `Host` names managed from the admin UI; written owner-only.
- `nginx-proxy-manager.json` - Nginx Proxy Manager admin URL, admin email, forward host, and selected proxy host/endpoints (never the password).
- `nginx_proxy_manager_password` - Nginx Proxy Manager admin password saved by the admin UI; written owner-only.
- `dataprotection-keys/` - ASP.NET Core DataProtection key ring used for admin session and antiforgery cookies; persisted so sign-ins and forms survive container restarts and kept owner-only.

The quick-start manifest keeps these files in the TrueNAS-managed `truenas-admin-mcp-data` Docker named volume under the Apps pool. Protect and back up the Apps pool accordingly. The hardened manifests mount an explicit host dataset at `/data`; keep that directory restricted to container UID `1000`. The default history limit is 5000 events.

### Pre-provisioned production deployment

For production, use [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml), which binds HTTP to NAS loopback only, mounts pre-provisioned token/API-key files and persistent data, and skips interactive setup. Place it behind an HTTPS reverse proxy on the same NAS and enable **Host-only access** for MCP in the admin UI. See [`deploy/README.md`](deploy/README.md) for the expected file layout.

### HTTP-only behind an HTTPS reverse proxy

The app listens on HTTP only and provides two dedicated local-only HTTP ports for an HTTPS-terminating reverse proxy such as Nginx on the same NAS:

- `8082` (`Mcp__LocalMcpHttpPort`) serves only `/mcp` plus the `/health/live` and `/health/ready` probes. The external proxy terminates HTTPS; bearer authentication, host-only access for MCP, anonymous-access policy, rate limits, and MCP lockdown still apply.
- `8083` (`Mcp__LocalAdminHttpPort`) serves only the admin UI: `/Admin/...`, `/admin`, `/`, its `/css` and `/js` assets, `/Setup` while setup is pending, and health probes. It rejects `/mcp`.

Other routes on these ports return HTTP 404. Set a port to `0` to disable its port-specific routing, and make sure `ASPNETCORE_URLS` includes the listeners you want (the supplied manifests include `http://+:8082;http://+:8083`). Publish them **only on loopback**:

```yaml
ports:
  - "127.0.0.1:8082:8082"  # MCP-only, for the local reverse proxy
  - "127.0.0.1:8083:8083"  # admin-only, for the local reverse proxy
```

When running natively, bind Kestrel directly to loopback (`http://127.0.0.1:8082;http://127.0.0.1:8083`). Never publish ports 8082 or 8083 on a LAN/WAN interface: they serve plain HTTP from the local proxy and expose MCP tokens or administrative traffic unencrypted if reached directly. Admin session cookies follow the request scheme, so they are marked `Secure` when the proxy sends `X-Forwarded-Proto: https`; forwarding headers are trusted only from loopback and local Docker host gateway addresses. After confirming the proxy works, enable **Host-only access** in **Access keys** so direct MCP requests from other machines are rejected (the admin interface is not restricted by that option). The quick-start manifest includes these loopback mappings; [`deploy/truenas-app-http.yaml`](deploy/truenas-app-http.yaml) is the hardened pre-provisioned HTTP-only deployment and publishes ports 8081, 8082, and 8083 on `127.0.0.1` only.

Configure the proxy to preserve the `Authorization` and `Host` headers, send `X-Forwarded-For` and `X-Forwarded-Proto`, and support long-lived streaming responses without buffering. In hardened deployments, add the external proxy hostname(s) to `AllowedHosts` (or `AllowedHostsAdditional__N` entries) or add them at runtime under **Access keys → Allowed hostnames**; the quick-start manifest derives them from its top-level IP and hostname variables. Forwarding headers are trusted only from local proxy addresses. For example, Nginx:

```nginx
# MCP: https://mcp.example.com/mcp -> local-only HTTP 127.0.0.1:8082
server {
    listen 443 ssl;
    server_name mcp.example.com;
    ssl_certificate     /etc/nginx/certs/mcp.example.com.crt;
    ssl_certificate_key /etc/nginx/certs/mcp.example.com.key;

    location / {
        proxy_pass http://127.0.0.1:8082;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Authorization $http_authorization;
        proxy_buffering off;
        proxy_read_timeout 3600s;
    }
}

# Admin: https://admin.example.com/Admin/Keys -> local-only HTTP 127.0.0.1:8083
server {
    listen 443 ssl;
    server_name admin.example.com;
    ssl_certificate     /etc/nginx/certs/admin.example.com.crt;
    ssl_certificate_key /etc/nginx/certs/admin.example.com.key;

    location / {
        proxy_pass http://127.0.0.1:8083;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

MCP clients then connect to `https://mcp.example.com/mcp` with their bearer token, and administrators open `https://admin.example.com/Admin/Keys`. To share one external HTTPS hostname, route `location = /mcp` to `http://127.0.0.1:8082` and `/Admin/`, `/admin`, `/css/`, `/js/`, and (while setup is pending) `/Setup` to `http://127.0.0.1:8083`. The app also serves the admin UI under the `/mcp-admin` prefix, so a single custom location `/mcp-admin` to `http://127.0.0.1:8083` is sufficient. Keep the main HTTP listener on port 8081 reachable during first-run setup as described above.

### Add custom locations through Nginx Proxy Manager

When the app detects a running Nginx app or service on the TrueNAS box (checked through the TrueNAS API during admin-page loads), **Access keys** shows an **Nginx reverse proxy** panel. Enter the Nginx Proxy Manager admin URL, admin email, admin password, and the forward host Nginx Proxy Manager uses to reach this app (default `127.0.0.1`; change the default with `Nginx__ForwardHost`). Then select an existing proxy host and choose **Add custom locations**.

The app uses the Nginx Proxy Manager API to add or update two custom locations on the selected proxy host:

- `/mcp` → `http://FORWARD_HOST:8082` (`Mcp__LocalMcpHttpPort`), with buffering disabled and a long read timeout for MCP streaming.
- `/mcp-admin` → `http://FORWARD_HOST:8083` (`Mcp__LocalAdminHttpPort`), which the app serves as the admin UI path prefix.

Other proxy-host settings and custom locations are preserved; existing `/mcp` and `/mcp-admin` locations are replaced in place. When Nginx reloads successfully, the admin page lists the external endpoints `https://PROXY_DOMAIN/mcp` and `https://PROXY_DOMAIN/mcp-admin` (or `http://` when the proxy host has no certificate) with copy buttons. If Nginx reports a configuration error, the endpoints are not marked available and the error is shown. The Nginx Proxy Manager admin password is stored owner-only in `/data/nginx_proxy_manager_password` and is never displayed again.

Because ports 8082 and 8083 are published only on host loopback, Nginx Proxy Manager must be able to reach `127.0.0.1` on the NAS (for example, when Nginx runs with host networking). For a bridged Nginx Proxy Manager container, set a reachable forward host and adjust the port publication accordingly, but never expose the plain-HTTP 8082/8083 listeners to the LAN or WAN.

A local health probe checks the HTTP loopback URL configured by `HEALTHCHECK_URL` (default `http://127.0.0.1:8081/health/live`).

## TrueNAS certificate trust

The upstream TrueNAS connection validates TLS certificates by default. For a NAS with a private CA:

1. Mount the CA certificate (PEM) read-only into the container.
2. Set `TrueNas__CertificateAuthorityPath=/path/in/container/ca.pem`.
3. Ensure the URI host matches the NAS certificate SAN.

`TrueNas__AllowInsecureCertificate=true` disables upstream certificate verification and is intended only for a controlled lab. `TrueNas__AllowInsecureTransport=true` permits `ws://` and is also discouraged. These settings only affect the upstream TrueNAS connection.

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
| `Mcp__AdminUsername` | none | Optional app-only local fallback administrator username for admin-page password sign-in when TrueNAS is unreachable; set with `Mcp__AdminPassword` or `Mcp__AdminPasswordFile`, or leave all empty to configure through setup or the admin UI |
| `Mcp__AdminPassword` | none | Optional local fallback administrator password (8-256 characters) for admin-page sign-in; hashed in memory and never persisted when supplied through configuration |
| `Mcp__AdminPasswordFile` | none | Read the local fallback administrator password from a file instead of inline; do not set both |
| `Mcp__DataDirectory` | `data` (`/data` in Docker) | Writable storage for saved configuration, credential hashes, and activity history |
| `Mcp__ActivityRetention` | `5000` | Maximum retained activity events, from 100 to 100000 |
| `Mcp__HttpPort` | `8081` | HTTP port shown in setup and admin UI URLs |
| `Mcp__LocalMcpHttpPort` | `8082` | Dedicated local-only HTTP port serving only MCP routes and health probes; `0` disables port-specific routing; must be distinct from the other ports and included in `ASPNETCORE_URLS` |
| `Mcp__LocalAdminHttpPort` | `8083` | Dedicated local-only HTTP port serving only admin UI routes/assets, setup, and health probes; `0` disables port-specific routing; must be distinct from the other ports and included in `ASPNETCORE_URLS` |
| `Mcp__PublicBaseUrl` | empty | Optional public base URL (for example `https://truenas.example.com` behind an HTTPS reverse proxy) used to print the full first-run setup URL in logs. When empty, the first concrete host in the combined `AllowedHosts` list is used with `Mcp__HttpPort` (the quick manifest puts your NAS public IP there) |
| `Nginx__ForwardHost` | `127.0.0.1` | Default host Nginx Proxy Manager uses to reach this app's local-only ports 8082/8083 when adding custom locations; can be edited and saved in the admin panel |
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
| `AllowedHostsAdditional__0`, `AllowedHostsAdditional__1`, … | none | Additional allowed hostnames/IPs merged ahead of `AllowedHosts`; the quick-start manifest anchors these to its top-level public IP and hostname variables. More external proxy hostnames can also be added at runtime under **Access keys → Allowed hostnames**. |
| `ASPNETCORE_URLS` | `http://+:8081` | HTTP listener URL(s); supplied manifests include the local-only HTTP ports `http://+:8082;http://+:8083` alongside `http://+:8081` |
| `HEALTHCHECK_URL` | `http://127.0.0.1:8081/health/live` | Loopback URL used by the container health check; health probes are also served on ports 8082 and 8083 |

The simple manifest uses the first-run wizard, which writes `truenas-settings.json` and an owner-only `truenas_api_key` into `/data`. The hardened pre-provisioned manifest instead uses file-based `Mcp__BearerTokenFile` and `TrueNas__ApiKeyFile` settings so pre-provisioned credentials are not embedded in the Compose definition and interactive setup is skipped. Inline settings remain available for local development and orchestrators with suitable secret injection.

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
