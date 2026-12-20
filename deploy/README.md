# TrueNAS deployment files

- `truenas-app.yaml` / `truenas-app-https.yaml`: recommended native HTTPS deployment on port 8443.
- `truenas-app-http.yaml`: HTTP bound only to `127.0.0.1`, exclusively for a TLS reverse proxy on the same NAS.

Before installation, create these files on a persistent dataset:

```text
/mnt/POOL/apps/truenas-admin-mcp/
├── secrets/
│   ├── mcp_token          # independent random token, at least 32 UTF-8 bytes
│   └── truenas_api_key    # user-linked TrueNAS API key
├── tls/
│   └── server.pfx         # passwordless PFX containing the MCP server certificate/private key
└── data/                  # hashed keys and activity history; writable only by UID 1000
```

Replace `POOL` with your pool name. Restrict the secret files to container UID 1000 with no group/other access (for example, owner `1000:1000` and mode `0400` where host ACLs permit). Make `data/` writable only by UID 1000 (mode `0700`). The certificate's SAN must match the MCP DNS name. A passwordless PFX is used so no PFX password has to be stored in Compose; protect the PFX itself as a private key. Back up `data/keys.json` and `data/activity.jsonl` if key history and audit history must survive dataset migration.

Replace every `CHANGE_ME` value in the selected manifest. Never put real tokens, API keys, or private-key passwords directly into the Compose definition.
