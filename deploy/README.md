# TrueNAS deployment files

- `truenas-app.yaml`: **single-edit quick installation** on HTTPS port 8443, optional HTTP MCP port 8081, and loopback-only reverse-proxy ports 8082 (MCP) and 8083 (admin). Set `TRUENAS_PUBLIC_IP` in the environment/`.env` when deploying with Compose, or replace the example `192.168.0.1` (marked **CHANGE**) in `AllowedHosts` with the actual public IP address of your TrueNAS box, then paste it into **Apps → Custom App → Install via YAML**. `truenas.local`, `localhost`, and `127.0.0.1` remain accepted as local fallback hostnames. The setup URLs and TrueNAS WebSocket URI are derived automatically from that IP. This is the only value to edit; no shell setup, token files, API-key files, or PFX certificate are required. It starts in first-run setup mode, generates a self-signed HTTPS certificate, and asks for the TrueNAS API key in the browser. Plain HTTP MCP on 8081 is rejected until an administrator enables it in the admin UI.
- `truenas-app-https.yaml`: hardened production deployment with a trusted PFX certificate, pre-provisioned token/API-key files, and loopback-only reverse-proxy ports 8082 (MCP) and 8083 (admin), for operators who do not want interactive first-run setup.
- `truenas-app-http.yaml`: hardened HTTP deployment bound only to `127.0.0.1`, exclusively for a TLS reverse proxy on the same NAS. Port 8081 is the general HTTP listener; 8082 serves only MCP and 8083 serves only the admin UI.

## Single-edit quick installation

1. Create a user-linked TrueNAS API key in the TrueNAS UI.
2. Set `TRUENAS_PUBLIC_IP` in the environment/`.env` when deploying with Compose, or replace the example `192.168.0.1` (marked **CHANGE**) in `AllowedHosts` in `truenas-app.yaml` with the actual public IP address of your TrueNAS box, then paste it into **Apps → Custom App → Install via YAML** and save/start the app.
3. Open the app logs and open the clickable setup URL: `http://NAS_PUBLIC_IP:8081/Setup?code=setup-…` for HTTP setup or `https://NAS_PUBLIC_IP:8443/Setup?code=setup-…` for HTTPS setup. Opening the setup wizard over HTTP is allowed only while first-run setup is incomplete; the page shows an unencrypted-connection warning. After setup completes, HTTP `/Setup` returns 404. The manifest derives the setup URLs from the IP in `AllowedHosts`.
4. Complete the wizard with the TrueNAS API key. Sign in with the TrueNAS administrator account's username and password, a TrueNAS user API key linked to a full administrator, or the generated app recovery token. The setup code and public IP are prefilled, and the app automatically builds `wss://ADDRESS/api/current` (include a custom HTTPS port as `ADDRESS:PORT`). Save the generated app recovery token shown once. If you used HTTP, **Continue to secure administration** switches to HTTPS. The quick manifest maps `truenas.local` and `host.docker.internal` to the Docker host gateway with `extra_hosts` as an additional fallback; you can also update the TrueNAS IP address later under **Access keys → TrueNAS connection**.
5. Open **Access keys** to copy the HTTPS/HTTP MCP URLs and admin page URL, edit the live **TrueNAS connection** (URI, username, API key, certificate trust, read-only mode), and optionally enable non-HTTPS MCP access, anonymous MCP access, or the MCP lockdown, and configure the auto-lockdown timer (1 hour by default at setup, or Infinite). All three access toggles are off by default. If Nginx (for example Nginx Proxy Manager) is detected running on the NAS, the **Nginx reverse proxy** panel can add `/mcp` and `/mcp-admin` custom locations to an existing proxy host and then shows the resulting endpoint URLs; see [HTTP only behind a local TLS reverse proxy](../README.md#http-only-behind-a-local-tls-reverse-proxy). If port 8081 is already used on the NAS, remove the `8081:8081` mapping (or map a different port) and update `Mcp__HttpPort` to the external port shown in the URL. Ports `8082` (MCP only) and `8083` (admin page only) are mapped only on `127.0.0.1` for an external HTTPS reverse proxy such as Nginx; see [HTTP only behind a local TLS reverse proxy](../README.md#http-only-behind-a-local-tls-reverse-proxy). If host port 8082 or 8083 is already in use, change only the host side of the loopback mapping (for example `127.0.0.1:18082:8082`) or remove it; keep the `Mcp__LocalMcpHttpPort`/`Mcp__LocalAdminHttpPort` value and `ASPNETCORE_URLS` entry on the container-side port unless you change both together.

The quick manifest keeps configuration, hashed keys, and activity history in the `truenas-admin-mcp-data` Docker named volume managed under the TrueNAS Apps pool. To use a visible host dataset instead, create `/mnt/POOL/apps/truenas-admin-mcp/data` owned by UID `1000` with mode `700`, bind-mount it to `/data`, and remove the top-level named `volumes:` block. For production, use the hardened manifest with a trusted certificate and explicit host names.

## Hardened file-secret installation

Before installing `truenas-app-https.yaml` or `truenas-app-http.yaml`, create this layout on a persistent dataset:

```text
/mnt/POOL/apps/truenas-admin-mcp/
├── secrets/
│   ├── mcp_token          # independent random token, at least 32 UTF-8 bytes
│   └── truenas_api_key    # user-linked TrueNAS API key
├── tls/
│   └── server.pfx         # passwordless PFX containing the MCP server certificate/private key
└── data/                  # hashed keys, optional local fallback hash, and activity history; writable only by UID 1000
```

Restrict secret files to container UID 1000 with no group/other access (for example, owner `1000:1000` and mode `0400` where host ACLs permit). Make `data/` writable only by UID 1000 (mode `0700`). The certificate's SAN must match the MCP DNS name. Protect the passwordless PFX as a private key.

Replace every `CHANGE_ME` value in the selected hardened manifest. Never put real tokens, API keys, or private-key passwords directly into the Compose definition.
