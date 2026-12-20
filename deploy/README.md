# TrueNAS deployment files

- `truenas-app.yaml`: **recommended simple installation** on port 8443. It starts in first-run setup mode, generates a self-signed HTTPS certificate, and guides you through TrueNAS credentials in the browser. Store the bootstrap API key in the app's protected data directory through the wizard.
- `truenas-app-https.yaml`: hardened production deployment with a trusted PFX certificate and pre-provisioned token/API-key files, for operators who do not want interactive first-run setup.
- `truenas-app-http.yaml`: hardened HTTP deployment bound only to `127.0.0.1`, exclusively for a TLS reverse proxy on the same NAS.

## Simple installation

Create the data directory once on the NAS so container UID `1000` can write to it:

```bash
install -d -m 700 -o 1000 -g 1000 /mnt/POOL/apps/truenas-admin-mcp/data
```

Replace `POOL` and copy `truenas-app.yaml` into **Apps → Custom App → Install via YAML**. Replace `CHANGE_ME_POOL` and `CHANGE_ME_NAS_HOST`. Start the app, open `https://NAS_HOST:8443`, and use the one-time code printed in the app logs to complete setup.

The dataset contains sensitive application data and key hashes. Keep it restricted to UID `1000`; back it up if key and audit history must survive migration. The self-signed certificate is for initial encrypted setup—replace it with a trusted PFX for production.

## Hardened file-secret installation

Before installing `truenas-app-https.yaml` or `truenas-app-http.yaml`, create this layout on a persistent dataset:

```text
/mnt/POOL/apps/truenas-admin-mcp/
├── secrets/
│   ├── mcp_token          # independent random token, at least 32 UTF-8 bytes
│   └── truenas_api_key    # user-linked TrueNAS API key
├── tls/
│   └── server.pfx         # passwordless PFX containing the MCP server certificate/private key
└── data/                  # hashed keys and activity history; writable only by UID 1000
```

Restrict secret files to container UID 1000 with no group/other access (for example, owner `1000:1000` and mode `0400` where host ACLs permit). Make `data/` writable only by UID 1000 (mode `0700`). The certificate's SAN must match the MCP DNS name. Protect the passwordless PFX as a private key.

Replace every `CHANGE_ME` value in the selected manifest. Never put real tokens, API keys, or private-key passwords directly into the Compose definition.
