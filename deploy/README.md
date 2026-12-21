# TrueNAS deployment files

- `truenas-app.yaml`: **two-variable quick installation** on HTTP port 8081 with loopback-only reverse-proxy ports 8082 (MCP) and 8083 (admin). Near the top of the file, change the two clearly marked anchors: `x-truenas-public-ip` to the actual IP address of your TrueNAS box and `x-truenas-hostname` to its hostname/mDNS name. The manifest uses them for `AllowedHosts`, `extra_hosts`, the setup URL, and the TrueNAS WebSocket URI; `localhost` and `127.0.0.1` remain local fallback hostnames. Then paste it into **Apps → Custom App → Install via YAML**. These are the only values to edit; no shell setup, token files, or TLS certificate files are required. It starts in first-run setup mode and asks for the TrueNAS API key in the browser. The app serves HTTP only: put MCP behind an HTTPS reverse proxy such as Nginx on this host, then enable **Host-only access** for MCP in the admin UI.
- `truenas-app-http.yaml`: hardened pre-provisioned HTTP deployment bound only to `127.0.0.1`, exclusively for an HTTPS reverse proxy on the same NAS. Port 8081 is the general HTTP listener; 8082 serves only MCP and 8083 serves only the admin UI. Enable **Host-only access** for MCP in the admin UI after confirming the reverse proxy works, and add any external proxy hostname under **Access keys → Allowed hostnames**.

## Single-edit quick installation

1. Create a user-linked TrueNAS API key in the TrueNAS UI.
2. In `truenas-app.yaml`, change the two clearly marked top-level variables `x-truenas-public-ip` and `x-truenas-hostname` to your TrueNAS box's actual IP address and hostname/mDNS name, then paste it into **Apps → Custom App → Install via YAML** and save/start the app.
3. Open the app logs and open the clickable setup URL: `http://NAS_PUBLIC_IP:8081/Setup?code=setup-…`. The manifest derives the setup URL from `x-truenas-public-ip`. The setup wizard is available over HTTP only while first-run setup is incomplete.
4. Complete the wizard with the TrueNAS API key. Sign in with the TrueNAS administrator account's username and password, a TrueNAS user API key linked to a full administrator, or the generated app recovery token. The setup code and public IP are prefilled, and the app automatically builds `wss://ADDRESS/api/current` (include a custom TrueNAS port as `ADDRESS:PORT`). Save the generated app recovery token shown once. The quick manifest maps `x-truenas-hostname` (plus `host.docker.internal`) to the Docker host gateway with `extra_hosts` as an additional fallback; you can also update the TrueNAS IP address later under **Access keys → TrueNAS connection**.
5. Open **Access keys** to copy the MCP URL and admin page URL, edit the live **TrueNAS connection** (URI, username, API key, certificate trust, read-only mode), and optionally enable **Host-only access** for MCP, anonymous MCP access, or the MCP lockdown, add external reverse-proxy hostnames under **Allowed hostnames**, and configure the auto-lockdown timer (1 hour by default at setup, or Infinite). All access toggles are off by default. For encrypted remote access, put MCP behind an HTTPS reverse proxy such as Nginx on this host and then enable **Host-only access** so direct MCP requests from other machines are rejected; while it is off, the admin page shows a reminder to do so. If Nginx (for example Nginx Proxy Manager) is detected running on the NAS, the **Nginx reverse proxy** panel can add `/mcp` and `/mcp-admin` custom locations to an existing proxy host and then shows the resulting endpoint URLs; see [HTTP-only behind an HTTPS reverse proxy](../README.md#http-only-behind-an-https-reverse-proxy). If port 8081 is already used on the NAS, remove the `8081:8081` mapping (or map a different port) and update `Mcp__HttpPort` to the external port shown in the URL. Ports `8082` (MCP only) and `8083` (admin page only) are mapped only on `127.0.0.1` for an external HTTPS reverse proxy such as Nginx; see [HTTP-only behind an HTTPS reverse proxy](../README.md#http-only-behind-an-https-reverse-proxy). If host port 8082 or 8083 is already in use, change only the host side of the loopback mapping (for example `127.0.0.1:18082:8082`) or remove it; keep the `Mcp__LocalMcpHttpPort`/`Mcp__LocalAdminHttpPort` value and `ASPNETCORE_URLS` entry on the container-side port unless you change both together.

The quick manifest keeps configuration, hashed keys, and activity history in the `truenas-admin-mcp-data` Docker named volume managed under the TrueNAS Apps pool. To use a visible host dataset instead, create `/mnt/POOL/apps/truenas-admin-mcp/data` owned by UID `1000` with mode `700`, bind-mount it to `/data`, and remove the top-level named `volumes:` block. For a hardened pre-provisioned deployment bound to loopback behind an HTTPS reverse proxy on the same NAS, use `truenas-app-http.yaml`.

## Hardened file-secret installation

Before installing `truenas-app-http.yaml`, create this layout on a persistent dataset:

```text
/mnt/POOL/apps/truenas-admin-mcp/
├── secrets/
│   ├── mcp_token          # independent random token, at least 32 UTF-8 bytes
│   └── truenas_api_key    # user-linked TrueNAS API key
└── data/                  # hashed keys, optional local fallback hash, and activity history; writable only by UID 1000
```

Restrict secret files to container UID 1000 with no group/other access (for example, owner `1000:1000` and mode `0400` where host ACLs permit). Make `data/` writable only by UID 1000 (mode `0700`).

Replace every `CHANGE_ME` value in the hardened manifest. Never put real tokens or API keys directly into the Compose definition. Configure an HTTPS reverse proxy on the same host to terminate TLS and forward to the loopback-only HTTP listeners, then sign in to the admin UI and enable **Host-only access** for MCP once the proxy is working.
